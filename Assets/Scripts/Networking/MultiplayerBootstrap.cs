using System;
using System.Threading;
using System.Threading.Tasks;
using DyingHorizon.Shared.Components;
using DyingHorizon.Shared.Math;
using DyingHorizon.Shared.Protocol;
using UnityEngine;

namespace DyingHorizon.Client
{
    public sealed class MultiplayerBootstrap : MonoBehaviour
    {
        [Header("Configuration")]
        public ClientConfig config;

        [Header("Subsystems")]
        public ClientInputCollector inputCollector;
        public ClientChunkRenderer chunkRenderer;
        public EntityViewManager entityViewManager;
        public ClientHudBridge hudBridge;
        public ClientCameraFollow2D cameraFollow;
        public ClientAtmosphereController atmosphereController;

        private ClientConfig _runtimeConfig;
        private WebSocketClientTransport _transport;
        private ClientEcsSession _session;
        private CancellationTokenSource _connectCts;

        private string _activeUrl;
        private string _activePlayerName;
        private bool _userRequestedDisconnect;
        private bool _helloSent;
        private bool _wasConnected;
        private int _reconnectAttempts;
        private float _reconnectTimer;
        private float _inputAccumulator;
        private float _pingTimer;
        private uint _clientTickCounter;
        private bool _cameraSnappedOnWelcome;

        public ClientEcsSession Session => _session;
        public ClientChunkRenderer ChunkRenderer => chunkRenderer;
        public EntityViewManager EntityViewManager => entityViewManager;
        public ClientConnectionState ConnectionState => _transport != null ? _transport.State : ClientConnectionState.Disconnected;
        public string LastTransportError => _transport != null ? _transport.LastError : null;

        private void Awake()
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            // Let the browser requestAnimationFrame loop pace frames cleanly and preserve mobile battery.
            Application.targetFrameRate = -1;
            QualitySettings.vSyncCount = 0;
#endif
            _runtimeConfig = config != null ? config : ClientConfig.CreateRuntimeDefault();
            _activeUrl = _runtimeConfig.ResolveEffectiveServerUrl();
            _activePlayerName = _runtimeConfig.ResolveEffectivePlayerName();

            if (inputCollector == null) inputCollector = GetComponent<ClientInputCollector>();
            if (chunkRenderer == null) chunkRenderer = GetComponent<ClientChunkRenderer>();
            if (entityViewManager == null) entityViewManager = GetComponent<EntityViewManager>();
            if (hudBridge == null) hudBridge = GetComponent<ClientHudBridge>();
            if (atmosphereController == null) atmosphereController = GetComponent<ClientAtmosphereController>();
            if (atmosphereController == null) atmosphereController = gameObject.AddComponent<ClientAtmosphereController>();

            if (cameraFollow == null && Camera.main != null)
            {
                cameraFollow = Camera.main.GetComponent<ClientCameraFollow2D>();
                if (cameraFollow == null)
                {
                    cameraFollow = Camera.main.gameObject.AddComponent<ClientCameraFollow2D>();
                }
            }

            if (entityViewManager != null && entityViewManager.cameraFollow == null)
            {
                entityViewManager.cameraFollow = cameraFollow;
            }
            if (atmosphereController != null && atmosphereController.targetCamera == null && Camera.main != null)
            {
                atmosphereController.targetCamera = Camera.main;
            }

            _transport = new WebSocketClientTransport();
            _session = new ClientEcsSession();
            _session.OnWelcomeReceived += HandleWelcomeReceived;
            _session.OnCombatEvent += HandleCombatEvent;

            if (hudBridge != null)
            {
                hudBridge.Bind(this, inputCollector, _activeUrl, _activePlayerName);
            }
        }

        private void Start()
        {
            if (_runtimeConfig.autoConnectOnStart)
            {
                Connect(_activeUrl, _activePlayerName);
            }
        }

        private void Update()
        {
            if (_transport == null || _session == null)
            {
                return;
            }

            float now = Time.unscaledTime;
            float dt = Time.deltaTime;

            if (_transport.IsOpen)
            {
                _wasConnected = true;
                _reconnectAttempts = 0;
                if (!_helloSent)
                {
                    _helloSent = true;
                    _session.SendHello(_transport, _activePlayerName);
                    _session.SendPing(_transport);
                    _pingTimer = 0f;
                }
            }
            else if (_wasConnected && !_userRequestedDisconnect)
            {
                _wasConnected = false;
                _helloSent = false;
                if (entityViewManager != null)
                {
                    entityViewManager.ClearAllViews();
                }
                if (_runtimeConfig.autoReconnect && _reconnectAttempts < _runtimeConfig.maxReconnectAttempts)
                {
                    _reconnectTimer = _runtimeConfig.reconnectDelaySeconds;
                }
            }

            if (!_transport.IsOpen &&
                _transport.State != ClientConnectionState.Connecting &&
                !_userRequestedDisconnect &&
                _reconnectTimer > 0f)
            {
                _reconnectTimer -= Time.unscaledDeltaTime;
                if (_reconnectTimer <= 0f)
                {
                    _reconnectAttempts++;
                    StartConnectTask(_activeUrl);
                }
            }

            _session.ProcessIncomingPackets(_transport, now);
            _session.UpdateFrame(dt);

            if (_session.HasWelcome)
            {
                float sendInterval = 1f / Mathf.Max(10, _runtimeConfig.inputSendRateHz);
                _inputAccumulator += dt;
                if (_inputAccumulator > sendInterval * 3f)
                {
                    _inputAccumulator = sendInterval * 3f;
                }

                while (_inputAccumulator >= sendInterval)
                {
                    _inputAccumulator -= sendInterval;
                    StepClientInputTick(sendInterval, now);
                }

                _pingTimer += dt;
                if (_pingTimer >= _runtimeConfig.pingIntervalSeconds)
                {
                    _pingTimer = 0f;
                    _session.SendPing(_transport);
                }

                if (_session.TryGetLocalPlayerWorldPosition(out Vec2 localPos))
                {
                    if (chunkRenderer != null)
                    {
                        chunkRenderer.UpdateAroundWorldPosition(new Vector2(localPos.X, localPos.Y));
                    }
                }

                Vector2 aimOverride = inputCollector != null ? inputCollector.CurrentAimDirection : Vector2.right;
                if (entityViewManager != null)
                {
                    entityViewManager.SyncViews(_session, now, _runtimeConfig.interpolationDelay, aimOverride, dt);

                    if (cameraFollow != null && entityViewManager.LocalPlayerTransform != null)
                    {
                        cameraFollow.target = entityViewManager.LocalPlayerTransform;
                        if (!_cameraSnappedOnWelcome)
                        {
                            cameraFollow.SnapToTarget();
                            _cameraSnappedOnWelcome = true;
                        }
                    }
                }

                if (atmosphereController != null)
                {
                    Transform playerTr = entityViewManager != null ? entityViewManager.LocalPlayerTransform : null;
                    atmosphereController.SyncAtmosphere(_session, playerTr, aimOverride, dt);
                }
            }
        }

        public void Connect(string serverUrl, string playerName)
        {
            _activeUrl = string.IsNullOrWhiteSpace(serverUrl) ? ClientConfig.DefaultServerUrl : serverUrl.Trim();
            _activePlayerName = string.IsNullOrWhiteSpace(playerName) ? ClientConfig.DefaultPlayerName : playerName.Trim();
            _userRequestedDisconnect = false;
            _reconnectAttempts = 0;
            _reconnectTimer = 0f;
            _helloSent = false;
            _wasConnected = false;
            _cameraSnappedOnWelcome = false;

            if (entityViewManager != null)
            {
                entityViewManager.ClearAllViews();
            }

            if (chunkRenderer != null)
            {
                chunkRenderer.ClearAll();
            }

            _session.Reset();
            StartConnectTask(_activeUrl);
        }

        public void Disconnect()
        {
            _userRequestedDisconnect = true;
            _reconnectTimer = 0f;
            _helloSent = false;
            _wasConnected = false;

            CancelPendingConnect();

            if (_transport != null && _transport.IsOpen)
            {
                _session.SendDisconnect(_transport, DisconnectReason.ClientQuit);
            }

            if (_transport != null)
            {
                _transport.Close();
            }

            if (entityViewManager != null)
            {
                entityViewManager.ClearAllViews();
            }

            if (_session != null)
            {
                _session.Reset();
            }
        }

        private void StepClientInputTick(float stepDt, float now)
        {
            if (inputCollector == null || !_session.TryGetLocalPlayerWorldPosition(out Vec2 localPos))
            {
                return;
            }

            inputCollector.SyncActiveWeaponSlot(_session.LocalVitals.ActiveWeaponSlot);
            inputCollector.SyncLocalStamina(_session.LocalVitals.Stamina);
            bool isDead = _session.LocalVitals.RunState == SurvivorRunState.Dead;
            _clientTickCounter++;

            C2S_Input cmd = inputCollector.ConsumeInputForTick(new Vector2(localPos.X, localPos.Y), isDead, _clientTickCounter);
            _session.SubmitLocalInput(_transport, cmd, stepDt, now);
        }

        private void HandleWelcomeReceived(S2C_Welcome welcome)
        {
            _cameraSnappedOnWelcome = false;
            _clientTickCounter = welcome.ServerTick;

            // Always clear pooled views on Welcome so auto-reconnects / server restarts never leave stale NetId views.
            if (entityViewManager != null)
            {
                entityViewManager.ClearAllViews();
            }

            if (chunkRenderer != null)
            {
                chunkRenderer.Initialize(_session.WorldGenerator, _session.WorldCollision, _runtimeConfig.chunkWindowRadius);
                chunkRenderer.UpdateAroundWorldPosition(new Vector2(welcome.SpawnX, welcome.SpawnY));
            }

            Debug.Log(string.Format(
                "[MultiplayerBootstrap] Connected! NetId={0}, Seed={1}, Map={2}x{3} chunks, TickRate={4}Hz, Spawn=({5:F1},{6:F1})",
                welcome.PlayerNetId,
                welcome.WorldSeed,
                welcome.ChunksX,
                welcome.ChunksY,
                welcome.TickRateHz,
                welcome.SpawnX,
                welcome.SpawnY));
        }

        private void HandleCombatEvent(CombatEvent ev)
        {
            if (entityViewManager != null)
            {
                entityViewManager.HandleCombatEvent(in ev);
            }
        }

        private void StartConnectTask(string url)
        {
            CancelPendingConnect();

            if (!Uri.TryCreate(url, UriKind.Absolute, out Uri endpoint) ||
                (endpoint.Scheme != "ws" && endpoint.Scheme != "wss"))
            {
                Debug.LogError("[MultiplayerBootstrap] Invalid WebSocket URL: " + url);
                return;
            }

            _connectCts = new CancellationTokenSource();
            CancellationToken ct = _connectCts.Token;

#if UNITY_WEBGL && !UNITY_EDITOR
            // Single-threaded WASM cannot spawn ThreadPool workers; browser WebSocket opens asynchronously.
            try
            {
                _ = _transport.ConnectAsync(endpoint, ct);
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[MultiplayerBootstrap] WebGL connect failed (" + endpoint + "): " + ex.Message);
            }
#else
            Task.Run(async () =>
            {
                try
                {
                    await _transport.ConnectAsync(endpoint, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                }
                catch (Exception ex)
                {
                    Debug.LogWarning("[MultiplayerBootstrap] Connect failed (" + endpoint + "): " + ex.Message);
                }
            }, ct);
#endif
        }

        private void CancelPendingConnect()
        {
            if (_connectCts != null)
            {
                try { _connectCts.Cancel(); } catch { }
                _connectCts.Dispose();
                _connectCts = null;
            }
        }

        private void OnApplicationQuit()
        {
            CleanupTransport();
        }

        private void OnDestroy()
        {
            if (_session != null)
            {
                _session.OnWelcomeReceived -= HandleWelcomeReceived;
                _session.OnCombatEvent -= HandleCombatEvent;
            }

            CleanupTransport();
        }

        private void CleanupTransport()
        {
            CancelPendingConnect();
            if (_transport != null)
            {
                if (_transport.IsOpen && _session != null)
                {
                    _session.SendDisconnect(_transport, DisconnectReason.ClientQuit);
                }

                _transport.Dispose();
                _transport = null;
            }
        }
    }
}
