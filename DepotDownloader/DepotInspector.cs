// This file is subject to the terms and conditions defined
// in file 'LICENSE', which is part of this source code package.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using SteamKit2;
using SteamKit2.CDN;

namespace DepotDownloader
{
    internal sealed class AppDetailsResult
    {
        public uint AppId { get; init; }
        public string Name { get; init; }
        public string Type { get; init; }
        public string Developer { get; init; }
        public string Publisher { get; init; }
        public uint WorkshopDepotId { get; init; }
        public bool HasAccess { get; init; }
        public bool IsFreeToDownload { get; init; }
        public List<BranchInfo> Branches { get; init; } = [];
        public List<DepotInfo> Depots { get; init; } = [];
    }

    internal sealed class BranchInfo
    {
        public string Name { get; init; }
        public uint BuildId { get; init; }
        public long TimeUpdated { get; init; }
        public bool PasswordRequired { get; init; }
        public bool IsUnlocked { get; set; }
        public string Description { get; init; }
    }

    internal sealed class DepotInfo
    {
        public uint DepotId { get; init; }
        public string Name { get; init; }
        public string OsList { get; init; }
        public string OsArch { get; init; }
        public string Language { get; init; }
        public bool LowViolence { get; init; }
        public bool Optional { get; init; }
        public uint DlcAppId { get; init; }
        public uint SharedInstallFromAppId { get; init; }
        public ulong MaxSize { get; init; }
        public bool HasAccess { get; init; }
        public Dictionary<string, DepotBranchManifestInfo> BranchManifests { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    }

    internal sealed class DepotBranchManifestInfo
    {
        public ulong ManifestId { get; init; }
        public ulong Size { get; init; }
        public ulong DownloadSize { get; init; }
    }

    internal sealed class OwnedAppInfo
    {
        public uint AppId { get; init; }
        public string Name { get; init; }
        public string Type { get; init; }
    }

    internal static class DepotInspector
    {
        public static async Task<AppDetailsResult> GetAppDetailsAsync(uint appId, bool forceRefresh = false)
        {
            var steam3 = ContentDownloader.Steam3;
            if (steam3 == null || !steam3.IsLoggedOn)
            {
                throw new InvalidOperationException("Not connected to Steam.");
            }

            await steam3.RequestAppInfo(appId, forceRefresh).ConfigureAwait(false);

            if (!steam3.AppInfo.TryGetValue(appId, out var appInfo) || appInfo == null)
            {
                return null;
            }

            var common = ContentDownloader.GetSteam3AppSection(appId, EAppInfoSection.Common);
            var depotsSection = ContentDownloader.GetSteam3AppSection(appId, EAppInfoSection.Depots);

            var name = common?["name"].AsString() ?? $"App {appId}";
            var type = common?["type"].AsString() ?? string.Empty;
            var developer = common?["developer"].AsString() ?? string.Empty;
            var publisher = common?["publisher"].AsString() ?? string.Empty;
            var isFreeToDownload = common != null && common["FreeToDownload"].AsBoolean();
            var hasAppAccess = await ContentDownloader.AccountHasAccess(appId, appId).ConfigureAwait(false);

            var branches = new List<BranchInfo>();
            var depots = new List<DepotInfo>();
            uint workshopDepotId = 0;

            if (depotsSection != null)
            {
                workshopDepotId = depotsSection["workshopdepot"].AsUnsignedInteger();

                var branchesKv = depotsSection["branches"];
                if (branchesKv != KeyValue.Invalid)
                {
                    foreach (var branchChild in branchesKv.Children)
                    {
                        var branchName = branchChild.Name;
                        if (string.IsNullOrEmpty(branchName))
                        {
                            continue;
                        }

                        _ = uint.TryParse(branchChild["buildid"].Value, out var buildId);
                        _ = long.TryParse(branchChild["timeupdated"].Value, out var timeUpdated);
                        var pwdRequired = branchChild["pwdrequired"].AsBoolean();
                        var description = branchChild["description"].AsString() ?? string.Empty;

                        branches.Add(new BranchInfo
                        {
                            Name = branchName,
                            BuildId = buildId,
                            TimeUpdated = timeUpdated,
                            PasswordRequired = pwdRequired,
                            IsUnlocked = !pwdRequired || steam3.AppBetaPasswords.ContainsKey(branchName),
                            Description = description,
                        });
                    }
                }

                // Collect any already-unlocked private beta depot sections
                var unlockedPrivateSections = new Dictionary<string, KeyValue>(StringComparer.OrdinalIgnoreCase);
                foreach (var branch in branches)
                {
                    if (branch.PasswordRequired && steam3.AppBetaPasswords.ContainsKey(branch.Name))
                    {
                        var privateSection = await steam3.GetPrivateBetaDepotSection(appId, branch.Name).ConfigureAwait(false);
                        if (privateSection != KeyValue.Invalid)
                        {
                            unlockedPrivateSections[branch.Name] = privateSection;
                        }
                    }
                }

                foreach (var depotSection in depotsSection.Children)
                {
                    if (depotSection.Children.Count == 0 || !uint.TryParse(depotSection.Name, out var depotId))
                    {
                        continue;
                    }

                    var depotName = depotSection["name"].AsString();
                    var config = depotSection["config"];
                    var osList = config != KeyValue.Invalid ? config["oslist"].AsString() ?? string.Empty : string.Empty;
                    var osArch = config != KeyValue.Invalid ? config["osarch"].AsString() ?? string.Empty : string.Empty;
                    var language = config != KeyValue.Invalid ? config["language"].AsString() ?? string.Empty : string.Empty;
                    var lowViolence = config != KeyValue.Invalid && config["lowviolence"].AsBoolean();
                    var optional = config != KeyValue.Invalid && config["optional"].AsBoolean();
                    var dlcAppId = depotSection["dlcappid"].AsUnsignedInteger();
                    var depotFromApp = depotSection["depotfromapp"].AsUnsignedInteger();
                    _ = ulong.TryParse(depotSection["maxsize"].Value, out var maxSize);

                    var branchManifests = new Dictionary<string, DepotBranchManifestInfo>(StringComparer.OrdinalIgnoreCase);
                    ParseBranchManifests(depotSection["manifests"], branchManifests);

                    if (branchManifests.Count == 0 && depotFromApp != 0 && depotFromApp != appId)
                    {
                        await steam3.RequestAppInfo(depotFromApp).ConfigureAwait(false);
                        var parentDepots = ContentDownloader.GetSteam3AppSection(depotFromApp, EAppInfoSection.Depots);
                        var parentDepot = parentDepots?[depotId.ToString()];
                        if (parentDepot != null && parentDepot != KeyValue.Invalid)
                        {
                            ParseBranchManifests(parentDepot["manifests"], branchManifests);
                            if (string.IsNullOrEmpty(depotName))
                            {
                                depotName = parentDepot["name"].AsString();
                            }
                        }
                    }

                    foreach (var (branchName, privateSection) in unlockedPrivateSections)
                    {
                        var privateDepot = privateSection[depotId.ToString()];
                        if (privateDepot != KeyValue.Invalid)
                        {
                            ParseBranchManifests(privateDepot["manifests"], branchManifests, branchName);
                        }
                    }

                    var hasDepotAccess = await ContentDownloader.AccountHasAccess(appId, depotId).ConfigureAwait(false);

                    depots.Add(new DepotInfo
                    {
                        DepotId = depotId,
                        Name = string.IsNullOrWhiteSpace(depotName) ? $"Depot {depotId}" : depotName,
                        OsList = osList,
                        OsArch = osArch,
                        Language = language,
                        LowViolence = lowViolence,
                        Optional = optional,
                        DlcAppId = dlcAppId,
                        SharedInstallFromAppId = depotFromApp,
                        MaxSize = maxSize,
                        HasAccess = hasDepotAccess,
                        BranchManifests = branchManifests,
                    });
                }
            }

            return new AppDetailsResult
            {
                AppId = appId,
                Name = name,
                Type = type,
                Developer = developer,
                Publisher = publisher,
                WorkshopDepotId = workshopDepotId,
                HasAccess = hasAppAccess,
                IsFreeToDownload = isFreeToDownload,
                Branches = branches,
                Depots = depots,
            };
        }

        private static void ParseBranchManifests(KeyValue manifestsKv, Dictionary<string, DepotBranchManifestInfo> target, string onlyBranch = null)
        {
            if (manifestsKv == null || manifestsKv == KeyValue.Invalid)
            {
                return;
            }

            foreach (var branchChild in manifestsKv.Children)
            {
                var branchName = branchChild.Name;
                if (string.IsNullOrEmpty(branchName))
                {
                    continue;
                }

                if (onlyBranch != null && !string.Equals(branchName, onlyBranch, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (ulong.TryParse(branchChild["gid"].Value, out var manifestId))
                {
                    _ = ulong.TryParse(branchChild["size"].Value, out var size);
                    _ = ulong.TryParse(branchChild["download"].Value, out var downloadSize);

                    target[branchName] = new DepotBranchManifestInfo
                    {
                        ManifestId = manifestId,
                        Size = size,
                        DownloadSize = downloadSize,
                    };
                }
            }
        }

        public static async Task<bool> UnlockBranchAsync(uint appId, string branch, string password)
        {
            var steam3 = ContentDownloader.Steam3;
            if (steam3 == null || !steam3.IsLoggedOn)
            {
                throw new InvalidOperationException("Not connected to Steam.");
            }

            await steam3.CheckAppBetaPassword(appId, password).ConfigureAwait(false);
            return steam3.AppBetaPasswords.ContainsKey(branch);
        }

        public static async Task<bool> TryRequestFreeLicenseAsync(uint appId)
        {
            var steam3 = ContentDownloader.Steam3;
            if (steam3 == null || !steam3.IsLoggedOn || steam3.steamUser.SteamID.AccountType == EAccountType.AnonUser)
            {
                return false;
            }

            var granted = await steam3.RequestFreeAppLicense(appId).ConfigureAwait(false);
            if (granted)
            {
                await steam3.RequestAppInfo(appId, true).ConfigureAwait(false);
            }

            return granted;
        }

        public static async Task<DepotManifest> FetchManifestAsync(
            uint appId,
            uint depotId,
            ulong manifestId,
            string branch,
            string installDirHint = null,
            CancellationToken cancellationToken = default)
        {
            var steam3 = ContentDownloader.Steam3;
            if (steam3 == null || !steam3.IsLoggedOn)
            {
                throw new InvalidOperationException("Not connected to Steam.");
            }

            await steam3.RequestAppInfo(appId).ConfigureAwait(false);

            if (!await ContentDownloader.AccountHasAccess(appId, depotId).ConfigureAwait(false))
            {
                throw new ContentDownloaderException($"Depot {depotId} is not available from this account.");
            }

            // Check local cache if an install directory is provided
            string configDir = null;
            if (!string.IsNullOrWhiteSpace(installDirHint))
            {
                configDir = Path.Combine(installDirHint, ".DepotDownloader");
                var cached = Util.LoadManifestFromFile(configDir, depotId, manifestId, false);
                if (cached != null)
                {
                    return cached;
                }
            }

            await steam3.RequestDepotKey(depotId, appId).ConfigureAwait(false);
            if (!steam3.DepotKeys.TryGetValue(depotId, out var depotKey))
            {
                throw new ContentDownloaderException($"No valid depot key for depot {depotId}.");
            }

            var containingAppId = appId;
            var depotsSection = ContentDownloader.GetSteam3AppSection(appId, EAppInfoSection.Depots);
            var depotChild = depotsSection?[depotId.ToString()];
            if (depotChild != null && depotChild != KeyValue.Invalid && depotChild["depotfromapp"] != KeyValue.Invalid)
            {
                var common = ContentDownloader.GetSteam3AppSection(appId, EAppInfoSection.Common);
                if (common == null || !common["FreeToDownload"].AsBoolean())
                {
                    containingAppId = depotChild["depotfromapp"].AsUnsignedInteger();
                }
            }

            var cdnPool = new CDNClientPool(steam3, containingAppId);
            await cdnPool.UpdateServerList().ConfigureAwait(false);

            ulong manifestRequestCode = 0;
            var manifestRequestCodeExpiration = DateTime.MinValue;
            DepotManifest manifest = null;

            for (var attempt = 0; attempt < 10 && manifest == null; attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                Server connection = null;
                try
                {
                    connection = cdnPool.GetConnection();

                    string cdnToken = null;
                    if (steam3.CDNAuthTokens.TryGetValue((depotId, connection.Host), out var authTokenPromise))
                    {
                        var tokenResult = await authTokenPromise.Task.ConfigureAwait(false);
                        cdnToken = tokenResult.Token;
                    }

                    var now = DateTime.Now;
                    if (manifestRequestCode == 0 || now >= manifestRequestCodeExpiration)
                    {
                        manifestRequestCode = await steam3.GetDepotManifestRequestCodeAsync(
                            depotId,
                            containingAppId,
                            manifestId,
                            branch).ConfigureAwait(false);
                        manifestRequestCodeExpiration = now.Add(TimeSpan.FromMinutes(5));

                        if (manifestRequestCode == 0)
                        {
                            throw new ContentDownloaderException($"Unable to obtain manifest request code for depot {depotId}, manifest {manifestId}.");
                        }
                    }

                    manifest = await cdnPool.CDNClient.DownloadManifestAsync(
                        depotId,
                        manifestId,
                        manifestRequestCode,
                        connection,
                        depotKey,
                        cdnPool.ProxyServer,
                        cdnToken).ConfigureAwait(false);

                    cdnPool.ReturnConnection(connection);
                }
                catch (SteamKitWebRequestException e)
                {
                    if (e.StatusCode == HttpStatusCode.Forbidden && connection != null && !steam3.CDNAuthTokens.ContainsKey((depotId, connection.Host)))
                    {
                        await steam3.RequestCDNAuthToken(containingAppId, depotId, connection).ConfigureAwait(false);
                        cdnPool.ReturnConnection(connection);
                        continue;
                    }

                    cdnPool.ReturnBrokenConnection(connection);

                    if (e.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.NotFound)
                    {
                        throw new ContentDownloaderException($"Steam CDN returned {(int)e.StatusCode} ({e.StatusCode}) for depot {depotId}, manifest {manifestId}.");
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (ContentDownloaderException)
                {
                    throw;
                }
                catch (Exception)
                {
                    cdnPool.ReturnBrokenConnection(connection);
                }
            }

            if (manifest == null)
            {
                throw new ContentDownloaderException($"Failed to download manifest {manifestId} for depot {depotId}.");
            }

            if (configDir != null)
            {
                Directory.CreateDirectory(configDir);
                Util.SaveManifestToFile(configDir, manifest);
            }

            return manifest;
        }

        public static async Task<List<OwnedAppInfo>> GetOwnedAppsAsync(CancellationToken cancellationToken = default)
        {
            var steam3 = ContentDownloader.Steam3;
            if (steam3 == null || !steam3.IsLoggedOn || steam3.Licenses == null)
            {
                return [];
            }

            var packageIds = steam3.Licenses.Select(x => x.PackageID).Distinct().ToList();
            await steam3.RequestPackageInfo(packageIds).ConfigureAwait(false);

            var appIds = new HashSet<uint>();
            foreach (var packageId in packageIds)
            {
                if (steam3.PackageInfo.TryGetValue(packageId, out var package) && package != null)
                {
                    foreach (var child in package.KeyValues["appids"].Children)
                    {
                        var appId = child.AsUnsignedInteger();
                        if (appId != 0)
                        {
                            appIds.Add(appId);
                        }
                    }
                }
            }

            await steam3.RequestAppInfoBatchAsync(appIds, cancellationToken).ConfigureAwait(false);

            var results = new List<OwnedAppInfo>(appIds.Count);
            foreach (var appId in appIds)
            {
                if (steam3.AppInfo.TryGetValue(appId, out var info) && info != null)
                {
                    var common = ContentDownloader.GetSteam3AppSection(appId, EAppInfoSection.Common);
                    var name = common?["name"].AsString();
                    if (string.IsNullOrWhiteSpace(name))
                    {
                        continue;
                    }

                    var type = common?["type"].AsString() ?? string.Empty;
                    results.Add(new OwnedAppInfo
                    {
                        AppId = appId,
                        Name = name,
                        Type = type,
                    });
                }
            }

            return results
                .OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
    }
}
