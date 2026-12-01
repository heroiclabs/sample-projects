// Copyright 2025 The Nakama Authors
//
// Licensed under the Apache License, Version 2.0 (the "License");
// you may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//
// http://www.apache.org/licenses/LICENSE-2.0
//
// Unless required by applicable law or agreed to in writing, software
// distributed under the License is distributed on an "AS IS" BASIS,
// WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
// See the License for the specific language governing permissions and
// limitations under the License.

using System;
using System.Threading.Tasks;
using Nakama;
using Hiro;
using UnityEngine;
using Hiro.Unity;
using Hiro.System;

namespace HiroTeams
{
    public sealed class HiroTeamsCoordinator : HiroCoordinator
    {
        [Header("Overrides Nakama Settings")] [SerializeField]
        private bool localHost;

        public bool IsLocalHost => localHost;

        [Header("Nakama Settings")] [SerializeField]
        private string scheme = "https";
        [SerializeField]
        private string host = "sample-prjcts.eu-west1-a.nakamacloud.io";
        [SerializeField]
        private int port = 443;
        [SerializeField]
        private string serverKey = "uNezOE3FOprj6nPs";

        public event Action<Exception> ReceivedStartError;
        public event Action<ISession> ReceivedStartSuccess;

        protected override Task<Systems> CreateSystemsAsync()
        {
            var logger = new Hiro.Unity.Logger();
            var monitor = NetworkMonitor.Default;

            var client = localHost
                ? new Client("http", "127.0.0.1", 7350, "defaultkey", UnityWebRequestAdapter.Instance)
                : new Client(scheme, host, port, serverKey, UnityWebRequestAdapter.Instance);

            var env = localHost ? "local" : "heroiclabs";
            var nakamaSystem = new NakamaSystem(logger, client, NakamaAuthorizerFunc(env));

            var storage = MemoryStorage.Default;

            // Register necessary Hiro Systems
            var systems = new Systems(nameof(HiroTeamsCoordinator), monitor, storage, logger);
            systems.Add(nakamaSystem);
            var teamsSystem = new TeamsSystem(logger, nakamaSystem);
            systems.Add(teamsSystem);
            var economySystem = new EconomySystem(logger, nakamaSystem, EconomyStoreType.Unspecified);
            systems.Add(economySystem);

            return Task.FromResult(systems);
        }

        public static NakamaSystem.AuthorizerFunc NakamaAuthorizerFunc(string env = "default", int index = 0)
        {
            const string playerPrefsAuthToken = "nakama.AuthToken";
            const string playerPrefsRefreshToken = "nakama.RefreshToken";
            const string playerPrefsDeviceId = "nakama.DeviceId";

            var keySuffix = $"{env}_{index}";

            return async client =>
            {
                // Attempt to load a previous session if it is still valid.
                var authToken = PlayerPrefs.GetString($"{playerPrefsAuthToken}_{keySuffix}");
                var refreshToken = PlayerPrefs.GetString($"{playerPrefsRefreshToken}_{keySuffix}");
                var session = Session.Restore(authToken, refreshToken);

                // Add an hour, so we check whether the token is within an hour of expiration to refresh it.
                var expiredDate = DateTime.UtcNow.AddHours(1);
                if (session != null && !session.HasRefreshExpired(expiredDate))
                {
                    try
                    {
                        // Validate the session by refreshing it
                        session = await client.SessionRefreshAsync(session);
                        PlayerPrefs.SetString($"{playerPrefsAuthToken}_{keySuffix}", session.AuthToken);
                        PlayerPrefs.SetString($"{playerPrefsRefreshToken}_{keySuffix}", session.RefreshToken);
                        return session;
                    }
                    catch (ApiResponseException e) when (
                        e.Message.Contains("Refresh token invalid or expired") ||
                        e.Message.Contains("User account not found"))
                    {
                        Debug.LogWarning($"Stored session invalid ({e.Message}), clearing tokens and re-authenticating...");
                        PlayerPrefs.DeleteKey($"{playerPrefsAuthToken}_{keySuffix}");
                        PlayerPrefs.DeleteKey($"{playerPrefsRefreshToken}_{keySuffix}");
                    }
                }

                // Attempt to read the device ID to use for Authentication.
                var deviceId = PlayerPrefs.GetString($"{playerPrefsDeviceId}_{env}", SystemInfo.deviceUniqueIdentifier);
                if (deviceId == SystemInfo.unsupportedIdentifier)
                {
                    deviceId = Guid.NewGuid().ToString();
                }

                session = await client.AuthenticateDeviceAsync($"{deviceId}_{index}");

                // Store tokens to avoid needing to re-authenticate next time.
                PlayerPrefs.SetString($"{playerPrefsDeviceId}_{env}", deviceId);
                PlayerPrefs.SetString($"{playerPrefsAuthToken}_{keySuffix}", session.AuthToken);
                PlayerPrefs.SetString($"{playerPrefsRefreshToken}_{keySuffix}", session.RefreshToken);

                if (session.Created)
                {
                    Debug.LogFormat("New user account '{0}' created.", session.UserId);
                }

                return session;
            };
        }

        protected override void SystemsInitializeCompleted()
        {
            var nakamaSystem = Instance.GetSystem<NakamaSystem>();
            ReceivedStartSuccess?.Invoke(nakamaSystem.Session);
        }

        protected override void SystemsInitializeFailed(Exception e)
        {
            ReceivedStartError?.Invoke(e);
        }
    }
}
