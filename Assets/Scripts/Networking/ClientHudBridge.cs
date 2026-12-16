using System;
using System.Collections.Generic;
using DyingHorizon.Shared.Components;
using DyingHorizon.Shared.Math;
using DyingHorizon.Shared.Protocol;
using DyingHorizon.Shared.World;
using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace DyingHorizon.Client
{
    public sealed class ClientHudBridge : MonoBehaviour
    {
        private const string ServerUrlControlName = "DH_ServerUrlInput";
        private const string PlayerNameControlName = "DH_PlayerNameInput";
        private const int MinimapResolution = 128;
        private const int MaxRemoteMapBlips = 32;

        [Header("HUD Text & Panels")]
        public TextMeshProUGUI goalText;
        public TextMeshProUGUI healthText;
        public TextMeshProUGUI statusText;
        public TextMeshProUGUI controlsText;
        public TextMeshProUGUI networkInfoText;
        public GameObject deathPanel;
        public GameObject noticePanel;
        public TextMeshProUGUI noticeText;

        [Header("UI Sprites")]
        public Sprite uiPanelFrameSprite;
        public Sprite uiSlotFrameSprite;
        public Sprite uiSlotActiveFrameSprite;
        public Sprite uiHpIcon;
        public Sprite uiStaminaIcon;
        public Sprite uiFoodIcon;
        public Sprite uiWaterIcon;
        public Sprite uiRadiationIcon;
        public Sprite uiStealthIcon;
        public Sprite uiSprintIcon;
        public Sprite uiBleedIcon;

        [Header("Overlays & Minimap")]
        public bool showConnectOverlay = false;
        public bool showMinimap = true;
        public bool showFallbackVitalsIfNoTmp = true;

        private sealed class VitalBarUi
        {
            public Image IconImage;
            public RectTransform IconRect;
            public Image FillImage;
            public TextMeshProUGUI ValueText;
        }

        private sealed class WeaponSlotUi
        {
            public sbyte SlotId;
            public Image FrameImage;
            public Image ActiveTopBar;
            public Image KeyBgImage;
            public TextMeshProUGUI KeyText;
            public Image IconImage;
            public TextMeshProUGUI LabelText;
        }

        private sealed class ItemSlotUi
        {
            public byte QuickUseId;
            public Image FrameImage;
            public Image PulseOutline;
            public Image KeyBgImage;
            public TextMeshProUGUI KeyText;
            public Image IconImage;
            public TextMeshProUGUI CountText;
        }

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
        private readonly List<Vec2> _remotePlayerPositionsScratch = new List<Vec2>(MaxRemoteMapBlips);

        private RectTransform _headerPanelRect;
        private Vector2 _desktopHeaderSizeDelta;
        private RectTransform _networkPanelRect;
        private Vector2 _desktopNetworkSizeDelta;
        private RectTransform _noticePanelRect;
        private Vector2 _desktopNoticeAnchoredPos;

        // Thematic uGUI HUD hierarchy
        private bool _hudBuilt;
        private GameObject _hudRoot;
        private GameObject _vitalsPanelObj;
        private RectTransform _vitalsPanelRect;
        private Image _stanceBgImage;
        private Image _stanceIconImage;
        private TextMeshProUGUI _stanceText;
        private VitalBarUi _hpBar;
        private VitalBarUi _stmBar;
        private VitalBarUi _fodBar;
        private VitalBarUi _h2oBar;
        private VitalBarUi _radBar;
        private GameObject _alertBarObj;
        private Image _alertBgImage;
        private Image _alertIconImage;
        private TextMeshProUGUI _alertText;

        private GameObject _hotbarPanelObj;
        private TextMeshProUGUI _activeWeaponNameText;
        private TextMeshProUGUI _activeAmmoText;
        private readonly WeaponSlotUi[] _weaponSlots = new WeaponSlotUi[5];
        private readonly ItemSlotUi[] _itemSlots = new ItemSlotUi[5];

        private GameObject _mobileWeaponPanelObj;
        private Image _mobileWeaponIcon;
        private TextMeshProUGUI _mobileWeaponText;
        private TextMeshProUGUI _mobileItemsText;

        private GameObject _minimapPanelObj;
        private RectTransform _minimapPanelRect;
        private RawImage _minimapRawImage;
        private RectTransform _minimapMapRect;
        private RectTransform _localBlipRect;
        private readonly RectTransform[] _remoteBlipRects = new RectTransform[MaxRemoteMapBlips];
        private TextMeshProUGUI _mapToggleText;
        private TextMeshProUGUI _netToggleText;

        // Owned runtime helper sprites (bar segment mask + solid fill)
        private readonly List<Sprite> _ownedSprites = new List<Sprite>(4);
        private Sprite _barOverlaySprite;
        private TMP_FontAsset _hudFont;

        // IMGUI styles used only when [F1] Quick-Connect overlay is opened
        private GUIStyle _boxStyle;
        private GUIStyle _labelStyle;
        private GUIStyle _headerStyle;
        private GUIStyle _textFieldStyle;
        private GUIStyle _buttonStyle;
        private Texture2D _panelBgTex;
        private Texture2D _buttonBgTex;
        private Texture2D _buttonHoverTex;
        private Texture2D _fieldBgTex;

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

            EnsureThematicHudBuilt();
            SyncOverlayWithConnectionState();
            ApplyResponsiveCanvasLayout(IsMobileMode);
            UpdateTmpHud();
            StepMinimapGeneration();
            UpdateThematicHud();
            PushWebGlHudContext();
        }

        private void OnDestroy()
        {
            for (int i = 0; i < _ownedSprites.Count; i++)
            {
                Sprite s = _ownedSprites[i];
                if (s != null)
                {
                    Texture2D tex = s.texture;
                    Destroy(s);
                    if (tex != null)
                    {
                        Destroy(tex);
                    }
                }
            }
            _ownedSprites.Clear();

            DestroyOwnedTexture(ref _panelBgTex);
            DestroyOwnedTexture(ref _buttonBgTex);
            DestroyOwnedTexture(ref _buttonHoverTex);
            DestroyOwnedTexture(ref _fieldBgTex);
            DestroyOwnedTexture(ref _minimapTex);
        }

        private void EnsureThematicHudBuilt()
        {
            if (_hudBuilt)
            {
                return;
            }

            Canvas canvas = ResolveHudCanvas();
            if (canvas == null)
            {
                return;
            }

            _hudBuilt = true;
            _hudFont = ResolveHudFont();
            CreateProceduralHudSprites();

            _hudRoot = new GameObject("SurvivalHudRoot", typeof(RectTransform));
            _hudRoot.transform.SetParent(canvas.transform, false);
            RectTransform rootRt = _hudRoot.GetComponent<RectTransform>();
            rootRt.anchorMin = Vector2.zero;
            rootRt.anchorMax = Vector2.one;
            rootRt.offsetMin = Vector2.zero;
            rootRt.offsetMax = Vector2.zero;

            // Keep DeathPanel and NoticePanel rendering on top of HUD elements
            if (noticePanel != null && noticePanel.transform.parent == canvas.transform)
            {
                _hudRoot.transform.SetSiblingIndex(noticePanel.transform.GetSiblingIndex());
            }

            BuildTopRightToggleButtons(rootRt);
            BuildVitalsPanel(rootRt);
            BuildDesktopWeaponHotbar(rootRt);
            BuildMobileWeaponPanel(rootRt);
            BuildMinimapPanel(rootRt);
        }

        private Canvas ResolveHudCanvas()
        {
            if (goalText != null && goalText.canvas != null) return goalText.canvas;
            if (networkInfoText != null && networkInfoText.canvas != null) return networkInfoText.canvas;
            return FindAnyObjectByType<Canvas>();
        }

        private TMP_FontAsset ResolveHudFont()
        {
            if (goalText != null && goalText.font != null) return goalText.font;
            if (networkInfoText != null && networkInfoText.font != null) return networkInfoText.font;
            return TMP_Settings.defaultFontAsset;
        }

        private Sprite RegisterOwned(Sprite sprite)
        {
            if (sprite != null)
            {
                _ownedSprites.Add(sprite);
            }
            return sprite;
        }

        private void CreateProceduralHudSprites()
        {
            _barOverlaySprite = RegisterOwned(CreateSegmentedBarOverlaySprite(10));
        }

        private static Sprite CreateSegmentedBarOverlaySprite(int segments)
        {
            const int w = 100;
            const int h = 12;
            Texture2D tex = new Texture2D(w, h, TextureFormat.RGBA32, false)
            {
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp
            };
            Color[] px = new Color[w * h];
            Color clear = new Color(0f, 0f, 0f, 0f);
            Color notch = new Color(0.03f, 0.04f, 0.04f, 0.55f);
            Color gloss = new Color(1f, 1f, 1f, 0.22f);
            Color bottomShade = new Color(0f, 0f, 0f, 0.28f);

            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    px[(y * w) + x] = y >= h - 2 ? gloss : (y <= 1 ? bottomShade : clear);
                }
            }

            int step = Mathf.Max(2, w / Mathf.Max(2, segments));
            for (int x = step; x < w; x += step)
            {
                for (int y = 0; y < h; y++)
                {
                    px[(y * w) + x] = notch;
                }
            }

            tex.SetPixels(px);
            tex.Apply(false, false);
            return Sprite.Create(tex, new Rect(0, 0, w, h), new Vector2(0.5f, 0.5f), 16f);
        }

        private void BuildTopRightToggleButtons(RectTransform parent)
        {
            Button netBtn = CreatePixelButton(parent, "NetToggleBtn", new Vector2(1f, 1f), new Vector2(-18f, -14f), new Vector2(118f, 36f), "[F1] NET", out _netToggleText);
            netBtn.onClick.AddListener(() => showConnectOverlay = !showConnectOverlay);

            Button mapBtn = CreatePixelButton(parent, "MapToggleBtn", new Vector2(1f, 1f), new Vector2(-144f, -14f), new Vector2(106f, 36f), "[M] MAP", out _mapToggleText);
            mapBtn.onClick.AddListener(() => showMinimap = !showMinimap);
        }

        private void BuildVitalsPanel(RectTransform parent)
        {
            _vitalsPanelObj = CreateSlicedPanel(parent, "ThematicVitalsPanel", uiPanelFrameSprite,
                new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f),
                new Vector2(18f, -68f), new Vector2(286f, 172f));
            _vitalsPanelRect = _vitalsPanelObj.GetComponent<RectTransform>();
            _vitalsPanelRect.localScale = new Vector3(1.30f, 1.30f, 1f);

            // Header bar with title and live stance pill
            Image headerBg = CreateSolidImage(_vitalsPanelRect, "HeaderStrip",
                new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f),
                new Vector2(0f, -6f), new Vector2(-12f, 26f),
                new Color(0.08f, 0.11f, 0.095f, 0.92f));

            CreateSolidImage(_vitalsPanelRect, "HeaderRule",
                new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f),
                new Vector2(0f, -32f), new Vector2(-12f, 2f),
                new Color(0.32f, 0.41f, 0.35f, 0.85f));

            CreateHudLabel(headerBg.rectTransform, "Title",
                new Vector2(0f, 0f), new Vector2(0.56f, 1f), new Vector2(0f, 0.5f),
                new Vector2(8f, 0f), Vector2.zero,
                12f, TextAlignmentOptions.MidlineLeft, new Color(0.95f, 0.84f, 0.48f), "STATUS // BIO");

            GameObject stanceObj = CreateSlicedPanel(headerBg.rectTransform, "StanceBadge", uiSlotFrameSprite,
                new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(1f, 0.5f),
                new Vector2(-4f, 0f), new Vector2(96f, 22f));
            _stanceBgImage = stanceObj.GetComponent<Image>();

            _stanceIconImage = CreateIconImage(stanceObj.GetComponent<RectTransform>(), "StanceIcon",
                new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(0f, 0.5f),
                new Vector2(5f, 0f), new Vector2(16f, 16f), uiStealthIcon);
            _stanceIconImage.enabled = false;

            _stanceText = CreateHudLabel(stanceObj.GetComponent<RectTransform>(), "StanceText",
                Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f),
                new Vector2(8f, 0f), new Vector2(-12f, 0f),
                11f, TextAlignmentOptions.Center, Color.white, "WALK");

            // 5 Segmented Vital Bars with Nano Banana 8-bit icons
            float y = -40f;
            const float step = 25f;
            _hpBar = CreateVitalRow(_vitalsPanelRect, "RowHP", y, uiHpIcon, "HP"); y -= step;
            _stmBar = CreateVitalRow(_vitalsPanelRect, "RowSTM", y, uiStaminaIcon, "STM"); y -= step;
            _fodBar = CreateVitalRow(_vitalsPanelRect, "RowFOD", y, uiFoodIcon, "FOD"); y -= step;
            _h2oBar = CreateVitalRow(_vitalsPanelRect, "RowH2O", y, uiWaterIcon, "H2O"); y -= step;
            _radBar = CreateVitalRow(_vitalsPanelRect, "RowRAD", y, uiRadiationIcon, "RAD");

            // Hazard alert banner (bleeding / radiation)
            _alertBarObj = CreateSlicedPanel(_vitalsPanelRect, "HazardAlert", uiSlotFrameSprite,
                new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(0.5f, 0f),
                new Vector2(0f, 8f), new Vector2(-16f, 24f));
            RectTransform alertRt = _alertBarObj.GetComponent<RectTransform>();
            _alertBgImage = _alertBarObj.GetComponent<Image>();

            _alertIconImage = CreateIconImage(alertRt, "AlertIcon",
                new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(0f, 0.5f),
                new Vector2(6f, 0f), new Vector2(18f, 18f), uiBleedIcon);

            _alertText = CreateHudLabel(alertRt, "AlertText",
                Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f),
                new Vector2(10f, 0f), new Vector2(-24f, 0f),
                11.5f, TextAlignmentOptions.Center, Color.white, "BLEEDING! [B] BANDAGE");
            _alertBarObj.SetActive(false);
        }

        private VitalBarUi CreateVitalRow(RectTransform parent, string name, float yOffset, Sprite iconSprite, string shortTag)
        {
            GameObject row = new GameObject(name, typeof(RectTransform));
            row.transform.SetParent(parent, false);
            RectTransform rowRt = row.GetComponent<RectTransform>();
            rowRt.anchorMin = new Vector2(0f, 1f);
            rowRt.anchorMax = new Vector2(1f, 1f);
            rowRt.pivot = new Vector2(0.5f, 1f);
            rowRt.anchoredPosition = new Vector2(0f, yOffset);
            rowRt.sizeDelta = new Vector2(-16f, 21f);

            Image iconImg = CreateIconImage(rowRt, "Icon",
                new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(0f, 0.5f),
                new Vector2(2f, 0f), new Vector2(18f, 18f), iconSprite);

            CreateHudLabel(rowRt, "Tag",
                new Vector2(0f, 0f), new Vector2(0f, 1f), new Vector2(0f, 0.5f),
                new Vector2(24f, 0f), new Vector2(34f, 0f),
                11f, TextAlignmentOptions.MidlineLeft, new Color(0.76f, 0.84f, 0.78f), shortTag);

            // Recessed dark metal gauge track
            Image trackBg = CreateSolidImage(rowRt, "TrackBorder",
                new Vector2(0f, 0.5f), new Vector2(1f, 0.5f), new Vector2(0.5f, 0.5f),
                new Vector2(29f, 0f), new Vector2(-60f, 16f),
                new Color(0.22f, 0.29f, 0.25f, 0.98f));

            Image trackInner = CreateSolidImage(trackBg.rectTransform, "TrackInner",
                Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f),
                Vector2.zero, new Vector2(-2f, -2f),
                new Color(0.03f, 0.04f, 0.045f, 0.98f));

            // Smooth fill bar (using anchored right-edge scaling via Image.Type.Filled)
            GameObject fillObj = new GameObject("Fill", typeof(RectTransform), typeof(Image));
            fillObj.transform.SetParent(trackInner.rectTransform, false);
            RectTransform fillRt = fillObj.GetComponent<RectTransform>();
            fillRt.anchorMin = Vector2.zero;
            fillRt.anchorMax = Vector2.one;
            fillRt.offsetMin = Vector2.zero;
            fillRt.offsetMax = Vector2.zero;
            Image fillImg = fillObj.GetComponent<Image>();
            fillImg.sprite = CreateFillHelperSprite();
            fillImg.type = Image.Type.Filled;
            fillImg.fillMethod = Image.FillMethod.Horizontal;
            fillImg.fillOrigin = (int)Image.OriginHorizontal.Left;
            fillImg.fillAmount = 1f;
            fillImg.raycastTarget = false;

            // Segmented notch + gloss highlight overlay
            GameObject segObj = new GameObject("Segments", typeof(RectTransform), typeof(Image));
            segObj.transform.SetParent(trackInner.rectTransform, false);
            RectTransform segRt = segObj.GetComponent<RectTransform>();
            segRt.anchorMin = Vector2.zero;
            segRt.anchorMax = Vector2.one;
            segRt.offsetMin = Vector2.zero;
            segRt.offsetMax = Vector2.zero;
            Image segImg = segObj.GetComponent<Image>();
            segImg.sprite = _barOverlaySprite;
            segImg.type = Image.Type.Simple;
            segImg.raycastTarget = false;

            TextMeshProUGUI valTmp = CreateHudLabel(trackInner.rectTransform, "Value",
                Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f),
                Vector2.zero, new Vector2(-8f, 0f),
                11f, TextAlignmentOptions.MidlineRight, Color.white, "100%");

            return new VitalBarUi
            {
                IconImage = iconImg,
                IconRect = iconImg.rectTransform,
                FillImage = fillImg,
                ValueText = valTmp
            };
        }

        private Sprite _solidWhiteSprite;
        private Sprite CreateFillHelperSprite()
        {
            if (_solidWhiteSprite == null)
            {
                Texture2D tex = new Texture2D(2, 2, TextureFormat.RGBA32, false)
                {
                    filterMode = FilterMode.Point
                };
                tex.SetPixels(new[] { Color.white, Color.white, Color.white, Color.white });
                tex.Apply(false, false);
                _solidWhiteSprite = RegisterOwned(Sprite.Create(tex, new Rect(0, 0, 2, 2), new Vector2(0.5f, 0.5f), 2f));
            }
            return _solidWhiteSprite;
        }

        private void BuildDesktopWeaponHotbar(RectTransform parent)
        {
            const float panelW = 668f;
            const float panelH = 104f;

            _hotbarPanelObj = CreateSlicedPanel(parent, "ThematicWeaponHotbar", uiPanelFrameSprite,
                new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0.5f, 0f),
                new Vector2(0f, 16f), new Vector2(panelW, panelH));
            RectTransform panelRt = _hotbarPanelObj.GetComponent<RectTransform>();
            panelRt.localScale = new Vector3(1.24f, 1.24f, 1f);

            // Header bar: active weapon name + ammo counter
            Image topStrip = CreateSolidImage(panelRt, "WeaponHeaderStrip",
                new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f),
                new Vector2(0f, -5f), new Vector2(-10f, 24f),
                new Color(0.11f, 0.145f, 0.125f, 0.98f));

            CreateSolidImage(panelRt, "WeaponHeaderRule",
                new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f),
                new Vector2(0f, -29f), new Vector2(-10f, 2f),
                new Color(0.32f, 0.41f, 0.35f, 0.85f));

            _activeWeaponNameText = CreateHudLabel(topStrip.rectTransform, "ActiveWeaponName",
                new Vector2(0f, 0f), new Vector2(0.58f, 1f), new Vector2(0f, 0.5f),
                new Vector2(8f, 0f), Vector2.zero,
                12.5f, TextAlignmentOptions.MidlineLeft, new Color(0.96f, 0.85f, 0.48f), "SURVIVAL HATCHET");

            _activeAmmoText = CreateHudLabel(topStrip.rectTransform, "ActiveAmmo",
                new Vector2(0.50f, 0f), new Vector2(1f, 1f), new Vector2(1f, 0.5f),
                new Vector2(-8f, 0f), Vector2.zero,
                13f, TextAlignmentOptions.MidlineRight, new Color(0.95f, 0.95f, 0.84f), "MELEE");

            // 5 Weapon Slots: [Q] Hatchet, [1] M1911, [2] Shotgun, [3] AK-47, [4] Sniper
            float curX = 12f;
            const float slotY = 9f;
            const float wpnW = 70f;
            const float slotH = 62f;
            const float gap = 6f;

            for (int i = 0; i < 5; i++)
            {
                sbyte slotId = (sbyte)(i - 1);
                string keyTag = slotId == PlayerInputState.WeaponSlotMelee ? "Q" : (slotId + 1).ToString();

                GameObject slotObj = CreateSlicedPanel(panelRt, "WpnSlot_" + keyTag, uiSlotFrameSprite,
                    new Vector2(0f, 0f), new Vector2(0f, 0f), new Vector2(0f, 0f),
                    new Vector2(curX, slotY), new Vector2(wpnW, slotH));
                RectTransform slotRt = slotObj.GetComponent<RectTransform>();
                Image frameImg = slotObj.GetComponent<Image>();
                frameImg.raycastTarget = true;

                Button btn = slotObj.AddComponent<Button>();
                btn.transition = Selectable.Transition.None;
                sbyte capturedSlot = slotId;
                btn.onClick.AddListener(() =>
                {
                    if (_inputCollector != null)
                    {
                        _inputCollector.RequestWeaponSlot(capturedSlot);
                    }
                });

                Image activeTopBar = CreateSolidImage(slotRt, "ActiveBar",
                    new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f),
                    new Vector2(0f, -2f), new Vector2(-4f, 3f),
                    new Color(0.98f, 0.76f, 0.24f, 1f));
                activeTopBar.enabled = false;

                Image keyBg = CreateSolidImage(slotRt, "KeyBg",
                    new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f),
                    new Vector2(4f, -6f), new Vector2(17f, 16f),
                    new Color(0.16f, 0.22f, 0.19f, 0.96f));
                TextMeshProUGUI keyTxt = CreateHudLabel(keyBg.rectTransform, "Key",
                    Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f),
                    Vector2.zero, Vector2.zero,
                    10f, TextAlignmentOptions.Center, Color.white, keyTag);

                Image iconImg = CreateIconImage(slotRt, "Icon",
                    new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
                    new Vector2(2f, 2f), new Vector2(42f, 30f), null);

                TextMeshProUGUI lblTxt = CreateHudLabel(slotRt, "Label",
                    new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(0.5f, 0f),
                    new Vector2(0f, 3f), new Vector2(-4f, 14f),
                    9.5f, TextAlignmentOptions.Center, new Color(0.84f, 0.88f, 0.84f), GetWeaponShortLabel(slotId));

                _weaponSlots[i] = new WeaponSlotUi
                {
                    SlotId = slotId,
                    FrameImage = frameImg,
                    ActiveTopBar = activeTopBar,
                    KeyBgImage = keyBg,
                    KeyText = keyTxt,
                    IconImage = iconImg,
                    LabelText = lblTxt
                };

                curX += wpnW + gap;
            }

            // Vertical divider between Weapons and Consumables
            CreateSolidImage(panelRt, "Divider",
                new Vector2(0f, 0f), new Vector2(0f, 0f), new Vector2(0.5f, 0f),
                new Vector2(curX + 3f, slotY + 5f), new Vector2(2f, slotH - 10f),
                new Color(0.30f, 0.40f, 0.34f, 0.85f));
            curX += 11f;

            // 5 Survival Consumable Slots
            (byte id, string key, string tag)[] itemDefs =
            {
                (QuickUseSlot.Bandage, "B", "BND"),
                (QuickUseSlot.Medkit, "6", "MED"),
                (QuickUseSlot.Ration, "7", "FOD"),
                (QuickUseSlot.Water, "8", "H2O"),
                (QuickUseSlot.AntiRad, "9", "RAD")
            };

            const float itemW = 48f;
            const float itemGap = 5f;
            for (int i = 0; i < itemDefs.Length; i++)
            {
                GameObject slotObj = CreateSlicedPanel(panelRt, "ItemSlot_" + itemDefs[i].tag, uiSlotFrameSprite,
                    new Vector2(0f, 0f), new Vector2(0f, 0f), new Vector2(0f, 0f),
                    new Vector2(curX, slotY), new Vector2(itemW, slotH));
                RectTransform slotRt = slotObj.GetComponent<RectTransform>();
                Image frameImg = slotObj.GetComponent<Image>();
                frameImg.raycastTarget = true;

                Button btn = slotObj.AddComponent<Button>();
                btn.transition = Selectable.Transition.None;
                byte capturedItem = itemDefs[i].id;
                btn.onClick.AddListener(() =>
                {
                    if (_inputCollector != null)
                    {
                        _inputCollector.RequestQuickUse(capturedItem);
                    }
                });

                Image pulseImg = CreateSolidImage(slotRt, "Pulse",
                    Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f),
                    Vector2.zero, new Vector2(-4f, -4f),
                    new Color(0.95f, 0.22f, 0.22f, 0f));
                pulseImg.enabled = false;

                Image keyBg = CreateSolidImage(slotRt, "KeyBg",
                    new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f),
                    new Vector2(4f, -4f), new Vector2(15f, 15f),
                    new Color(0.16f, 0.22f, 0.19f, 0.96f));
                TextMeshProUGUI keyTxt = CreateHudLabel(keyBg.rectTransform, "Key",
                    Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f),
                    Vector2.zero, Vector2.zero,
                    9.5f, TextAlignmentOptions.Center, Color.white, itemDefs[i].key);

                Image iconImg = CreateIconImage(slotRt, "Icon",
                    new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
                    new Vector2(0f, 2f), new Vector2(26f, 26f), null);

                TextMeshProUGUI countTxt = CreateHudLabel(slotRt, "Count",
                    new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(0.5f, 0f),
                    new Vector2(0f, 3f), new Vector2(-4f, 14f),
                    10.5f, TextAlignmentOptions.Center, new Color(0.96f, 0.88f, 0.52f), "x0");

                _itemSlots[i] = new ItemSlotUi
                {
                    QuickUseId = itemDefs[i].id,
                    FrameImage = frameImg,
                    PulseOutline = pulseImg,
                    KeyBgImage = keyBg,
                    KeyText = keyTxt,
                    IconImage = iconImg,
                    CountText = countTxt
                };

                curX += itemW + itemGap;
            }
        }

        private void BuildMobileWeaponPanel(RectTransform parent)
        {
            _mobileWeaponPanelObj = CreateSlicedPanel(parent, "MobileWeaponPanel", uiPanelFrameSprite,
                new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(1f, 1f),
                new Vector2(-18f, -60f), new Vector2(260f, 64f));
            RectTransform rt = _mobileWeaponPanelObj.GetComponent<RectTransform>();
            rt.localScale = new Vector3(1.10f, 1.10f, 1f);

            _mobileWeaponIcon = CreateIconImage(rt, "WpnIcon",
                new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f),
                new Vector2(10f, -8f), new Vector2(24f, 22f), null);

            _mobileWeaponText = CreateHudLabel(rt, "WpnText",
                new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0f, 1f),
                new Vector2(40f, -7f), new Vector2(-48f, 22f),
                12f, TextAlignmentOptions.MidlineLeft, new Color(0.96f, 0.86f, 0.50f), "HATCHET");

            _mobileItemsText = CreateHudLabel(rt, "ItemsText",
                new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(0.5f, 0f),
                new Vector2(0f, 7f), new Vector2(-16f, 20f),
                10.5f, TextAlignmentOptions.MidlineLeft, new Color(0.88f, 0.93f, 0.90f), "BND:0 MED:0 FOD:0 H2O:0 RAD:0");

            _mobileWeaponPanelObj.SetActive(false);
        }

        private void BuildMinimapPanel(RectTransform parent)
        {
            const float mapSize = 152f;
            const float boxW = mapSize + 14f;
            const float boxH = mapSize + 32f;

            _minimapPanelObj = CreateSlicedPanel(parent, "ThematicRadarMinimap", uiPanelFrameSprite,
                new Vector2(1f, 0f), new Vector2(1f, 0f), new Vector2(1f, 0f),
                new Vector2(-14f, 12f), new Vector2(boxW, boxH));
            _minimapPanelRect = _minimapPanelObj.GetComponent<RectTransform>();

            CreateHudLabel(_minimapPanelRect, "MapHeader",
                new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f),
                new Vector2(0f, -5f), new Vector2(-14f, 18f),
                10.5f, TextAlignmentOptions.MidlineLeft, new Color(0.86f, 0.90f, 0.72f), "RADAR // ISLAND [M]");

            GameObject mapObj = new GameObject("MapTexture", typeof(RectTransform), typeof(RawImage));
            mapObj.transform.SetParent(_minimapPanelRect, false);
            _minimapMapRect = mapObj.GetComponent<RectTransform>();
            _minimapMapRect.anchorMin = new Vector2(0.5f, 0f);
            _minimapMapRect.anchorMax = new Vector2(0.5f, 0f);
            _minimapMapRect.pivot = new Vector2(0.5f, 0f);
            _minimapMapRect.anchoredPosition = new Vector2(0f, 7f);
            _minimapMapRect.sizeDelta = new Vector2(mapSize, mapSize);
            _minimapRawImage = mapObj.GetComponent<RawImage>();
            _minimapRawImage.raycastTarget = false;

            // Compass cardinal labels
            CreateHudLabel(_minimapMapRect, "N", new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -2f), new Vector2(16f, 14f), 9.5f, TextAlignmentOptions.Center, new Color(0.98f, 0.86f, 0.46f), "N");
            CreateHudLabel(_minimapMapRect, "S", new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0f, 2f), new Vector2(16f, 14f), 9.5f, TextAlignmentOptions.Center, new Color(0.75f, 0.82f, 0.78f, 0.8f), "S");
            CreateHudLabel(_minimapMapRect, "W", new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(2f, 0f), new Vector2(16f, 14f), 9.5f, TextAlignmentOptions.Center, new Color(0.75f, 0.82f, 0.78f, 0.8f), "W");
            CreateHudLabel(_minimapMapRect, "E", new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(-2f, 0f), new Vector2(16f, 14f), 9.5f, TextAlignmentOptions.Center, new Color(0.75f, 0.82f, 0.78f, 0.8f), "E");

            for (int i = 0; i < MaxRemoteMapBlips; i++)
            {
                Image remoteImg = CreateSolidImage(_minimapMapRect, "RemoteBlip_" + i,
                    Vector2.zero, Vector2.zero, new Vector2(0.5f, 0.5f),
                    Vector2.zero, new Vector2(5f, 5f), new Color(0.45f, 0.86f, 1.0f, 0.96f));
                remoteImg.gameObject.SetActive(false);
                _remoteBlipRects[i] = remoteImg.rectTransform;
            }

            Image localOuter = CreateSolidImage(_minimapMapRect, "LocalBlip",
                Vector2.zero, Vector2.zero, new Vector2(0.5f, 0.5f),
                Vector2.zero, new Vector2(7f, 7f), new Color(0.28f, 1.0f, 0.45f, 1f));
            CreateSolidImage(localOuter.rectTransform, "Core",
                new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
                Vector2.zero, new Vector2(3f, 3f), Color.white);
            _localBlipRect = localOuter.rectTransform;
        }

        private void UpdateThematicHud()
        {
            if (!_hudBuilt || _bootstrap == null)
            {
                return;
            }

            bool isMobile = IsMobileMode;
            ClientEcsSession session = _bootstrap.Session;
            bool hasSession = session != null && session.HasWelcome;

            if (_mapToggleText != null)
            {
                _mapToggleText.text = showMinimap ? "[M] MAP" : "[M] OFF";
            }

            if (_netToggleText != null)
            {
                _netToggleText.text = showConnectOverlay ? "[F1] HIDE" : "[F1] NET";
            }

            if (_vitalsPanelObj != null && _vitalsPanelObj.activeSelf != hasSession)
            {
                _vitalsPanelObj.SetActive(hasSession);
            }

            if (_hotbarPanelObj != null)
            {
                bool showDesktopHotbar = hasSession && !isMobile;
                if (_hotbarPanelObj.activeSelf != showDesktopHotbar)
                {
                    _hotbarPanelObj.SetActive(showDesktopHotbar);
                }
            }

            if (_mobileWeaponPanelObj != null)
            {
                bool showMobileWpn = hasSession && isMobile && !showConnectOverlay;
                if (_mobileWeaponPanelObj.activeSelf != showMobileWpn)
                {
                    _mobileWeaponPanelObj.SetActive(showMobileWpn);
                }
            }

            if (_minimapPanelObj != null)
            {
                bool showMap = hasSession && showMinimap && _minimapTex != null && !(isMobile && showConnectOverlay);
                if (_minimapPanelObj.activeSelf != showMap)
                {
                    _minimapPanelObj.SetActive(showMap);
                }
            }

            if (!hasSession)
            {
                return;
            }

            LocalPlayerVitalsDto v = session.LocalVitals;
            UpdateVitalsUi(session, in v, isMobile);
            UpdateWeaponAndItemsUi(in v, isMobile);
            UpdateMinimapUi(session, isMobile);
        }

        private void UpdateVitalsUi(ClientEcsSession session, in LocalPlayerVitalsDto v, bool isMobile)
        {
            bool isAlive = v.RunState == SurvivorRunState.Alive;
            bool isBleeding = isAlive && (v.StatusFlags & SurvivorStatusFlags.Bleeding) != 0;
            bool isIrradiated = isAlive && (v.StatusFlags & SurvivorStatusFlags.Irradiated) != 0;
            bool isStealth = isAlive && (v.StatusFlags & SurvivorStatusFlags.Stealth) != 0;
            bool isSprinting = isAlive && (v.StatusFlags & SurvivorStatusFlags.Sprinting) != 0;

            float targetWidth = isMobile ? 248f : 286f;
            float targetHeight = (isBleeding || isIrradiated) ? 202f : 172f;
            _vitalsPanelRect.sizeDelta = new Vector2(targetWidth, targetHeight);
            _vitalsPanelRect.anchoredPosition = new Vector2(18f, isMobile ? -62f : -68f);
            float vScale = isMobile ? 1.05f : 1.30f;
            _vitalsPanelRect.localScale = new Vector3(vScale, vScale, 1f);

            // Stance badge
            if (!isAlive)
            {
                _stanceText.text = "DEAD";
                _stanceBgImage.color = new Color(0.75f, 0.22f, 0.22f, 1f);
                _stanceIconImage.enabled = false;
            }
            else if (isStealth)
            {
                bool hiddenInCover = session.WorldCollision != null &&
                                     session.TryGetLocalPlayerWorldPosition(out Vec2 localPos) &&
                                     session.WorldCollision.IsConcealedByCover(localPos);
                _stanceText.text = hiddenInCover ? "HIDDEN" : "STEALTH";
                _stanceBgImage.color = hiddenInCover
                    ? new Color(0.32f, 0.94f, 0.68f, 1f)
                    : new Color(0.45f, 0.90f, 0.96f, 1f);
                _stanceIconImage.sprite = uiStealthIcon;
                _stanceIconImage.enabled = uiStealthIcon != null;
            }
            else if (isSprinting)
            {
                _stanceText.text = "SPRINT";
                _stanceBgImage.color = new Color(1.0f, 0.78f, 0.34f, 1f);
                _stanceIconImage.sprite = uiSprintIcon;
                _stanceIconImage.enabled = uiSprintIcon != null;
            }
            else
            {
                _stanceText.text = "WALK";
                _stanceBgImage.color = new Color(0.82f, 0.88f, 0.84f, 0.92f);
                _stanceIconImage.enabled = false;
            }

            float maxHp = v.MaxHealth > 0f ? v.MaxHealth : 100f;
            Color hpColor = v.Health <= 30f
                ? new Color(0.94f, 0.22f, 0.20f)
                : (v.Health <= 60f ? new Color(0.88f, 0.64f, 0.20f) : new Color(0.28f, 0.80f, 0.38f));
            UpdateBar(_hpBar, v.Health / maxHp, Mathf.CeilToInt(v.Health) + "/" + Mathf.CeilToInt(maxHp), hpColor, v.Health <= 30f);

            Color stmColor = isStealth
                ? new Color(0.32f, 0.80f, 0.88f)
                : (isSprinting
                    ? new Color(0.98f, 0.76f, 0.22f)
                    : (v.Stamina < 20f ? new Color(0.88f, 0.38f, 0.22f) : new Color(0.34f, 0.70f, 0.90f)));
            UpdateBar(_stmBar, v.Stamina / 100f, Mathf.RoundToInt(v.Stamina) + "%", stmColor, false);

            UpdateBar(_fodBar, v.Hunger / 100f, Mathf.RoundToInt(v.Hunger) + "%",
                v.Hunger < 25f ? new Color(0.94f, 0.38f, 0.20f) : new Color(0.84f, 0.64f, 0.24f), v.Hunger < 20f);

            UpdateBar(_h2oBar, v.Thirst / 100f, Mathf.RoundToInt(v.Thirst) + "%",
                v.Thirst < 25f ? new Color(0.94f, 0.42f, 0.24f) : new Color(0.24f, 0.70f, 0.94f), v.Thirst < 20f);

            UpdateBar(_radBar, v.Radiation / 100f, Mathf.RoundToInt(v.Radiation) + "%",
                v.Radiation >= 50f ? new Color(0.96f, 0.28f, 0.18f) : new Color(0.52f, 0.90f, 0.26f), v.Radiation >= 35f);

            // Hazard Alert Strip
            if (isBleeding)
            {
                _alertBarObj.SetActive(true);
                float pulse = 0.65f + (Mathf.Sin(Time.unscaledTime * 8f) * 0.35f);
                _alertBgImage.color = new Color(1.0f, 0.28f, 0.24f, pulse);
                _alertIconImage.sprite = uiBleedIcon;
                _alertIconImage.enabled = uiBleedIcon != null;
                _alertText.text = isMobile ? "BLEEDING - TAP BND!" : "BLEEDING! PRESS [B] BANDAGE";
            }
            else if (isIrradiated)
            {
                _alertBarObj.SetActive(true);
                _alertBgImage.color = new Color(0.48f, 0.96f, 0.28f, 0.92f);
                _alertIconImage.sprite = uiRadiationIcon;
                _alertIconImage.enabled = uiRadiationIcon != null;
                _alertText.text = "IRRADIATED! PRESS [9] ANTIRAD";
            }
            else if (_alertBarObj.activeSelf)
            {
                _alertBarObj.SetActive(false);
            }
        }

        private static void UpdateBar(VitalBarUi bar, float pct, string text, Color color, bool pulseIcon)
        {
            if (bar == null)
            {
                return;
            }

            bar.FillImage.fillAmount = Mathf.Clamp01(pct);
            bar.FillImage.color = color;
            bar.ValueText.text = text;

            if (pulseIcon)
            {
                float s = 1f + (Mathf.Sin(Time.unscaledTime * 8f) * 0.12f);
                bar.IconRect.localScale = new Vector3(s, s, 1f);
            }
            else
            {
                bar.IconRect.localScale = Vector3.one;
            }
        }

        private void UpdateWeaponAndItemsUi(in LocalPlayerVitalsDto v, bool isMobile)
        {
            EntityViewManager evm = _bootstrap.EntityViewManager;

            if (isMobile)
            {
                Sprite activeIcon = GetWeaponSlotSprite(evm, v.ActiveWeaponSlot);
                _mobileWeaponIcon.sprite = activeIcon;
                _mobileWeaponIcon.enabled = activeIcon != null;
                _mobileWeaponText.text = FormatWeaponInfo(in v);
                _mobileItemsText.text = string.Format("BND:{0}  MED:{1}  FOD:{2}  H2O:{3}  RAD:{4}",
                    v.Bandages, v.Medkits, v.Rations, v.WaterBottles, v.AntiRads);
                return;
            }

            _activeWeaponNameText.text = GetWeaponDisplayName(v.ActiveWeaponSlot);
            _activeAmmoText.text = FormatAmmoBadge(in v, out Color ammoColor);
            _activeAmmoText.color = ammoColor;

            for (int i = 0; i < _weaponSlots.Length; i++)
            {
                WeaponSlotUi ui = _weaponSlots[i];
                bool unlocked = ui.SlotId == PlayerInputState.WeaponSlotMelee ||
                                (ui.SlotId >= 0 && (v.UnlockedWeaponsMask & (1 << ui.SlotId)) != 0);
                bool active = v.ActiveWeaponSlot == ui.SlotId;

                ui.FrameImage.sprite = active ? uiSlotActiveFrameSprite : uiSlotFrameSprite;
                ui.FrameImage.color = active ? Color.white : (unlocked ? Color.white : new Color(0.55f, 0.58f, 0.56f, 0.68f));
                ui.ActiveTopBar.enabled = active;
                ui.KeyBgImage.color = active
                    ? new Color(0.94f, 0.72f, 0.22f, 1f)
                    : (unlocked ? new Color(0.16f, 0.22f, 0.19f, 0.96f) : new Color(0.09f, 0.11f, 0.11f, 0.8f));
                ui.KeyText.color = active ? new Color(0.06f, 0.05f, 0.03f, 1f) : (unlocked ? Color.white : new Color(0.45f, 0.48f, 0.48f));

                Sprite icon = GetWeaponSlotSprite(evm, ui.SlotId);
                ui.IconImage.sprite = icon;
                ui.IconImage.enabled = icon != null;
                ui.IconImage.color = unlocked ? Color.white : new Color(0.36f, 0.40f, 0.38f, 0.28f);

                ui.LabelText.text = unlocked ? GetWeaponShortLabel(ui.SlotId) : "LOCKED";
                ui.LabelText.color = active
                    ? new Color(1.0f, 0.92f, 0.56f)
                    : (unlocked ? new Color(0.80f, 0.86f, 0.82f) : new Color(0.42f, 0.46f, 0.46f, 0.75f));
            }

            bool isAlive = v.RunState == SurvivorRunState.Alive;
            bool isBleeding = isAlive && (v.StatusFlags & SurvivorStatusFlags.Bleeding) != 0;
            bool isIrradiated = isAlive && (v.StatusFlags & SurvivorStatusFlags.Irradiated) != 0;

            UpdateItemSlot(_itemSlots[0], v.Bandages, evm != null ? evm.bandageSprite : null, isBleeding && v.Bandages > 0, new Color(0.96f, 0.20f, 0.20f));
            UpdateItemSlot(_itemSlots[1], v.Medkits, evm != null ? evm.medkitSprite : null, v.Health <= 45f && v.Medkits > 0, new Color(0.30f, 0.88f, 0.45f));
            UpdateItemSlot(_itemSlots[2], v.Rations, evm != null ? evm.rationSprite : null, v.Hunger < 30f && v.Rations > 0, new Color(0.92f, 0.72f, 0.24f));
            UpdateItemSlot(_itemSlots[3], v.WaterBottles, evm != null ? evm.waterBottleSprite : null, v.Thirst < 30f && v.WaterBottles > 0, new Color(0.26f, 0.76f, 0.96f));
            UpdateItemSlot(_itemSlots[4], v.AntiRads, evm != null ? evm.antiRadSprite : null, isIrradiated && v.AntiRads > 0, new Color(0.56f, 0.94f, 0.28f));
        }

        private void UpdateItemSlot(ItemSlotUi ui, byte count, Sprite icon, bool urgent, Color pulseColor)
        {
            bool hasItem = count > 0;
            ui.FrameImage.sprite = uiSlotFrameSprite;
            ui.FrameImage.color = hasItem ? Color.white : new Color(0.55f, 0.58f, 0.56f, 0.68f);
            ui.IconImage.sprite = icon;
            ui.IconImage.enabled = icon != null;
            ui.IconImage.color = hasItem ? Color.white : new Color(0.38f, 0.42f, 0.40f, 0.28f);
            ui.CountText.text = "x" + count;
            ui.CountText.color = hasItem ? new Color(0.96f, 0.88f, 0.52f) : new Color(0.44f, 0.48f, 0.48f, 0.72f);

            if (urgent)
            {
                ui.PulseOutline.enabled = true;
                float alpha = 0.16f + (Mathf.Sin(Time.unscaledTime * 8f) * 0.14f);
                ui.PulseOutline.color = new Color(pulseColor.r, pulseColor.g, pulseColor.b, alpha);
            }
            else if (ui.PulseOutline.enabled)
            {
                ui.PulseOutline.enabled = false;
            }
        }

        private void UpdateMinimapUi(ClientEcsSession session, bool isMobile)
        {
            if (_minimapRawImage == null || _minimapTex == null)
            {
                return;
            }

            if (_minimapRawImage.texture != _minimapTex)
            {
                _minimapRawImage.texture = _minimapTex;
            }

            if (isMobile)
            {
                _minimapPanelRect.anchorMin = new Vector2(1f, 1f);
                _minimapPanelRect.anchorMax = new Vector2(1f, 1f);
                _minimapPanelRect.pivot = new Vector2(1f, 1f);
                _minimapPanelRect.anchoredPosition = new Vector2(-18f, -138f);
                _minimapPanelRect.localScale = new Vector3(0.88f, 0.88f, 1f);
            }
            else
            {
                _minimapPanelRect.anchorMin = new Vector2(1f, 0f);
                _minimapPanelRect.anchorMax = new Vector2(1f, 0f);
                _minimapPanelRect.pivot = new Vector2(1f, 0f);
                _minimapPanelRect.anchoredPosition = new Vector2(-18f, 16f);
                _minimapPanelRect.localScale = new Vector3(1.25f, 1.25f, 1f);
            }

            WorldConfig cfg = session.WorldConfig;
            float worldW = Mathf.Max(1f, cfg.WidthTiles);
            float worldH = Mathf.Max(1f, cfg.HeightTiles);
            Vector2 mapSz = _minimapMapRect.sizeDelta;

            session.CopyRemotePlayerPositions(_remotePlayerPositionsScratch);
            int remoteCount = Mathf.Min(_remotePlayerPositionsScratch.Count, MaxRemoteMapBlips);
            for (int i = 0; i < MaxRemoteMapBlips; i++)
            {
                if (i < remoteCount)
                {
                    Vec2 rp = _remotePlayerPositionsScratch[i];
                    float rx = Mathf.Clamp01((rp.X - cfg.MinTileX) / worldW);
                    float ry = Mathf.Clamp01((rp.Y - cfg.MinTileY) / worldH);
                    _remoteBlipRects[i].anchoredPosition = new Vector2(rx * mapSz.x, ry * mapSz.y);
                    if (!_remoteBlipRects[i].gameObject.activeSelf)
                    {
                        _remoteBlipRects[i].gameObject.SetActive(true);
                    }
                }
                else if (_remoteBlipRects[i].gameObject.activeSelf)
                {
                    _remoteBlipRects[i].gameObject.SetActive(false);
                }
            }

            if (session.TryGetLocalPlayerWorldPosition(out Vec2 lp))
            {
                float lx = Mathf.Clamp01((lp.X - cfg.MinTileX) / worldW);
                float ly = Mathf.Clamp01((lp.Y - cfg.MinTileY) / worldH);
                _localBlipRect.anchoredPosition = new Vector2(lx * mapSz.x, ly * mapSz.y);
                float pulse = 1.0f + (Mathf.Sin(Time.unscaledTime * 6f) * 0.22f);
                _localBlipRect.localScale = new Vector3(pulse, pulse, 1f);
            }
        }

        private GameObject CreateSlicedPanel(
            Transform parent,
            string name,
            Sprite sprite,
            Vector2 anchorMin,
            Vector2 anchorMax,
            Vector2 pivot,
            Vector2 anchoredPos,
            Vector2 sizeDelta)
        {
            GameObject go = new GameObject(name, typeof(RectTransform), typeof(Image));
            go.transform.SetParent(parent, false);
            RectTransform rt = go.GetComponent<RectTransform>();
            rt.anchorMin = anchorMin;
            rt.anchorMax = anchorMax;
            rt.pivot = pivot;
            rt.anchoredPosition = anchoredPos;
            rt.sizeDelta = sizeDelta;

            Image img = go.GetComponent<Image>();
            img.sprite = sprite;
            img.type = sprite != null && sprite.border != Vector4.zero ? Image.Type.Sliced : Image.Type.Simple;
            img.pixelsPerUnitMultiplier = 0.65f;
            img.color = sprite != null ? Color.white : new Color(0.07f, 0.09f, 0.085f, 0.94f);
            img.raycastTarget = false;
            return go;
        }

        private Image CreateSolidImage(
            Transform parent,
            string name,
            Vector2 anchorMin,
            Vector2 anchorMax,
            Vector2 pivot,
            Vector2 anchoredPos,
            Vector2 sizeDelta,
            Color color)
        {
            GameObject go = new GameObject(name, typeof(RectTransform), typeof(Image));
            go.transform.SetParent(parent, false);
            RectTransform rt = go.GetComponent<RectTransform>();
            rt.anchorMin = anchorMin;
            rt.anchorMax = anchorMax;
            rt.pivot = pivot;
            rt.anchoredPosition = anchoredPos;
            rt.sizeDelta = sizeDelta;

            Image img = go.GetComponent<Image>();
            img.color = color;
            img.raycastTarget = false;
            return img;
        }

        private Image CreateIconImage(
            Transform parent,
            string name,
            Vector2 anchorMin,
            Vector2 anchorMax,
            Vector2 pivot,
            Vector2 anchoredPos,
            Vector2 sizeDelta,
            Sprite sprite)
        {
            GameObject go = new GameObject(name, typeof(RectTransform), typeof(Image));
            go.transform.SetParent(parent, false);
            RectTransform rt = go.GetComponent<RectTransform>();
            rt.anchorMin = anchorMin;
            rt.anchorMax = anchorMax;
            rt.pivot = pivot;
            rt.anchoredPosition = anchoredPos;
            rt.sizeDelta = sizeDelta;

            Image img = go.GetComponent<Image>();
            img.sprite = sprite;
            img.preserveAspect = true;
            img.raycastTarget = false;
            return img;
        }

        private TextMeshProUGUI CreateHudLabel(
            Transform parent,
            string name,
            Vector2 anchorMin,
            Vector2 anchorMax,
            Vector2 pivot,
            Vector2 anchoredPos,
            Vector2 sizeDelta,
            float fontSize,
            TextAlignmentOptions alignment,
            Color color,
            string initialText)
        {
            GameObject go = new GameObject(name, typeof(RectTransform), typeof(TextMeshProUGUI));
            go.transform.SetParent(parent, false);
            RectTransform rt = go.GetComponent<RectTransform>();
            rt.anchorMin = anchorMin;
            rt.anchorMax = anchorMax;
            rt.pivot = pivot;
            rt.anchoredPosition = anchoredPos;
            rt.sizeDelta = sizeDelta;

            TextMeshProUGUI tmp = go.GetComponent<TextMeshProUGUI>();
            if (_hudFont != null)
            {
                tmp.font = _hudFont;
            }
            tmp.fontSize = fontSize;
            tmp.fontStyle = FontStyles.Bold;
            tmp.alignment = alignment;
            tmp.color = color;
            tmp.text = initialText;
            tmp.textWrappingMode = TextWrappingModes.NoWrap;
            tmp.raycastTarget = false;
            return tmp;
        }

        private Button CreatePixelButton(
            Transform parent,
            string name,
            Vector2 anchor,
            Vector2 anchoredPos,
            Vector2 sizeDelta,
            string label,
            out TextMeshProUGUI labelTmp)
        {
            GameObject go = CreateSlicedPanel(parent, name, uiSlotFrameSprite, anchor, anchor, anchor, anchoredPos, sizeDelta);
            Image img = go.GetComponent<Image>();
            img.raycastTarget = true;

            Button btn = go.AddComponent<Button>();
            ColorBlock cb = btn.colors;
            cb.normalColor = Color.white;
            cb.highlightedColor = new Color(1.15f, 1.12f, 0.95f, 1f);
            cb.pressedColor = new Color(0.82f, 0.85f, 0.78f, 1f);
            btn.colors = cb;

            labelTmp = CreateHudLabel(go.transform, "Text",
                Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f),
                Vector2.zero, Vector2.zero,
                13.5f, TextAlignmentOptions.Center, new Color(0.94f, 0.96f, 0.90f), label);
            return btn;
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
                    ? new Vector2(_desktopNoticeAnchoredPos.x, 112f)
                    : new Vector2(_desktopNoticeAnchoredPos.x, 160f);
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
                    controlsText.text = "<color=#FFFFFF><b>[WASD]</b></color> Move  <color=#FFD966><b>[2x Dir]</b></color> Sprint  <color=#6BE3EC><b>[Shift]</b></color> Stealth  <color=#FFFFFF><b>[LMB]</b></color> Attack  <color=#FFFFFF><b>[Q/1-4]</b></color> Weapons  <color=#FFFFFF><b>[5-9/B]</b></color> Items  <color=#FFFFFF><b>[R]</b></color> Reload";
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

            // Hide legacy static TMP vitals container replaced by our thematic panel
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
            if (_bootstrap == null || !showConnectOverlay)
            {
                if (_inputCollector != null)
                {
                    _inputCollector.ExternalUiTextFocus = false;
                    _inputCollector.ExternalPointerOverHud = false;
                }
                return;
            }

            float uiScale = ComputeUiScale();
            EnsureOverlayStyles(uiScale);
            DrawQuickConnectPanel(uiScale);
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
            return IsMobileMode
                ? Mathf.Clamp(minDim / 420f, 0.9f, 1.30f)
                : Mathf.Clamp(minDim / 720f, 0.9f, 1.25f);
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
            float topOffset = Mathf.Round(52f * scale);
            Rect panelRect = new Rect(Screen.width - width - margin, topOffset, width, height);

            if (_inputCollector != null && Event.current.type == EventType.Repaint)
            {
                _inputCollector.ExternalPointerOverHud = panelRect.Contains(Event.current.mousePosition);
            }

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

        private void EnsureOverlayStyles(float scale)
        {
            int fontBucket = Mathf.RoundToInt(scale * 10f);
            if (_boxStyle != null && _lastScaledFontBucket == fontBucket)
            {
                return;
            }

            _lastScaledFontBucket = fontBucket;

            if (_panelBgTex == null)
            {
                _panelBgTex = CreateFramedPixelTexture(new Color(0.06f, 0.08f, 0.075f, 0.94f), new Color(0.30f, 0.40f, 0.34f, 0.98f));
                _buttonBgTex = CreateFramedPixelTexture(new Color(0.10f, 0.14f, 0.13f, 0.95f), new Color(0.34f, 0.46f, 0.38f, 0.98f));
                _buttonHoverTex = CreateFramedPixelTexture(new Color(0.16f, 0.22f, 0.19f, 0.98f), new Color(0.90f, 0.72f, 0.28f, 1.0f));
                _fieldBgTex = CreateFramedPixelTexture(new Color(0.03f, 0.05f, 0.05f, 0.96f), new Color(0.24f, 0.33f, 0.30f, 0.95f));
            }

            int headerFont = Mathf.Clamp(Mathf.RoundToInt(12f * scale), 11, 18);
            int bodyFont = Mathf.Clamp(Mathf.RoundToInt(11f * scale), 10, 16);

            _boxStyle = new GUIStyle(GUI.skin.box) { border = new RectOffset(2, 2, 2, 2) };
            _boxStyle.normal.background = _panelBgTex;

            _headerStyle = new GUIStyle(GUI.skin.label) { fontStyle = FontStyle.Bold, fontSize = headerFont };
            _headerStyle.normal.textColor = new Color(0.95f, 0.86f, 0.56f);

            _labelStyle = new GUIStyle(GUI.skin.label) { fontSize = bodyFont, wordWrap = true };
            _labelStyle.normal.textColor = new Color(0.90f, 0.94f, 0.92f);

            _textFieldStyle = new GUIStyle(GUI.skin.textField) { fontSize = bodyFont, border = new RectOffset(2, 2, 2, 2), padding = new RectOffset(6, 6, 3, 3) };
            _textFieldStyle.normal.background = _fieldBgTex;
            _textFieldStyle.focused.background = _fieldBgTex;
            _textFieldStyle.normal.textColor = new Color(0.95f, 0.97f, 0.96f);
            _textFieldStyle.focused.textColor = Color.white;

            _buttonStyle = new GUIStyle(GUI.skin.button) { fontSize = bodyFont, fontStyle = FontStyle.Bold, border = new RectOffset(2, 2, 2, 2) };
            _buttonStyle.normal.background = _buttonBgTex;
            _buttonStyle.hover.background = _buttonHoverTex;
            _buttonStyle.active.background = _buttonHoverTex;
            _buttonStyle.normal.textColor = new Color(0.94f, 0.97f, 0.94f);
            _buttonStyle.hover.textColor = Color.white;
            _buttonStyle.active.textColor = Color.white;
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

        private static string FormatWeaponInfo(in LocalPlayerVitalsDto v)
        {
            if (v.ActiveWeaponSlot == PlayerInputState.WeaponSlotMelee)
            {
                return "Hatchet [MELEE]";
            }

            if (v.ActiveWeaponSlot >= 0 && WeaponCatalog.TryGet(v.ActiveWeaponSlot, out WeaponDef def))
            {
                return def.Name + " [" + v.CurrentAmmo + "/" + v.ReserveAmmo + "]";
            }

            return "Hatchet [MELEE]";
        }
    }
}
