// This file is subject to the terms and conditions defined
// in file 'LICENSE', which is part of this source code package.

using System;
using System.Threading.Tasks;
using SteamKit2.Authentication;

namespace DepotDownloader
{
    // This is practically copied from https://github.com/SteamRE/SteamKit/blob/master/SteamKit2/SteamKit2/Steam/Authentication/UserConsoleAuthenticator.cs
    internal class ConsoleAuthenticator : IAuthenticator
    {
        /// <inheritdoc />
        public async Task<string> GetDeviceCodeAsync(bool previousCodeWasIncorrect)
        {
            if (DownloaderEvents.RequestDeviceCodeAsync != null)
            {
                return await DownloaderEvents.RequestDeviceCodeAsync(previousCodeWasIncorrect).ConfigureAwait(false);
            }

            if (previousCodeWasIncorrect)
            {
                Console.Error.WriteLine("The previous 2-factor auth code you have provided is incorrect.");
            }

            string code;

            do
            {
                Console.Error.Write("STEAM GUARD! Please enter your 2-factor auth code from your authenticator app: ");
                code = Console.ReadLine()?.Trim();

                if (code == null)
                {
                    break;
                }
            }
            while (string.IsNullOrEmpty(code));

            return code!;
        }

        /// <inheritdoc />
        public async Task<string> GetEmailCodeAsync(string email, bool previousCodeWasIncorrect)
        {
            if (DownloaderEvents.RequestEmailCodeAsync != null)
            {
                return await DownloaderEvents.RequestEmailCodeAsync(email, previousCodeWasIncorrect).ConfigureAwait(false);
            }

            if (previousCodeWasIncorrect)
            {
                Console.Error.WriteLine("The previous 2-factor auth code you have provided is incorrect.");
            }

            string code;

            do
            {
                Console.Error.Write($"STEAM GUARD! Please enter the auth code sent to the email at {email}: ");
                code = Console.ReadLine()?.Trim();

                if (code == null)
                {
                    break;
                }
            }
            while (string.IsNullOrEmpty(code));

            return code!;
        }

        /// <inheritdoc />
        public Task<bool> AcceptDeviceConfirmationAsync()
        {
            if (ContentDownloader.Config.SkipAppConfirmation)
            {
                return Task.FromResult(false);
            }

            if (DownloaderEvents.DeviceConfirmationPrompt != null)
            {
                DownloaderEvents.DeviceConfirmationPrompt("Confirm sign in on your Steam Mobile App...");
                return Task.FromResult(true);
            }

            Console.Error.WriteLine("STEAM GUARD! Use the Steam Mobile App to confirm your sign in...");

            return Task.FromResult(true);
        }
    }
}
