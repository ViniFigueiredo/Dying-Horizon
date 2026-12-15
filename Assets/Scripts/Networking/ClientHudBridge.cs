using System;
using System.Collections.Generic;
using DyingHorizon.Shared.Components;
using DyingHorizon.Shared.Math;
using DyingHorizon.Shared.Protocol;
using DyingHorizon.Shared.World;
using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;

namespace DyingHorizon.Client
{
    public sealed class ClientHudBridge : MonoBehaviour
    {
        private const string ServerUrlControlName = "DH_ServerUrlInput";
        private const string PlayerNameControlName = "DH_PlayerNameInput";
        private const int MinimapResolution = 128;

        [Header("HUD Text & Panels")]
        public TextMeshProUGUI goalText;
        public TextMeshProUGUI healthText;
        public TextMeshProUGUI statusText;
        public TextMeshProUGUI controlsText;
        public TextMeshProUGUI networkInfoText;
        public GameObject deathPanel;
        public GameObject noticePanel;
        public TextMeshProUGUI noticeText;

        [Header("Overlays & Minimap")]
        public bool showConnectOverlay = false;
        public bool showMinimap = true;
        public bool showFallbackVitalsIfNoTmp = true;

        private MultiplayerBootstrap _bootstrap;
        private ClientInputCollector _inputCollector;
        private string _urlInput = ClientConfig.DefaultServerUrl;
        private string _nameInput = ClientConfig.DefaultPlayerName;
        private bool _inputsInitialized;
        private bool _hasObservedState;
        private ClientConnectionState _lastObservedState;
        private bool _autoCollapsedForCurrentConnection;
        private int _lastScaledFontBucket = -1;
        private bool _canvasLayoutCaptured;
        private bool _lastAppliedMobileCanvasLayout;

        // Live procedural minimap state (generated lazily across frames to avoid connect hitch)
        private Texture2D _minimapTex;
        private Color32[] _minimapPixels;
        private int _minimapWorldSeed = int.MinValue;
        private int _minimapChunksX;
        private int _minimapChunksY;
        private int _minimapNextRow;
        private bool _minimapDirty;
        private readonly List<Vec2> _remotePlayerPositionsScratch = new List<Vec2>(32);

        private RectTransform _headerPanelRect;
        private Vector2 _desktopHeaderSizeDelta;
        private RectTransform _networkPanelRect;
        private Vector2 _desktopNetworkSizeDelta;
        private RectTransform _noticePanelRect;
        private Vector2 _desktopNoticeAnchoredPos;

        private GUIStyle _boxStyle;
        private GUIStyle _labelStyle;
        private GUIStyle _smallBoldStyle;
        private GUIStyle _smallRightStyle;
        private GUIStyle _microCenterStyle;
        private GUIStyle _keyBadgeStyle;
        private GUIStyle _headerStyle;
        private GUIStyle _ammoStyle;
        private GUIStyle _bleedStyle;
        private GUIStyle _textFieldStyle;
        private GUIStyle _buttonStyle;
        private GUIStyle _toggleButtonStyle;

        private Texture2D _panelBgTex;
        private Texture2D _slotBgTex;
        private Texture2D _slotActiveBgTex;
        private Texture2D _slotLockedBgTex;
        private Texture2D _buttonBgTex;
        private Texture2D _buttonHoverTex;
        private Texture2D _fieldBgTex;
        private Texture2D _whitePixelTex;
        private bool _pointerOverHudThisRepaint;

        public bool IsMobileMode => (_inputCollector != null && _inputCollector.IsMobileMode) || Application.isMobilePlatform;

        public void Bind(MultiplayerBootstrap bootstrap, ClientInputCollector inputCollector, string initialUrl, string initialName)
        {
            _bootstrap = bootstrap;
            _inputCollector = inputCollector;
            if (!_inputsInitialized)
            {
                _urlInput = string.IsNullOrWhiteSpace(initialUrl) ? ClientConfig.DefaultServerUrl : initialUrl;
                _nameInput = string.IsNullOrWhiteSpace(initialName) ? ClientConfig.DefaultPlayerName : initialName;
                _inputsInitialized = true;
            }
        }

        private void Update()
        {
            Keyboard kb = Keyboard.current;
            bool typing = _inputCollector != null && _inputCollector.ExternalUiTextFocus;
            if (kb != null && !typing)
            {
                if (kb.f1Key.wasPressedThisFrame)
                {
                    showConnectOverlay = !showConnectOverlay;
                }
                if (kb.mKey.wasPressedThisFrame)
                {
                    showMinimap = !showMinimap;
                }
            }

            SyncOverlayWithConnectionState();
            ApplyResponsiveCanvasLayout(IsMobileMode);
            UpdateTmpHud();
            StepMinimapGeneration();
            PushWebGlHudContext();
        }

        private void OnDestroy()
        {
            DestroyOwnedTexture(ref _panelBgTex);
            DestroyOwnedTexture(ref _slotBgTex);
            DestroyOwnedTexture(ref _slotActiveBgTex);
            DestroyOwnedTexture(ref _slotLockedBgTex);
            DestroyOwnedTexture(ref _buttonBgTex);
            DestroyOwnedTexture(ref _buttonHoverTex);
            DestroyOwnedTexture(ref _fieldBgTex);
            DestroyOwnedTexture(ref _whitePixelTex);
            DestroyOwnedTexture(ref _minimapTex);
        }

        private void PushWebGlHudContext()
        {
            if (_bootstrap == null || _bootstrap.Session == null)
            {
                return;
            }

            ClientEcsSession session = _bootstrap.Session;
            LocalPlayerVitalsDto v = session.LocalVitals;
            bool isDead = session.HasWelcome && v.RunState == SurvivorRunState.Dead;
            int activeWeaponSlot = session.HasWelcome ? v.ActiveWeaponSlot : -1;
            int onlinePlayers = session.OnlinePlayerCount;
            bool isBleeding = session.HasWelcome && !isDead && (v.StatusFlags & SurvivorStatusFlags.Bleeding) != 0;
            int bandages = session.HasWelcome ? v.Bandages : 0;
            WebGlPwaBridge.SetHudContext(isDead, activeWeaponSlot, onlinePlayers, isBleeding, bandages);
        }

        private void ApplyResponsiveCanvasLayout(bool isMobile)
        {
            if (!_canvasLayoutCaptured)
            {
                CaptureDesktopCanvasLayout();
                _canvasLayoutCaptured = true;
                _lastAppliedMobileCanvasLayout = !isMobile;
            }

            if (_lastAppliedMobileCanvasLayout == isMobile)
            {
                return;
            }

            _lastAppliedMobileCanvasLayout = isMobile;

            if (_headerPanelRect != null)
            {
                _headerPanelRect.sizeDelta = isMobile
                    ? new Vector2(560f, 44f)
                    : _desktopHeaderSizeDelta;
            }

            if (_networkPanelRect != null)
            {
                _networkPanelRect.sizeDelta = isMobile
                    ? new Vector2(360f, _desktopNetworkSizeDelta.y)
                    : _desktopNetworkSizeDelta;
            }

            if (_noticePanelRect != null)
            {
                _noticePanelRect.anchoredPosition = isMobile
                    ? new Vector2(_desktopNoticeAnchoredPos.x, 96f)
                    : new Vector2(_desktopNoticeAnchoredPos.x, 128f);
            }
        }

        private void CaptureDesktopCanvasLayout()
        {
            if (goalText != null && goalText.transform.parent != null)
            {
                _headerPanelRect = goalText.transform.parent as RectTransform;
                if (_headerPanelRect != null)
                {
                    _desktopHeaderSizeDelta = _headerPanelRect.sizeDelta;
                }
            }

            if (networkInfoText != null && networkInfoText.transform.parent != null)
            {
                _networkPanelRect = networkInfoText.transform.parent as RectTransform;
                if (_networkPanelRect != null)
                {
                    _desktopNetworkSizeDelta = _networkPanelRect.sizeDelta;
                }
            }

            GameObject noticeObj = noticePanel;
            if (noticeObj == null && noticeText != null && noticeText.transform.parent != null)
            {
                noticeObj = noticeText.transform.parent.gameObject;
            }
            if (noticeObj != null)
            {
                _noticePanelRect = noticeObj.GetComponent<RectTransform>();
                if (_noticePanelRect != null)
                {
                    _desktopNoticeAnchoredPos = _noticePanelRect.anchoredPosition;
                }
            }
        }

        private void SyncOverlayWithConnectionState()
        {
            if (_bootstrap == null)
            {
                return;
            }

            ClientConnectionState connState = _bootstrap.ConnectionState;
            bool hasWelcome = _bootstrap.Session != null && _bootstrap.Session.HasWelcome;

            if (!_hasObservedState)
            {
                _hasObservedState = true;
                _lastObservedState = connState;

                if (connState == ClientConnectionState.Disconnected || connState == ClientConnectionState.Error)
                {
                    showConnectOverlay = true;
                }
                else if (connState == ClientConnectionState.Connected && hasWelcome)
                {
                    showConnectOverlay = false;
                    _autoCollapsedForCurrentConnection = true;
                }

                return;
            }

            if (connState == ClientConnectionState.Connected && hasWelcome)
            {
                if (!_autoCollapsedForCurrentConnection)
                {
                    showConnectOverlay = false;
                    _autoCollapsedForCurrentConnection = true;
                }
            }
            else if (connState == ClientConnectionState.Disconnected || connState == ClientConnectionState.Error)
            {
                if (_lastObservedState != connState)
                {
                    showConnectOverlay = true;
                }
                _autoCollapsedForCurrentConnection = false;
            }

            _lastObservedState = connState;
        }

        private void UpdateTmpHud()
        {
            if (_bootstrap == null || _bootstrap.Session == null)
            {
                return;
            }

            ClientEcsSession session = _bootstrap.Session;
            LocalPlayerVitalsDto v = session.LocalVitals;
            ClientConnectionState connState = _bootstrap.ConnectionState;
            bool isMobile = IsMobileMode;

            string zoneName = session.GetLocalZoneDisplayName();
            string chunkText = session.TryGetLocalPlayerChunk(out int cx, out int cy)
                ? "(" + cx + "," + cy + ")"
                : "(-,-)";
            string clockText = ClientAtmosphereController.FormatClockText(session.WorldTimeOfDay);

            if (goalText != null)
            {
                if (session.HasWelcome)
                {
                    goalText.text = isMobile
                        ? string.Format("<b>{0}</b> | Sup <color=#FFD966><b>{1}/{2}</b></color> | Kills <b>{3}</b>",
                            zoneName,
                            v.Resources,
                            Mathf.Max(1, v.TargetResources),
                            session.LocalKills)
                        : string.Format(
                            "<b>{0}</b>  |  Chunk {1}  |  Supplies: <color=#FFD966><b>{2}/{3}</b></color>  |  Kills: <color=#FF9977><b>{4}</b></color>",
                            zoneName,
                            chunkText,
                            v.Resources,
                            Mathf.Max(1, v.TargetResources),
                            session.LocalKills);
                }
                else
                {
                    goalText.text = "<b>DYING HORIZON</b> - " + connState;
                }
            }

            if (controlsText != null)
            {
                GameObject controlsRoot = controlsText.transform.parent != null &&
                    controlsText.transform.parent.name.IndexOf("Control", StringComparison.OrdinalIgnoreCase) >= 0
                        ? controlsText.transform.parent.gameObject
                        : controlsText.gameObject;

                if (isMobile)
                {
                    if (controlsRoot.activeSelf) controlsRoot.SetActive(false);
                    controlsText.enabled = false;
                }
                else
                {
                    if (!controlsRoot.activeSelf) controlsRoot.SetActive(true);
                    controlsText.enabled = true;
                    controlsText.text = "<color=#FFFFFF><b>[WASD]</b></color> Move  <color=#FFD966><b>[2x Dir]</b></color> Sprint  <color=#6BE3EC><b>[Shift]</b></color> Stealth  <color=#FFFFFF><b>[LMB]</b></color> Attack  <color=#FFFFFF><b>[Q/1-4]</b></color> Weapons  <color=#FFFFFF><b>[5-9/B]</b></color> Items  <color=#FFFFFF><b>[R]</b></color> Reload  <color=#FFFFFF><b>[M]</b></color> Map";
                }
            }

            if (networkInfoText != null)
            {
                string statusColor = connState == ClientConnectionState.Connected ? "#55FF88" :
                    (connState == ClientConnectionState.Connecting || connState == ClientConnectionState.Reconnecting ? "#FFDD55" : "#FF6666");

                networkInfoText.text = isMobile
                    ? string.Format(
                        "<color={0}>●</color> <b>{1}p</b> | <b>{2:0}ms</b> | <color=#FFE08A><b>{3}</b></color>",
                        statusColor,
                        session.OnlinePlayerCount,
                        session.RttMs,
                        clockText)
                    : string.Format(
                        "<color={0}>● <b>{1}</b></color> | Players: <b>{2}</b> | Ping: <b>{3:0}ms</b> | <color=#FFE08A><b>{4}</b></color>",
                        statusColor,
                        connState,
                        session.OnlinePlayerCount,
                        session.RttMs,
                        clockText);
            }

            // Hide legacy TMP vitals panel since vitals are rendered as IMGUI bars.
            if (healthText != null && healthText.transform.parent != null && healthText.transform.parent.name == "VitalsPanel")
            {
                healthText.transform.parent.gameObject.SetActive(false);
            }

            if (deathPanel != null)
            {
                bool isDead = session.HasWelcome && v.RunState == SurvivorRunState.Dead;
                if (deathPanel.activeSelf != isDead)
                {
                    deathPanel.SetActive(isDead);
                }
            }

            if (noticeText != null)
            {
                bool showNotice = !string.IsNullOrEmpty(session.LastServerNotice) &&
                                  (Time.unscaledTime - session.LastServerNoticeTime) < 6f;

                GameObject panelObj = noticePanel;
                if (panelObj == null && noticeText.transform.parent != null &&
                    string.Equals(noticeText.transform.parent.name, "NoticePanel", StringComparison.Ordinal))
                {
                    panelObj = noticeText.transform.parent.gameObject;
                }

                if (panelObj != null && panelObj.activeSelf != showNotice)
                {
                    panelObj.SetActive(showNotice);
                }

                noticeText.enabled = showNotice;
                if (showNotice)
                {
                    noticeText.text = session.LastServerNotice;
                }
            }
        }

        private void OnGUI()
        {
            if (_bootstrap == null)
            {
                return;
            }

            float uiScale = ComputeUiScale();
            EnsureStyles(uiScale);

            if (Event.current.type == EventType.Repaint)
            {
                _pointerOverHudThisRepaint = false;
            }

            DrawTopRightButtons(uiScale);

            if (showConnectOverlay)
            {
                DrawQuickConnectPanel(uiScale);
            }
            else if (_inputCollector != null)
            {
                _inputCollector.ExternalUiTextFocus = false;
            }

            if (_bootstrap.Session != null && _bootstrap.Session.HasWelcome)
            {
                DrawSurvivalVitalsBars(uiScale);
                DrawWeaponAndSurvivalBelt(uiScale);

                if (showMinimap && _minimapTex != null)
                {
                    DrawMinimap(uiScale);
                }
            }

            if (_inputCollector != null && Event.current.type == EventType.Repaint)
            {
                _inputCollector.ExternalPointerOverHud = _pointerOverHudThisRepaint;
            }
        }

        private void TrackHudHover(Rect rect)
        {
            if (Event.current.type == EventType.Repaint && rect.Contains(Event.current.mousePosition))
            {
                _pointerOverHudThisRepaint = true;
            }
        }

        private void DrawSurvivalVitalsBars(float scale)
        {
            LocalPlayerVitalsDto v = _bootstrap.Session.LocalVitals;
            bool isMobile = IsMobileMode;
            float margin = Mathf.Round(12f * scale);
            float topOffset = Mathf.Round((isMobile ? 48f : 56f) * scale);
            float width = Mathf.Round((isMobile ? 222f : 268f) * scale);
            bool isAlive = v.RunState == SurvivorRunState.Alive;
            bool isBleeding = isAlive && (v.StatusFlags & SurvivorStatusFlags.Bleeding) != 0;
            bool isIrradiated = isAlive && (v.StatusFlags & SurvivorStatusFlags.Irradiated) != 0;
            bool isStealth = isAlive && (v.StatusFlags & SurvivorStatusFlags.Stealth) != 0;
            bool isSprinting = isAlive && (v.StatusFlags & SurvivorStatusFlags.Sprinting) != 0;

            float headerH = Mathf.Round((isMobile ? 20f : 22f) * scale);
            float alertHeight = (isBleeding || isIrradiated) ? Mathf.Round(24f * scale) : 0f;
            float rowH = Mathf.Round((isMobile ? 16f : 18f) * scale);
            float rowGap = Mathf.Round(3f * scale);
            float pad = Mathf.Round(8f * scale);
            float height = headerH + (pad * 1.5f) + (rowH * 5f) + (rowGap * 4f) + Mathf.Round(6f * scale) + alertHeight;

            Rect panelRect = new Rect(margin, topOffset, width, height);
            TrackHudHover(panelRect);
            GUI.Box(panelRect, GUIContent.none, _boxStyle);

            // Top header strip with live stance badge
            Color prev = GUI.color;
            GUI.color = new Color(0.11f, 0.15f, 0.13f, 0.96f);
            GUI.DrawTexture(new Rect(panelRect.x + 2f, panelRect.y + 2f, panelRect.width - 4f, headerH), _whitePixelTex);
            GUI.color = new Color(0.32f, 0.42f, 0.36f, 0.70f);
            GUI.DrawTexture(new Rect(panelRect.x + 2f, panelRect.y + headerH + 1f, panelRect.width - 4f, 1f), _whitePixelTex);
            GUI.color = prev;

            GUI.Label(new Rect(panelRect.x + pad, panelRect.y + 2f, width * 0.55f, headerH), "VITALS", _headerStyle);

            string stanceText = !isAlive ? "DEAD" : (isStealth ? "STEALTH" : (isSprinting ? "SPRINT" : "WALK"));
            Color stanceBg = !isAlive
                ? new Color(0.55f, 0.14f, 0.14f, 0.95f)
                : (isStealth
                    ? new Color(0.14f, 0.48f, 0.54f, 0.96f)
                    : (isSprinting
                        ? new Color(0.76f, 0.46f, 0.12f, 0.96f)
                        : new Color(0.16f, 0.21f, 0.19f, 0.90f)));
            float badgeW = Mathf.Round(66f * scale);
            float badgeH = Mathf.Round(15f * scale);
            Rect badgeRect = new Rect(panelRect.xMax - badgeW - pad, panelRect.y + ((headerH - badgeH) * 0.5f) + 2f, badgeW, badgeH);
            GUI.color = stanceBg;
            GUI.DrawTexture(badgeRect, _whitePixelTex);
            GUI.color = prev;
            GUI.Label(badgeRect, stanceText, _microCenterStyle);

            float x = panelRect.x + pad;
            float y = panelRect.y + headerH + Mathf.Round(7f * scale);
            float innerW = panelRect.width - (pad * 2f);

            float maxHp = v.MaxHealth > 0f ? v.MaxHealth : 100f;
            Color hpColor = v.Health <= 30f
                ? new Color(0.92f, 0.22f, 0.20f)
                : (v.Health <= 60f ? new Color(0.86f, 0.64f, 0.20f) : new Color(0.28f, 0.78f, 0.38f));
            DrawStatBar(x, y, innerW, rowH, "HP", v.Health / maxHp, Mathf.CeilToInt(v.Health) + "/" + Mathf.CeilToInt(maxHp), hpColor, scale);
            y += rowH + rowGap;

            Color stmColor = isStealth
                ? new Color(0.32f, 0.78f, 0.84f)
                : (isSprinting
                    ? new Color(0.96f, 0.74f, 0.24f)
                    : (v.Stamina < 20f ? new Color(0.86f, 0.36f, 0.22f) : new Color(0.34f, 0.68f, 0.86f)));
            DrawStatBar(x, y, innerW, rowH, "STM", v.Stamina / 100f, Mathf.RoundToInt(v.Stamina) + "%", stmColor, scale);
            y += rowH + rowGap;

            DrawStatBar(x, y, innerW, rowH, "FOD", v.Hunger / 100f, Mathf.RoundToInt(v.Hunger) + "%",
                v.Hunger < 25f ? new Color(0.94f, 0.38f, 0.20f) : new Color(0.82f, 0.64f, 0.24f), scale);
            y += rowH + rowGap;

            DrawStatBar(x, y, innerW, rowH, "H2O", v.Thirst / 100f, Mathf.RoundToInt(v.Thirst) + "%",
                v.Thirst < 25f ? new Color(0.92f, 0.42f, 0.24f) : new Color(0.24f, 0.68f, 0.90f), scale);
            y += rowH + rowGap;

            DrawStatBar(x, y, innerW, rowH, "RAD", v.Radiation / 100f, Mathf.RoundToInt(v.Radiation) + "%",
                v.Radiation >= 50f ? new Color(0.94f, 0.28f, 0.18f) : new Color(0.50f, 0.86f, 0.26f), scale);
            y += rowH + Mathf.Round(5f * scale);

            if (isBleeding)
            {
                float pulse = 0.58f + (Mathf.Sin(Time.unscaledTime * 8f) * 0.42f);
                Rect bleedRect = new Rect(x, y, innerW, Mathf.Round(20f * scale));
                GUI.color = new Color(0.86f, 0.12f, 0.12f, pulse);
                GUI.DrawTexture(bleedRect, _whitePixelTex);
                GUI.color = prev;
                GUI.Label(bleedRect, isMobile ? "BLEEDING - TAP BND!" : "BLEEDING! PRESS [B] BANDAGE", _bleedStyle);
            }
            else if (isIrradiated)
            {
                Rect radRect = new Rect(x, y, innerW, Mathf.Round(20f * scale));
                GUI.color = new Color(0.28f, 0.58f, 0.14f, 0.88f);
                GUI.DrawTexture(radRect, _whitePixelTex);
                GUI.color = prev;
                GUI.Label(radRect, "IRRADIATED! PRESS [9] ANTIRAD", _bleedStyle);
            }
        }

        private void DrawStatBar(float x, float y, float w, float h, string tag, float pct, string valueText, Color fillColor, float scale)
        {
            float tagW = Mathf.Round(34f * scale);
            float barX = x + tagW;
            float barW = Mathf.Max(20f, w - tagW);
            float barH = Mathf.Max(9f, h - 2f);

            Color prev = GUI.color;
            GUI.color = new Color(0.76f, 0.82f, 0.78f, 1f);
            GUI.Label(new Rect(x, y - 1f, tagW, h), tag, _smallBoldStyle);

            // Recessed track + dark border
            Rect trackRect = new Rect(barX, y + 1f, barW, barH);
            GUI.color = new Color(0.18f, 0.24f, 0.21f, 0.95f);
            GUI.DrawTexture(trackRect, _whitePixelTex);
            GUI.color = new Color(0.03f, 0.04f, 0.05f, 0.96f);
            GUI.DrawTexture(new Rect(barX + 1f, y + 2f, barW - 2f, barH - 2f), _whitePixelTex);

            float clamped = Mathf.Clamp01(pct);
            float fillW = (barW - 2f) * clamped;
            if (fillW >= 1f)
            {
                GUI.color = fillColor;
                GUI.DrawTexture(new Rect(barX + 1f, y + 2f, fillW, barH - 2f), _whitePixelTex);
                GUI.color = new Color(1f, 1f, 1f, 0.22f);
                GUI.DrawTexture(new Rect(barX + 1f, y + 2f, fillW, Mathf.Max(1f, Mathf.Round(barH * 0.25f))), _whitePixelTex);
            }

            // 25% tactical notches
            GUI.color = new Color(0.03f, 0.04f, 0.05f, 0.42f);
            for (int t = 1; t <= 3; t++)
            {
                float tx = Mathf.Round(barX + ((barW * t) * 0.25f));
                GUI.DrawTexture(new Rect(tx, y + 2f, 1f, barH - 2f), _whitePixelTex);
            }

            GUI.color = prev;
            GUI.Label(new Rect(barX + 4f, y - 1f, barW - 8f, h), valueText, _smallRightStyle);
        }

        private void DrawWeaponAndSurvivalBelt(float scale)
        {
            LocalPlayerVitalsDto v = _bootstrap.Session.LocalVitals;
            EntityViewManager evm = _bootstrap.EntityViewManager;
            bool isMobile = IsMobileMode;
            float margin = Mathf.Round(12f * scale);

            if (isMobile)
            {
                if (showConnectOverlay)
                {
                    return;
                }

                // Compact top-right arsenal summary on mobile so bottom touch controls stay clear.
                float width = Mathf.Round(236f * scale);
                float height = Mathf.Round(60f * scale);
                float topY = Mathf.Round(48f * scale);
                Rect rect = new Rect(Screen.width - width - margin, topY, width, height);
                TrackHudHover(rect);
                GUI.Box(rect, GUIContent.none, _boxStyle);

                float pad = Mathf.Round(7f * scale);
                Sprite activeIcon = GetWeaponSlotSprite(evm, v.ActiveWeaponSlot);
                float iconSize = Mathf.Round(24f * scale);
                if (activeIcon != null)
                {
                    DrawPixelSprite(new Rect(rect.x + pad, rect.y + pad, iconSize, iconSize), activeIcon, Color.white);
                }

                float textX = rect.x + pad + (activeIcon != null ? iconSize + 6f : 0f);
                GUI.Label(new Rect(textX, rect.y + 4f, rect.xMax - textX - pad, Mathf.Round(20f * scale)), FormatWeaponInfo(in v), _headerStyle);
                GUI.Label(
                    new Rect(rect.x + pad, rect.y + Mathf.Round(32f * scale), rect.width - (pad * 2f), Mathf.Round(20f * scale)),
                    string.Format("BND:{0}  MED:{1}  FOD:{2}  H2O:{3}  RAD:{4}",
                        v.Bandages, v.Medkits, v.Rations, v.WaterBottles, v.AntiRads),
                    _smallBoldStyle);
                return;
            }

            // Desktop bottom-center tactical weapon hotbar + survival consumables belt
            float maxHotbarW = Screen.width - (Mathf.Round(186f * scale) * 2f);
            float fitScale = Mathf.Clamp(maxHotbarW / 636f, 0.72f, scale);

            float padX = Mathf.Round(10f * fitScale);
            float padY = Mathf.Round(7f * fitScale);
            float topBarH = Mathf.Round(22f * fitScale);
            float wpnSlotW = Mathf.Round(66f * fitScale);
            float itemSlotW = Mathf.Round(46f * fitScale);
            float slotH = Mathf.Round(58f * fitScale);
            float gap = Mathf.Round(5f * fitScale);
            float dividerGap = Mathf.Round(12f * fitScale);

            float weaponsRowW = (wpnSlotW * 5f) + (gap * 4f);
            float itemsRowW = (itemSlotW * 5f) + (gap * 4f);
            float totalW = (padX * 2f) + weaponsRowW + dividerGap + itemsRowW;
            float totalH = (padY * 2f) + topBarH + Mathf.Round(5f * fitScale) + slotH;

            Rect panelRect = new Rect(
                Mathf.Round((Screen.width - totalW) * 0.5f),
                Screen.height - totalH - margin,
                totalW,
                totalH);

            TrackHudHover(panelRect);
            GUI.Box(panelRect, GUIContent.none, _boxStyle);

            // Top weapon readout + ammo strip
            Color prev = GUI.color;
            GUI.color = new Color(0.10f, 0.14f, 0.12f, 0.95f);
            GUI.DrawTexture(new Rect(panelRect.x + 2f, panelRect.y + 2f, panelRect.width - 4f, topBarH + 2f), _whitePixelTex);
            GUI.color = new Color(0.32f, 0.42f, 0.36f, 0.65f);
            GUI.DrawTexture(new Rect(panelRect.x + 2f, panelRect.y + topBarH + 3f, panelRect.width - 4f, 1f), _whitePixelTex);
            GUI.color = prev;

            string activeName = GetWeaponDisplayName(v.ActiveWeaponSlot);
            string ammoReadout = FormatAmmoBadge(in v, out Color ammoColor);
            GUI.Label(new Rect(panelRect.x + padX, panelRect.y + 2f, totalW * 0.55f, topBarH), activeName, _headerStyle);

            GUI.color = ammoColor;
            GUI.Label(new Rect(panelRect.x + (totalW * 0.45f), panelRect.y + 2f, (totalW * 0.55f) - padX, topBarH), ammoReadout, _ammoStyle);
            GUI.color = prev;

            float slotsY = panelRect.y + topBarH + Mathf.Round(8f * fitScale);
            float curX = panelRect.x + padX;

            // 5 Weapon Slots: [Q] Hatchet, [1] M1911, [2] Shotgun, [3] AK-47, [4] Sniper
            for (int i = 0; i < 5; i++)
            {
                sbyte slotId = (sbyte)(i - 1);
                bool unlocked = slotId == PlayerInputState.WeaponSlotMelee ||
                                (slotId >= 0 && (v.UnlockedWeaponsMask & (1 << slotId)) != 0);
                bool active = v.ActiveWeaponSlot == slotId;

                Rect slotRect = new Rect(curX, slotsY, wpnSlotW, slotH);
                string keyTag = slotId == PlayerInputState.WeaponSlotMelee ? "Q" : (slotId + 1).ToString();
                string shortName = GetWeaponShortLabel(slotId);
                Sprite icon = GetWeaponSlotSprite(evm, slotId);

                if (DrawWeaponSlot(slotRect, keyTag, shortName, icon, unlocked, active, fitScale) && unlocked && _inputCollector != null)
                {
                    _inputCollector.RequestWeaponSlot(slotId);
                }

                curX += wpnSlotW + gap;
            }

            // Vertical separator between Weapons and Consumables
            float divX = curX - gap + Mathf.Round(dividerGap * 0.5f);
            GUI.color = new Color(0.28f, 0.38f, 0.33f, 0.80f);
            GUI.DrawTexture(new Rect(divX, slotsY + 4f, 1f, slotH - 8f), _whitePixelTex);
            GUI.color = prev;
            curX = curX - gap + dividerGap;

            bool isBleeding = v.RunState == SurvivorRunState.Alive && (v.StatusFlags & SurvivorStatusFlags.Bleeding) != 0;
            bool isIrradiated = v.RunState == SurvivorRunState.Alive && (v.StatusFlags & SurvivorStatusFlags.Irradiated) != 0;

            // 5 Survival Consumable Slots: [B] Bandage, [6] Medkit, [7] Ration, [8] Water, [9] AntiRad
            DrawConsumableSlot(new Rect(curX, slotsY, itemSlotW, slotH), "B", "BND", v.Bandages, evm != null ? evm.bandageSprite : null,
                isBleeding && v.Bandages > 0, new Color(0.95f, 0.22f, 0.22f), QuickUseSlot.Bandage, fitScale);
            curX += itemSlotW + gap;

            DrawConsumableSlot(new Rect(curX, slotsY, itemSlotW, slotH), "6", "MED", v.Medkits, evm != null ? evm.medkitSprite : null,
                v.Health <= 45f && v.Medkits > 0, new Color(0.32f, 0.88f, 0.48f), QuickUseSlot.Medkit, fitScale);
            curX += itemSlotW + gap;

            DrawConsumableSlot(new Rect(curX, slotsY, itemSlotW, slotH), "7", "FOD", v.Rations, evm != null ? evm.rationSprite : null,
                v.Hunger < 30f && v.Rations > 0, new Color(0.92f, 0.72f, 0.26f), QuickUseSlot.Ration, fitScale);
            curX += itemSlotW + gap;

            DrawConsumableSlot(new Rect(curX, slotsY, itemSlotW, slotH), "8", "H2O", v.WaterBottles, evm != null ? evm.waterBottleSprite : null,
                v.Thirst < 30f && v.WaterBottles > 0, new Color(0.28f, 0.76f, 0.96f), QuickUseSlot.Water, fitScale);
            curX += itemSlotW + gap;

            DrawConsumableSlot(new Rect(curX, slotsY, itemSlotW, slotH), "9", "RAD", v.AntiRads, evm != null ? evm.antiRadSprite : null,
                isIrradiated && v.AntiRads > 0, new Color(0.56f, 0.94f, 0.28f), QuickUseSlot.AntiRad, fitScale);
        }

        private bool DrawWeaponSlot(Rect rect, string keyTag, string shortName, Sprite icon, bool unlocked, bool active, float scale)
        {
            Texture2D bg = active ? _slotActiveBgTex : (unlocked ? _slotBgTex : _slotLockedBgTex);
            GUI.DrawTexture(rect, bg, ScaleMode.StretchToFill);

            Color prev = GUI.color;
            if (active)
            {
                GUI.color = new Color(0.96f, 0.74f, 0.26f, 1f);
                GUI.DrawTexture(new Rect(rect.x + 2f, rect.y + 2f, rect.width - 4f, 3f), _whitePixelTex);
            }

            // Key badge top-left
            float badgeSz = Mathf.Round(15f * scale);
            Rect keyRect = new Rect(rect.x + 3f, rect.y + (active ? 6f : 4f), badgeSz, badgeSz);
            GUI.color = active
                ? new Color(0.90f, 0.68f, 0.22f, 0.96f)
                : (unlocked ? new Color(0.16f, 0.22f, 0.20f, 0.92f) : new Color(0.10f, 0.12f, 0.12f, 0.75f));
            GUI.DrawTexture(keyRect, _whitePixelTex);
            GUI.color = active ? new Color(0.06f, 0.06f, 0.04f, 1f) : (unlocked ? new Color(0.88f, 0.94f, 0.90f) : new Color(0.42f, 0.46f, 0.45f));
            GUI.Label(keyRect, keyTag, _keyBadgeStyle);

            // Weapon icon
            if (icon != null)
            {
                float iconPad = Mathf.Round(6f * scale);
                Rect iconRect = new Rect(
                    rect.x + iconPad,
                    rect.y + Mathf.Round(12f * scale),
                    rect.width - (iconPad * 2f),
                    rect.height - Mathf.Round(26f * scale));
                Color tint = unlocked ? Color.white : new Color(0.35f, 0.40f, 0.38f, 0.30f);
                DrawPixelSprite(iconRect, icon, tint);
            }

            // Bottom label
            GUI.color = active
                ? new Color(1.0f, 0.92f, 0.62f, 1f)
                : (unlocked ? new Color(0.78f, 0.84f, 0.80f, 0.92f) : new Color(0.45f, 0.48f, 0.48f, 0.70f));
            GUI.Label(new Rect(rect.x + 2f, rect.yMax - Mathf.Round(15f * scale), rect.width - 4f, Mathf.Round(14f * scale)),
                unlocked ? shortName : "LOCKED", _microCenterStyle);
            GUI.color = prev;

            return Event.current.type == EventType.MouseDown && Event.current.button == 0 && rect.Contains(Event.current.mousePosition);
        }

        private void DrawConsumableSlot(Rect rect, string keyTag, string shortName, byte count, Sprite icon, bool urgentPulse, Color pulseColor, byte quickUseSlot, float scale)
        {
            bool hasItem = count > 0;
            GUI.DrawTexture(rect, hasItem ? _slotBgTex : _slotLockedBgTex, ScaleMode.StretchToFill);

            Color prev = GUI.color;
            if (urgentPulse)
            {
                float a = 0.45f + (Mathf.Sin(Time.unscaledTime * 8f) * 0.40f);
                GUI.color = new Color(pulseColor.r, pulseColor.g, pulseColor.b, a);
                GUI.DrawTexture(new Rect(rect.x + 1f, rect.y + 1f, rect.width - 2f, 2f), _whitePixelTex);
                GUI.DrawTexture(new Rect(rect.x + 1f, rect.yMax - 3f, rect.width - 2f, 2f), _whitePixelTex);
                GUI.DrawTexture(new Rect(rect.x + 1f, rect.y + 1f, 2f, rect.height - 2f), _whitePixelTex);
                GUI.DrawTexture(new Rect(rect.xMax - 3f, rect.y + 1f, 2f, rect.height - 2f), _whitePixelTex);
            }

            float badgeSz = Mathf.Round(14f * scale);
            Rect keyRect = new Rect(rect.x + 3f, rect.y + 3f, badgeSz, badgeSz);
            GUI.color = hasItem ? new Color(0.16f, 0.22f, 0.20f, 0.92f) : new Color(0.10f, 0.12f, 0.12f, 0.72f);
            GUI.DrawTexture(keyRect, _whitePixelTex);
            GUI.color = hasItem ? new Color(0.90f, 0.94f, 0.90f) : new Color(0.42f, 0.46f, 0.45f);
            GUI.Label(keyRect, keyTag, _keyBadgeStyle);

            if (icon != null)
            {
                float iconPad = Mathf.Round(8f * scale);
                Rect iconRect = new Rect(
                    rect.x + iconPad,
                    rect.y + Mathf.Round(14f * scale),
                    rect.width - (iconPad * 2f),
                    rect.height - Mathf.Round(28f * scale));
                DrawPixelSprite(iconRect, icon, hasItem ? Color.white : new Color(0.40f, 0.44f, 0.42f, 0.30f));
            }
            else
            {
                GUI.color = hasItem ? Color.white : new Color(0.45f, 0.48f, 0.48f, 0.65f);
                GUI.Label(new Rect(rect.x + 2f, rect.y + Mathf.Round(18f * scale), rect.width - 4f, Mathf.Round(16f * scale)), shortName, _microCenterStyle);
            }

            GUI.color = hasItem ? new Color(0.96f, 0.92f, 0.62f, 1f) : new Color(0.45f, 0.48f, 0.48f, 0.65f);
            GUI.Label(new Rect(rect.x + 2f, rect.yMax - Mathf.Round(15f * scale), rect.width - 4f, Mathf.Round(14f * scale)),
                "x" + count, _microCenterStyle);
            GUI.color = prev;

            if (hasItem && _inputCollector != null &&
                Event.current.type == EventType.MouseDown && Event.current.button == 0 &&
                rect.Contains(Event.current.mousePosition))
            {
                _inputCollector.RequestQuickUse(quickUseSlot);
            }
        }

        private static void DrawPixelSprite(Rect bounds, Sprite sprite, Color tint)
        {
            if (sprite == null || sprite.texture == null)
            {
                return;
            }

            Texture2D tex = sprite.texture;
            Rect tr = sprite.textureRect;
            if (tr.width <= 0f || tr.height <= 0f || tex.width <= 0 || tex.height <= 0)
            {
                return;
            }

            float aspect = tr.width / tr.height;
            float drawW = bounds.width;
            float drawH = drawW / aspect;
            if (drawH > bounds.height)
            {
                drawH = bounds.height;
                drawW = drawH * aspect;
            }

            Rect drawRect = new Rect(
                Mathf.Round(bounds.x + ((bounds.width - drawW) * 0.5f)),
                Mathf.Round(bounds.y + ((bounds.height - drawH) * 0.5f)),
                Mathf.Round(drawW),
                Mathf.Round(drawH));

            Rect uv = new Rect(
                tr.x / tex.width,
                tr.y / tex.height,
                tr.width / tex.width,
                tr.height / tex.height);

            Color prev = GUI.color;
            GUI.color = tint;
            GUI.DrawTextureWithTexCoords(drawRect, tex, uv, true);
            GUI.color = prev;
        }

        private static Sprite GetWeaponSlotSprite(EntityViewManager evm, sbyte slot)
        {
            if (evm == null)
            {
                return null;
            }

            switch ((int)slot)
            {
                case PlayerInputState.WeaponSlotMelee: return evm.hatchetSprite;
                case WeaponCatalog.SlotPistol: return evm.pistolSprite;
                case WeaponCatalog.SlotShotgun: return evm.shotgunSprite;
                case WeaponCatalog.SlotRifle: return evm.rifleSprite;
                case WeaponCatalog.SlotHuntingRifle: return evm.sniperRifleSprite;
                default: return evm.hatchetSprite;
            }
        }

        private static string GetWeaponDisplayName(sbyte slot)
        {
            if (slot == PlayerInputState.WeaponSlotMelee)
            {
                return "SURVIVAL HATCHET  [SILENT]";
            }

            if (slot >= 0 && WeaponCatalog.TryGet(slot, out WeaponDef def))
            {
                return def.Name.ToUpperInvariant() + (def.Automatic ? "  [AUTO]" : "  [SEMI]");
            }

            return "SURVIVAL HATCHET";
        }

        private static string GetWeaponShortLabel(sbyte slot)
        {
            switch ((int)slot)
            {
                case PlayerInputState.WeaponSlotMelee: return "HATCHET";
                case WeaponCatalog.SlotPistol: return "M1911";
                case WeaponCatalog.SlotShotgun: return "SHOTGUN";
                case WeaponCatalog.SlotRifle: return "AK-47";
                case WeaponCatalog.SlotHuntingRifle: return "SNIPER";
                default: return "WEAPON";
            }
        }

        private static string FormatAmmoBadge(in LocalPlayerVitalsDto v, out Color color)
        {
            if (v.ActiveWeaponSlot == PlayerInputState.WeaponSlotMelee)
            {
                color = new Color(0.60f, 0.88f, 0.72f);
                return "MELEE";
            }

            if (v.CurrentAmmo == 0)
            {
                color = new Color(1.0f, 0.34f, 0.30f);
                return v.ReserveAmmo > 0 ? "[R] RELOAD  (0 / " + v.ReserveAmmo + ")" : "EMPTY  (0 / 0)";
            }

            color = v.CurrentAmmo <= 2 ? new Color(1.0f, 0.66f, 0.24f) : new Color(0.96f, 0.94f, 0.78f);
            return "AMMO  " + v.CurrentAmmo + " / " + v.ReserveAmmo;
        }

        private void DrawMinimap(float scale)
        {
            ClientEcsSession session = _bootstrap.Session;
            if (session == null || !session.HasWelcome || _minimapTex == null)
            {
                return;
            }

            bool isMobile = IsMobileMode;
            if (isMobile && showConnectOverlay)
            {
                return;
            }

            float margin = Mathf.Round(12f * scale);
            float mapSize = Mathf.Round((isMobile ? 96f : 156f) * scale);
            float headerH = Mathf.Round(18f * scale);
            float pad = Mathf.Round(5f * scale);
            float boxW = mapSize + (pad * 2f);
            float boxH = mapSize + headerH + (pad * 2f);

            Rect boxRect = isMobile
                ? new Rect(Screen.width - boxW - margin, Mathf.Round(114f * scale), boxW, boxH)
                : new Rect(Screen.width - boxW - margin, Screen.height - boxH - margin, boxW, boxH);

            TrackHudHover(boxRect);
            GUI.Box(boxRect, GUIContent.none, _boxStyle);
            GUI.Label(new Rect(boxRect.x + pad, boxRect.y + 2f, mapSize, headerH), isMobile ? "MAP" : "RADAR MAP [M]", _smallBoldStyle);

            Rect mapRect = new Rect(boxRect.x + pad, boxRect.y + headerH + pad - 2f, mapSize, mapSize);
            GUI.DrawTexture(mapRect, _minimapTex, ScaleMode.StretchToFill);

            // Compass ticks on minimap frame
            Color prevCompass = GUI.color;
            GUI.color = new Color(0.95f, 0.88f, 0.56f, 0.85f);
            float compassSz = Mathf.Round(12f * scale);
            GUI.Label(new Rect(mapRect.x + (mapRect.width * 0.5f) - (compassSz * 0.5f), mapRect.y + 1f, compassSz, compassSz), "N", _microCenterStyle);
            GUI.color = new Color(0.75f, 0.82f, 0.78f, 0.65f);
            GUI.Label(new Rect(mapRect.x + (mapRect.width * 0.5f) - (compassSz * 0.5f), mapRect.yMax - compassSz - 1f, compassSz, compassSz), "S", _microCenterStyle);
            GUI.Label(new Rect(mapRect.x + 2f, mapRect.y + (mapRect.height * 0.5f) - (compassSz * 0.5f), compassSz, compassSz), "W", _microCenterStyle);
            GUI.Label(new Rect(mapRect.xMax - compassSz - 2f, mapRect.y + (mapRect.height * 0.5f) - (compassSz * 0.5f), compassSz, compassSz), "E", _microCenterStyle);
            GUI.color = prevCompass;

            WorldConfig cfg = session.WorldConfig;
            float worldW = Mathf.Max(1f, cfg.WidthTiles);
            float worldH = Mathf.Max(1f, cfg.HeightTiles);

            // Remote survivor blips (sky blue)
            session.CopyRemotePlayerPositions(_remotePlayerPositionsScratch);
            Color prev = GUI.color;
            GUI.color = new Color(0.45f, 0.85f, 1.0f, 0.95f);
            float remoteDot = Mathf.Max(4f, Mathf.Round(4f * scale));
            for (int i = 0; i < _remotePlayerPositionsScratch.Count; i++)
            {
                Vec2 rp = _remotePlayerPositionsScratch[i];
                float rx = Mathf.Clamp01((rp.X - cfg.MinTileX) / worldW);
                float ry = Mathf.Clamp01((rp.Y - cfg.MinTileY) / worldH);
                float px = mapRect.x + (rx * mapRect.width);
                float py = mapRect.y + ((1f - ry) * mapRect.height);
                GUI.DrawTexture(new Rect(px - (remoteDot * 0.5f), py - (remoteDot * 0.5f), remoteDot, remoteDot), _whitePixelTex);
            }

            // Local player blip (bright pulsing green + white core)
            if (session.TryGetLocalPlayerWorldPosition(out Vec2 lp))
            {
                float lx = Mathf.Clamp01((lp.X - cfg.MinTileX) / worldW);
                float ly = Mathf.Clamp01((lp.Y - cfg.MinTileY) / worldH);
                float px = mapRect.x + (lx * mapRect.width);
                float py = mapRect.y + ((1f - ly) * mapRect.height);
                float pulse = 5.5f + (Mathf.Sin(Time.unscaledTime * 6f) * 1.2f);
                float dot = Mathf.Round(pulse * scale);

                GUI.color = new Color(0.25f, 1.0f, 0.45f, 1.0f);
                GUI.DrawTexture(new Rect(px - (dot * 0.5f), py - (dot * 0.5f), dot, dot), _whitePixelTex);
                GUI.color = Color.white;
                GUI.DrawTexture(new Rect(px - 1.5f, py - 1.5f, 3f, 3f), _whitePixelTex);
            }

            GUI.color = prev;
        }

        private void StepMinimapGeneration()
        {
            if (_bootstrap == null || _bootstrap.Session == null || !_bootstrap.Session.HasWelcome)
            {
                return;
            }

            WorldGenerator gen = _bootstrap.Session.WorldGenerator;
            if (gen == null)
            {
                return;
            }

            WorldConfig cfg = gen.Config;
            if (_minimapTex == null ||
                _minimapWorldSeed != cfg.Seed ||
                _minimapChunksX != cfg.ChunksX ||
                _minimapChunksY != cfg.ChunksY)
            {
                if (_minimapTex == null)
                {
                    _minimapTex = new Texture2D(MinimapResolution, MinimapResolution, TextureFormat.RGBA32, false)
                    {
                        filterMode = FilterMode.Point,
                        wrapMode = TextureWrapMode.Clamp
                    };
                    _minimapPixels = new Color32[MinimapResolution * MinimapResolution];
                }

                _minimapWorldSeed = cfg.Seed;
                _minimapChunksX = cfg.ChunksX;
                _minimapChunksY = cfg.ChunksY;
                _minimapNextRow = 0;
                _minimapDirty = true;
            }

            if (!_minimapDirty)
            {
                return;
            }

            const int rowsPerFrame = 8;
            int endRow = Mathf.Min(MinimapResolution, _minimapNextRow + rowsPerFrame);
            for (int y = _minimapNextRow; y < endRow; y++)
            {
                int ty = cfg.MinTileY + Mathf.Clamp(Mathf.FloorToInt(((y + 0.5f) / MinimapResolution) * cfg.HeightTiles), 0, cfg.HeightTiles - 1);
                int rowBase = y * MinimapResolution;
                for (int x = 0; x < MinimapResolution; x++)
                {
                    int tx = cfg.MinTileX + Mathf.Clamp(Mathf.FloorToInt(((x + 0.5f) / MinimapResolution) * cfg.WidthTiles), 0, cfg.WidthTiles - 1);
                    DyingHorizon.Shared.World.TileData td = gen.SampleTile(tx, ty);
                    _minimapPixels[rowBase + x] = SampleMinimapColor(td.Tile, td.Biome);
                }
            }

            _minimapNextRow = endRow;
            if (_minimapNextRow >= MinimapResolution)
            {
                _minimapTex.SetPixels32(_minimapPixels);
                _minimapTex.Apply(false, false);
                _minimapDirty = false;
            }
        }

        private static Color32 SampleMinimapColor(TileType tile, BiomeType biome)
        {
            switch (tile)
            {
                case TileType.Ocean: return new Color32(18, 42, 64, 255);
                case TileType.ShallowWater: return new Color32(31, 79, 107, 255);
                case TileType.Sand: return new Color32(184, 164, 120, 255);
                case TileType.CoastalGrass: return new Color32(68, 94, 54, 255);
                case TileType.DirtRoad: return new Color32(118, 94, 66, 255);
                case TileType.AsphaltRoad: return new Color32(44, 47, 51, 255);
                case TileType.RuinsFloor: return new Color32(112, 116, 120, 255);
                case TileType.IndustrialFloor: return new Color32(94, 82, 74, 255);
                case TileType.RadiationGround: return new Color32(78, 146, 48, 255);
                default:
                    return biome == BiomeType.DeepOcean
                        ? new Color32(18, 42, 64, 255)
                        : new Color32(68, 94, 54, 255);
            }
        }

        private float ComputeUiScale()
        {
            float minDim = Mathf.Min(Screen.width, Screen.height);
            if (IsMobileMode)
            {
                return Mathf.Clamp(minDim / 420f, 0.9f, 1.30f);
            }

            return Mathf.Clamp(minDim / 720f, 0.9f, 1.25f);
        }

        private void DrawTopRightButtons(float scale)
        {
            bool isMobile = IsMobileMode;
            float margin = Mathf.Round(12f * scale);
            float btnWidth = Mathf.Round((isMobile ? 74f : 148f) * scale);
            float mapBtnWidth = Mathf.Round((isMobile ? 54f : 68f) * scale);
            float btnHeight = Mathf.Round((isMobile ? 32f : 28f) * scale);
            float gap = Mathf.Round(6f * scale);

            Rect netRect = new Rect(Screen.width - btnWidth - margin, margin, btnWidth, btnHeight);
            TrackHudHover(netRect);
            string netLabel = isMobile
                ? (showConnectOverlay ? "Close" : "Net")
                : (showConnectOverlay ? "[F1] Hide" : "[F1] Network");

            if (GUI.Button(netRect, netLabel, _toggleButtonStyle))
            {
                showConnectOverlay = !showConnectOverlay;
            }

            Rect mapRect = new Rect(netRect.x - mapBtnWidth - gap, margin, mapBtnWidth, btnHeight);
            TrackHudHover(mapRect);
            if (GUI.Button(mapRect, showMinimap ? "[M] On" : "[M] Map", _toggleButtonStyle))
            {
                showMinimap = !showMinimap;
            }
        }

        private void DrawQuickConnectPanel(float scale)
        {
            ClientEcsSession session = _bootstrap.Session;
            ClientConnectionState state = _bootstrap.ConnectionState;
            bool isMobile = IsMobileMode;

            float margin = Mathf.Round(12f * scale);
            float desiredWidth = Mathf.Round(340f * scale);
            float width = Mathf.Min(desiredWidth, Screen.width - (margin * 2f));
            float height = Mathf.Round((isMobile ? 228f : 204f) * scale);
            float topOffset = Mathf.Round((isMobile ? 52f : 52f) * scale);
            Rect panelRect = new Rect(Screen.width - width - margin, topOffset, width, height);
            TrackHudHover(panelRect);

            GUI.Box(panelRect, GUIContent.none, _boxStyle);
            float pad = Mathf.Round(10f * scale);
            GUILayout.BeginArea(new Rect(panelRect.x + pad, panelRect.y + (pad * 0.8f), panelRect.width - (pad * 2f), panelRect.height - (pad * 1.6f)));

            GUILayout.Label(isMobile ? "DYING HORIZON - NETWORK" : "DYING HORIZON - MULTIPLAYER [F1]", _headerStyle);

            string zone = session != null && session.HasWelcome ? session.GetLocalZoneDisplayName() : "-";
            string chunk = (session != null && session.TryGetLocalPlayerChunk(out int cx, out int cy))
                ? "(" + cx + "," + cy + ")"
                : "(-,-)";
            int online = session != null ? session.OnlinePlayerCount : 0;
            float rtt = session != null ? session.RttMs : 0f;

            GUILayout.Label("Status: " + state + " | Ping: " + Mathf.RoundToInt(rtt) + "ms | Online: " + online, _labelStyle);
            GUILayout.Label("Zone: " + zone + " | Chunk: " + chunk, _labelStyle);

            GUILayout.Space(4f * scale);
            float labelWidth = Mathf.Round(46f * scale);
            GUILayout.BeginHorizontal();
            GUILayout.Label("URL:", _labelStyle, GUILayout.Width(labelWidth));
            GUI.SetNextControlName(ServerUrlControlName);
            _urlInput = GUILayout.TextField(_urlInput ?? string.Empty, 128, _textFieldStyle);
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            GUILayout.Label("Name:", _labelStyle, GUILayout.Width(labelWidth));
            GUI.SetNextControlName(PlayerNameControlName);
            _nameInput = GUILayout.TextField(_nameInput ?? string.Empty, 24, _textFieldStyle);
            GUILayout.EndHorizontal();

            GUILayout.Space(4f * scale);
            float btnHeight = Mathf.Round((isMobile ? 32f : 24f) * scale);
            GUILayout.BeginHorizontal();
            if (state == ClientConnectionState.Connected || state == ClientConnectionState.Connecting)
            {
                if (GUILayout.Button("Disconnect", _buttonStyle, GUILayout.Height(btnHeight)))
                {
                    _bootstrap.Disconnect();
                }
            }
            else
            {
                if (GUILayout.Button("Connect", _buttonStyle, GUILayout.Height(btnHeight)))
                {
                    _bootstrap.Connect(_urlInput, _nameInput);
                }
            }

            if (GUILayout.Button("Auto", _buttonStyle, GUILayout.Width(Mathf.Round(72f * scale)), GUILayout.Height(btnHeight)))
            {
                string autoUrl = WebGlPwaBridge.GetAutoServerUrl();
                _urlInput = !string.IsNullOrWhiteSpace(autoUrl) ? autoUrl : ClientConfig.DefaultServerUrl;
            }
            GUILayout.EndHorizontal();

            if (!string.IsNullOrEmpty(_bootstrap.LastTransportError))
            {
                Color prev = GUI.color;
                GUI.color = new Color(1f, 0.45f, 0.45f);
                GUILayout.Label(_bootstrap.LastTransportError, _labelStyle);
                GUI.color = prev;
            }

            GUILayout.EndArea();

            if (_inputCollector != null)
            {
                string focused = GUI.GetNameOfFocusedControl();
                _inputCollector.ExternalUiTextFocus =
                    string.Equals(focused, ServerUrlControlName, StringComparison.Ordinal) ||
                    string.Equals(focused, PlayerNameControlName, StringComparison.Ordinal);
            }
        }

        private void EnsureStyles(float scale)
        {
            int fontBucket = Mathf.RoundToInt(scale * 10f);
            if (_boxStyle != null && _lastScaledFontBucket == fontBucket)
            {
                return;
            }

            _lastScaledFontBucket = fontBucket;

            if (_panelBgTex == null)
            {
                _panelBgTex = CreateFramedPixelTexture(
                    new Color(0.055f, 0.072f, 0.068f, 0.92f),
                    new Color(0.28f, 0.38f, 0.33f, 0.98f));
                _slotBgTex = CreateFramedPixelTexture(
                    new Color(0.08f, 0.105f, 0.10f, 0.94f),
                    new Color(0.24f, 0.33f, 0.29f, 0.96f));
                _slotActiveBgTex = CreateFramedPixelTexture(
                    new Color(0.16f, 0.15f, 0.09f, 0.96f),
                    new Color(0.92f, 0.72f, 0.28f, 1.0f));
                _slotLockedBgTex = CreateFramedPixelTexture(
                    new Color(0.04f, 0.05f, 0.05f, 0.80f),
                    new Color(0.15f, 0.19f, 0.18f, 0.76f));
                _buttonBgTex = CreateFramedPixelTexture(
                    new Color(0.10f, 0.14f, 0.13f, 0.94f),
                    new Color(0.32f, 0.44f, 0.38f, 0.98f));
                _buttonHoverTex = CreateFramedPixelTexture(
                    new Color(0.16f, 0.22f, 0.19f, 0.98f),
                    new Color(0.86f, 0.68f, 0.28f, 1.0f));
                _fieldBgTex = CreateFramedPixelTexture(
                    new Color(0.03f, 0.05f, 0.05f, 0.96f),
                    new Color(0.24f, 0.33f, 0.30f, 0.95f));
                _whitePixelTex = new Texture2D(1, 1, TextureFormat.RGBA32, false);
                _whitePixelTex.SetPixel(0, 0, Color.white);
                _whitePixelTex.Apply(false, false);
            }

            int headerFont = Mathf.Clamp(Mathf.RoundToInt(12f * scale), 11, 18);
            int bodyFont = Mathf.Clamp(Mathf.RoundToInt(11f * scale), 10, 16);
            int smallFont = Mathf.Clamp(Mathf.RoundToInt(10f * scale), 9, 14);
            int microFont = Mathf.Clamp(Mathf.RoundToInt(9f * scale), 8, 12);

            _boxStyle = new GUIStyle(GUI.skin.box)
            {
                border = new RectOffset(2, 2, 2, 2)
            };
            _boxStyle.normal.background = _panelBgTex;

            _headerStyle = new GUIStyle(GUI.skin.label)
            {
                fontStyle = FontStyle.Bold,
                fontSize = headerFont,
                alignment = TextAnchor.MiddleLeft
            };
            _headerStyle.normal.textColor = new Color(0.95f, 0.86f, 0.56f);

            _ammoStyle = new GUIStyle(GUI.skin.label)
            {
                fontStyle = FontStyle.Bold,
                fontSize = headerFont,
                alignment = TextAnchor.MiddleRight
            };
            _ammoStyle.normal.textColor = Color.white;

            _labelStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = bodyFont,
                wordWrap = true
            };
            _labelStyle.normal.textColor = new Color(0.90f, 0.94f, 0.92f);

            _smallBoldStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = smallFont,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleLeft
            };
            _smallBoldStyle.normal.textColor = Color.white;

            _smallRightStyle = new GUIStyle(_smallBoldStyle)
            {
                alignment = TextAnchor.MiddleRight
            };

            _microCenterStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = microFont,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleCenter
            };
            _microCenterStyle.normal.textColor = Color.white;

            _keyBadgeStyle = new GUIStyle(_microCenterStyle)
            {
                padding = new RectOffset(0, 0, 0, 0),
                margin = new RectOffset(0, 0, 0, 0)
            };

            _bleedStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = smallFont,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleCenter
            };
            _bleedStyle.normal.textColor = Color.white;

            _textFieldStyle = new GUIStyle(GUI.skin.textField)
            {
                fontSize = bodyFont,
                border = new RectOffset(2, 2, 2, 2),
                padding = new RectOffset(6, 6, 3, 3)
            };
            _textFieldStyle.normal.background = _fieldBgTex;
            _textFieldStyle.focused.background = _fieldBgTex;
            _textFieldStyle.normal.textColor = new Color(0.95f, 0.97f, 0.96f);
            _textFieldStyle.focused.textColor = Color.white;

            _buttonStyle = new GUIStyle(GUI.skin.button)
            {
                fontSize = bodyFont,
                fontStyle = FontStyle.Bold,
                border = new RectOffset(2, 2, 2, 2)
            };
            _buttonStyle.normal.background = _buttonBgTex;
            _buttonStyle.hover.background = _buttonHoverTex;
            _buttonStyle.active.background = _buttonHoverTex;
            _buttonStyle.normal.textColor = new Color(0.94f, 0.97f, 0.94f);
            _buttonStyle.hover.textColor = Color.white;
            _buttonStyle.active.textColor = Color.white;

            _toggleButtonStyle = new GUIStyle(_buttonStyle)
            {
                alignment = TextAnchor.MiddleCenter,
                fontSize = smallFont
            };
        }

        private static Texture2D CreateFramedPixelTexture(Color fill, Color border)
        {
            const int size = 8;
            Texture2D tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp
            };

            Color[] pixels = new Color[size * size];
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    bool isBorder = x == 0 || y == 0 || x == size - 1 || y == size - 1;
                    pixels[(y * size) + x] = isBorder ? border : fill;
                }
            }

            tex.SetPixels(pixels);
            tex.Apply(false, false);
            return tex;
        }

        private static void DestroyOwnedTexture(ref Texture2D tex)
        {
            if (tex != null)
            {
                Destroy(tex);
                tex = null;
            }
        }

        private static string FormatWeaponInfo(in LocalPlayerVitalsDto v)
        {
            if (v.ActiveWeaponSlot == PlayerInputState.WeaponSlotMelee)
            {
                return "Survival Hatchet [MELEE - SILENT]";
            }

            if (v.ActiveWeaponSlot >= 0 && WeaponCatalog.TryGet(v.ActiveWeaponSlot, out WeaponDef def))
            {
                return def.Name + "  [" + v.CurrentAmmo + " / " + v.ReserveAmmo + "]";
            }

            return "Survival Hatchet [MELEE]";
        }
    }
}
