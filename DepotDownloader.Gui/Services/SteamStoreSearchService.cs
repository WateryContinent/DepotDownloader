// This file is subject to the terms and conditions defined
// in file 'LICENSE', which is part of this source code package.

using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DepotDownloader.Gui.Services
{
    internal sealed class StoreSearchItem
    {
        public uint AppId { get; init; }
        public string Name { get; init; }
        public string Type { get; init; }
        public string TinyImageUrl { get; init; }
        public string HeaderImageUrl { get; init; }
        public string PriceText { get; init; }
        public string PlatformsText { get; init; }
    }

    internal static class SteamStoreSearchService
    {
        private static readonly HttpClient Client = CreateClient();

        private static HttpClient CreateClient()
        {
            var client = HttpClientFactory.CreateHttpClient();
            client.Timeout = TimeSpan.FromSeconds(15);
            return client;
        }

        public static string GetHeaderImageUrl(uint appId)
        {
            return $"https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/{appId}/header.jpg";
        }

        public static string GetCapsuleImageUrl(uint appId)
        {
            return $"https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/{appId}/capsule_231x87.jpg";
        }

        public static async Task<List<StoreSearchItem>> SearchGamesAsync(string query, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(query))
            {
                return [];
            }

            var trimmed = query.Trim();
            var results = new List<StoreSearchItem>();

            // If user typed a numeric AppID, try fetching its Store details directly first
            if (uint.TryParse(trimmed, out var directAppId) && directAppId > 0)
            {
                var direct = await TryGetStoreAppSummaryAsync(directAppId, cancellationToken).ConfigureAwait(false);
                if (direct != null)
                {
                    results.Add(direct);
                }
                else
                {
                    results.Add(new StoreSearchItem
                    {
                        AppId = directAppId,
                        Name = $"App {directAppId} (Direct AppID)",
                        Type = "app",
                        TinyImageUrl = GetCapsuleImageUrl(directAppId),
                        HeaderImageUrl = GetHeaderImageUrl(directAppId),
                        PriceText = "Steam3 Lookup",
                        PlatformsText = string.Empty,
                    });
                }
            }

            var url = $"https://store.steampowered.com/api/storesearch/?term={Uri.EscapeDataString(trimmed)}&l=english&cc=US";
            using var response = await Client.GetAsync(url, cancellationToken).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);

            if (doc.RootElement.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in items.EnumerateArray())
                {
                    var id = item.TryGetProperty("id", out var idProp) && idProp.TryGetUInt32(out var parsedId) ? parsedId : 0;
                    if (id == 0)
                    {
                        continue;
                    }

                    // Avoid duplicating direct AppID hit
                    if (results.Exists(r => r.AppId == id))
                    {
                        continue;
                    }

                    var name = item.TryGetProperty("name", out var nameProp) ? nameProp.GetString() : $"App {id}";
                    var type = item.TryGetProperty("type", out var typeProp) ? typeProp.GetString() : "app";
                    var tinyImage = item.TryGetProperty("tiny_image", out var imgProp) ? imgProp.GetString() : GetCapsuleImageUrl(id);

                    var priceText = "Free / N/A";
                    if (item.TryGetProperty("price", out var priceProp) && priceProp.ValueKind == JsonValueKind.Object)
                    {
                        var finalPrice = priceProp.TryGetProperty("final", out var fp) && fp.TryGetInt32(out var fpVal) ? fpVal : 0;
                        var currency = priceProp.TryGetProperty("currency", out var cur) ? cur.GetString() : "USD";
                        priceText = finalPrice == 0 ? "Free" : $"{currency} {finalPrice / 100.0:0.00}";
                    }

                    var platforms = new List<string>(3);
                    if (item.TryGetProperty("platforms", out var platProp) && platProp.ValueKind == JsonValueKind.Object)
                    {
                        if (platProp.TryGetProperty("windows", out var win) && win.ValueKind == JsonValueKind.True) platforms.Add("Win");
                        if (platProp.TryGetProperty("mac", out var mac) && mac.ValueKind == JsonValueKind.True) platforms.Add("Mac");
                        if (platProp.TryGetProperty("linux", out var lin) && lin.ValueKind == JsonValueKind.True) platforms.Add("Linux");
                    }

                    results.Add(new StoreSearchItem
                    {
                        AppId = id,
                        Name = name,
                        Type = type,
                        TinyImageUrl = tinyImage,
                        HeaderImageUrl = GetHeaderImageUrl(id),
                        PriceText = priceText,
                        PlatformsText = string.Join(" / ", platforms),
                    });
                }
            }

            return results;
        }

        public static async Task<StoreSearchItem> TryGetStoreAppSummaryAsync(uint appId, CancellationToken cancellationToken = default)
        {
            try
            {
                var url = $"https://store.steampowered.com/api/appdetails?appids={appId}&l=english&cc=US";
                using var response = await Client.GetAsync(url, cancellationToken).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    return null;
                }

                await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);

                if (!doc.RootElement.TryGetProperty(appId.ToString(), out var entry))
                {
                    return null;
                }

                if (!entry.TryGetProperty("success", out var successProp) || successProp.ValueKind != JsonValueKind.True)
                {
                    return null;
                }

                if (!entry.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
                {
                    return null;
                }

                var name = data.TryGetProperty("name", out var nameProp) ? nameProp.GetString() : $"App {appId}";
                var type = data.TryGetProperty("type", out var typeProp) ? typeProp.GetString() : "app";
                var header = data.TryGetProperty("header_image", out var hdrProp) ? hdrProp.GetString() : GetHeaderImageUrl(appId);
                var isFree = data.TryGetProperty("is_free", out var freeProp) && freeProp.ValueKind == JsonValueKind.True;

                var priceText = isFree ? "Free" : string.Empty;
                if (!isFree && data.TryGetProperty("price_overview", out var priceOverview) && priceOverview.TryGetProperty("final_formatted", out var formatted))
                {
                    priceText = formatted.GetString();
                }

                var platforms = new List<string>(3);
                if (data.TryGetProperty("platforms", out var platProp) && platProp.ValueKind == JsonValueKind.Object)
                {
                    if (platProp.TryGetProperty("windows", out var win) && win.ValueKind == JsonValueKind.True) platforms.Add("Win");
                    if (platProp.TryGetProperty("mac", out var mac) && mac.ValueKind == JsonValueKind.True) platforms.Add("Mac");
                    if (platProp.TryGetProperty("linux", out var lin) && lin.ValueKind == JsonValueKind.True) platforms.Add("Linux");
                }

                return new StoreSearchItem
                {
                    AppId = appId,
                    Name = name,
                    Type = type,
                    TinyImageUrl = GetCapsuleImageUrl(appId),
                    HeaderImageUrl = header,
                    PriceText = priceText,
                    PlatformsText = string.Join(" / ", platforms),
                };
            }
            catch
            {
                return null;
            }
        }

        public static async Task<ImageSource> LoadImageAsync(string url, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(url))
            {
                return null;
            }

            try
            {
                var bytes = await Client.GetByteArrayAsync(url, cancellationToken).ConfigureAwait(false);
                using var ms = new MemoryStream(bytes);
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.StreamSource = ms;
                bitmap.EndInit();
                bitmap.Freeze();
                return bitmap;
            }
            catch
            {
                return null;
            }
        }
    }
}
