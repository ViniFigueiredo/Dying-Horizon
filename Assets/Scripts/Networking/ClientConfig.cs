using System;
using UnityEngine;

namespace DyingHorizon.Client
{
    [CreateAssetMenu(fileName = "ClientConfig", menuName = "DyingHorizon/Multiplayer Client Config")]
    public sealed class ClientConfig : ScriptableObject
    {
        public const string DefaultServerUrl = "ws://127.0.0.1:8080/ws";
        public const string DefaultPlayerName = "Survivor";

        [Header("Connection")]
        [Tooltip("WebSocket server endpoint (ws:// for local, wss:// for GCP Cloud Run).")]
        public string serverUrl = DefaultServerUrl;

        [Tooltip("Survivor display name sent in C2S_Hello (max 24 UTF-8 bytes).")]
        public string playerName = DefaultPlayerName;

        [Tooltip("Automatically connect when MultiplayerBootstrap starts.")]
        public bool autoConnectOnStart = true;

        [Header("Networking & Prediction")]
        [Tooltip("Remote entity snapshot interpolation delay in seconds (0.10s = 2 server ticks at 20 Hz).")]
        [Range(0.02f, 0.30f)]
        public float interpolationDelay = 0.10f;

        [Tooltip("Outgoing C2S_Input rate in Hz (matches authoritative 20 Hz server tick).")]
        [Range(10, 60)]
        public int inputSendRateHz = 20;

        [Tooltip("Seconds between C2S_Ping keepalive/RTT probes.")]
        [Range(0.5f, 10f)]
        public float pingIntervalSeconds = 2.0f;

        [Header("Reconnect Policy")]
        public bool autoReconnect = true;
        [Range(0.5f, 15f)]
        public float reconnectDelaySeconds = 2.5f;
        [Range(0, 50)]
        public int maxReconnectAttempts = 10;

        [Header("Chunk Streaming")]
        [Tooltip("Chunk radius around local player (2 = 5x5 chunk window = 80x80 tiles).")]
        [Range(1, 4)]
        public int chunkWindowRadius = 2;

        public string ResolveEffectiveServerUrl()
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            string webUrl = WebGlPwaBridge.GetAutoServerUrl();
            if (!string.IsNullOrWhiteSpace(webUrl))
            {
                return webUrl.Trim();
            }
#endif
            string cliUrl = ReadCliArg("-serverUrl", "--serverUrl");
            if (!string.IsNullOrWhiteSpace(cliUrl))
            {
                return cliUrl.Trim();
            }

            return string.IsNullOrWhiteSpace(serverUrl) ? DefaultServerUrl : serverUrl.Trim();
        }

        public string ResolveEffectivePlayerName()
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            string webName = WebGlPwaBridge.GetAutoPlayerName();
            if (!string.IsNullOrWhiteSpace(webName))
            {
                return webName.Trim();
            }
#endif
            string cliName = ReadCliArg("-playerName", "--playerName");
            if (!string.IsNullOrWhiteSpace(cliName))
            {
                return cliName.Trim();
            }

            return string.IsNullOrWhiteSpace(playerName) ? DefaultPlayerName : playerName.Trim();
        }

        public static ClientConfig CreateRuntimeDefault()
        {
            ClientConfig cfg = CreateInstance<ClientConfig>();
            cfg.hideFlags = HideFlags.DontSave;
            return cfg;
        }

        public static string ReadCliArg(string shortFlag, string longFlag)
        {
            string[] args = Environment.GetCommandLineArgs();
            if (args == null || args.Length == 0)
            {
                return null;
            }

            for (int i = 0; i < args.Length; i++)
            {
                string arg = args[i];
                if (string.IsNullOrEmpty(arg))
                {
                    continue;
                }

                if (TryExtractFlagValue(arg, shortFlag, out string val) ||
                    TryExtractFlagValue(arg, longFlag, out val))
                {
                    return val;
                }

                if ((string.Equals(arg, shortFlag, StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(arg, longFlag, StringComparison.OrdinalIgnoreCase)) &&
                    i + 1 < args.Length)
                {
                    return args[i + 1];
                }
            }

            return null;
        }

        private static bool TryExtractFlagValue(string arg, string flag, out string value)
        {
            string prefix = flag + "=";
            if (arg.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                value = arg.Substring(prefix.Length);
                return true;
            }

            value = null;
            return false;
        }
    }
}
