using DyingHorizon.Shared.Components;
using DyingHorizon.Shared.Protocol;
using DyingHorizon.Shared.Systems;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;
using TouchPhase = UnityEngine.InputSystem.TouchPhase;

namespace DyingHorizon.Client
{
    public sealed class ClientInputCollector : MonoBehaviour
    {
        private const float TouchStickDeadzone = 0.14f;
        private const float TouchAutoFireThreshold = 0.62f;
        private const float TouchAutoSprintThreshold = 0.85f;
        private const float DoubleTapWindowSeconds = 0.32f;

        public Camera aimCamera;

        public bool ExternalUiTextFocus { get; set; }
        public bool ExternalPointerOverHud { get; set; }

        private Vector2 _currentMove;
        private Vector2 _currentAim = Vector2.right;
        private bool _mouseFireHeld;
        private bool _mobileFireHeld;
        private bool _keyboardSprintActive;
        private bool _keyboardStealthHeld;
        private bool _mobileSprintHeld;
        private bool _mobileStealthHeld;
        private readonly float[] _lastDirTapTime = new float[] { -10f, -10f, -10f, -10f };
        private float _localStamina = 100f;
        private bool _fireLatched;
        private bool _reloadLatched;
        private bool _interactLatched;
        private bool _respawnLatched;
        private sbyte _requestedWeaponSlot = PlayerInputState.WeaponSlotNoChange;
        private byte _quickUseLatched = QuickUseSlot.None;
        private sbyte _lastKnownActiveSlot = 0;

        private bool _isMobileMode;
        private bool _webglOverlayActive;
        private float _lastMobileAimTime = -10f;

        // Touchscreen twin-stick fallback when HTML touch overlay is absent.
        private int _leftTouchId = -1;
        private Vector2 _leftTouchOrigin;
        private int _rightTouchId = -1;
        private Vector2 _rightTouchOrigin;

        public Vector2 CurrentAimDirection => _currentAim;
        public bool IsMobileMode => _isMobileMode || Application.isMobilePlatform;

        public void SyncActiveWeaponSlot(sbyte activeSlot)
        {
            _lastKnownActiveSlot = activeSlot;
        }

        public void SyncLocalStamina(float stamina)
        {
            _localStamina = stamina;
            if (stamina <= 0.5f)
            {
                _keyboardSprintActive = false;
            }
        }

        public void RequestWeaponSlot(sbyte slot)
        {
            _requestedWeaponSlot = slot;
        }

        public void RequestQuickUse(byte quickUseSlot)
        {
            if (quickUseSlot != QuickUseSlot.None)
            {
                _quickUseLatched = quickUseSlot;
            }
        }

        private void Awake()
        {
            if (Application.isMobilePlatform)
            {
                _isMobileMode = true;
            }
        }

        private void Update()
        {
            bool textBlocked = ExternalUiTextFocus || IsUiInputFieldFocused();
            bool pointerOverUi = ExternalPointerOverHud || (EventSystem.current != null && EventSystem.current.IsPointerOverGameObject());

            Vector2 move = Vector2.zero;
            _mouseFireHeld = false;
            _mobileFireHeld = false;
            _keyboardStealthHeld = false;
            _mobileSprintHeld = false;
            _mobileStealthHeld = false;

            Keyboard kb = Keyboard.current;
            Mouse mouse = Mouse.current;

            if (!textBlocked && kb != null)
            {
                bool upHeld = kb.wKey.isPressed || kb.upArrowKey.isPressed;
                bool downHeld = kb.sKey.isPressed || kb.downArrowKey.isPressed;
                bool leftHeld = kb.aKey.isPressed || kb.leftArrowKey.isPressed;
                bool rightHeld = kb.dKey.isPressed || kb.rightArrowKey.isPressed;

                float mx = (rightHeld ? 1f : 0f) - (leftHeld ? 1f : 0f);
                float my = (upHeld ? 1f : 0f) - (downHeld ? 1f : 0f);

                if (mx != 0f || my != 0f)
                {
                    Vector2 raw = new Vector2(mx, my);
                    move = raw.sqrMagnitude > 1f ? raw.normalized : raw;
                }

                // Shift enters stealth; double-tapping a movement key enters sprint and holds it while steering.
                _keyboardStealthHeld = kb.leftShiftKey.isPressed || kb.rightShiftKey.isPressed;
                if (_keyboardStealthHeld)
                {
                    _keyboardSprintActive = false;
                }
                else
                {
                    float now = Time.unscaledTime;
                    HandleDirectionTap(0, kb.wKey.wasPressedThisFrame || kb.upArrowKey.wasPressedThisFrame, now);
                    HandleDirectionTap(1, kb.sKey.wasPressedThisFrame || kb.downArrowKey.wasPressedThisFrame, now);
                    HandleDirectionTap(2, kb.aKey.wasPressedThisFrame || kb.leftArrowKey.wasPressedThisFrame, now);
                    HandleDirectionTap(3, kb.dKey.wasPressedThisFrame || kb.rightArrowKey.wasPressedThisFrame, now);

                    if (move.sqrMagnitude <= 0.0025f || _localStamina <= 0.5f)
                    {
                        _keyboardSprintActive = false;
                    }
                }

                // Slots: 0/Q = Hatchet (-1), 1-4 = Firearms (0-3)
                if (kb.digit0Key.wasPressedThisFrame || kb.qKey.wasPressedThisFrame) _requestedWeaponSlot = PlayerInputState.WeaponSlotMelee;
                else if (kb.digit1Key.wasPressedThisFrame) _requestedWeaponSlot = 0;
                else if (kb.digit2Key.wasPressedThisFrame) _requestedWeaponSlot = 1;
                else if (kb.digit3Key.wasPressedThisFrame) _requestedWeaponSlot = 2;
                else if (kb.digit4Key.wasPressedThisFrame) _requestedWeaponSlot = 3;

                // Quick-use items: 5/H/B Bandage, 6 Medkit, 7 Ration, 8 Water, 9 AntiRad
                if (kb.digit5Key.wasPressedThisFrame || kb.hKey.wasPressedThisFrame || kb.bKey.wasPressedThisFrame)
                {
                    _quickUseLatched = QuickUseSlot.Bandage;
                }
                else if (kb.digit6Key.wasPressedThisFrame) _quickUseLatched = QuickUseSlot.Medkit;
                else if (kb.digit7Key.wasPressedThisFrame) _quickUseLatched = QuickUseSlot.Ration;
                else if (kb.digit8Key.wasPressedThisFrame) _quickUseLatched = QuickUseSlot.Water;
                else if (kb.digit9Key.wasPressedThisFrame) _quickUseLatched = QuickUseSlot.AntiRad;

                if (kb.rKey.wasPressedThisFrame) _reloadLatched = true;
                if (kb.eKey.wasPressedThisFrame) _interactLatched = true;
                if (kb.spaceKey.wasPressedThisFrame || kb.enterKey.wasPressedThisFrame) _respawnLatched = true;
            }

            if (mouse != null && !textBlocked && !pointerOverUi)
            {
                // Ignore synthetic mouse clicks generated by mobile touch browsers when mobile mode is active.
                if (!_isMobileMode)
                {
                    _mouseFireHeld = mouse.leftButton.isPressed;
                    if (mouse.leftButton.wasPressedThisFrame)
                    {
                        _fireLatched = true;
                    }
                }
                else if (mouse.delta.ReadValue().sqrMagnitude > 25f && !_webglOverlayActive)
                {
                    // Hybrid device switched back to physical mouse movement.
                    _isMobileMode = false;
                }

                float scrollY = mouse.scroll.ReadValue().y;
                if (Mathf.Abs(scrollY) > 0.1f)
                {
                    int dir = scrollY > 0f ? 1 : -1;
                    // Cycle across [-1 (Hatchet), 0..WeaponCatalog.Count-1]
                    int totalSlots = WeaponCatalog.Count + 1;
                    int curIndex = Mathf.Clamp(_lastKnownActiveSlot + 1, 0, totalSlots - 1);
                    int nextIndex = (curIndex + dir + totalSlots) % totalSlots;
                    _requestedWeaponSlot = (sbyte)(nextIndex - 1);
                }
            }

            // WebGL HTML/CSS dual-stick touch overlay
            if (WebGlPwaBridge.TryReadMobileInput(out MobileInputSample mobile))
            {
                if (mobile.IsMobileMode)
                {
                    _isMobileMode = true;
                    _webglOverlayActive = true;
                }

                if (!textBlocked)
                {
                    Vector2 mobileMove = new Vector2(mobile.MoveX, mobile.MoveY);
                    if (mobileMove.sqrMagnitude > 0.0004f)
                    {
                        move = mobileMove.sqrMagnitude > 1f ? mobileMove.normalized : mobileMove;
                    }

                    Vector2 mobileAim = new Vector2(mobile.AimX, mobile.AimY);
                    if (mobileAim.sqrMagnitude > 0.0025f)
                    {
                        _currentAim = mobileAim.normalized;
                        _lastMobileAimTime = Time.unscaledTime;
                    }

                    if ((mobile.ActionFlags & ActionFlags.Fire) != 0)
                    {
                        _mobileFireHeld = true;
                        _fireLatched = true;
                        _lastMobileAimTime = Time.unscaledTime;
                    }

                    if ((mobile.ActionFlags & ActionFlags.Sprint) != 0)
                    {
                        _mobileSprintHeld = true;
                    }

                    if ((mobile.ActionFlags & ActionFlags.Stealth) != 0)
                    {
                        _mobileStealthHeld = true;
                    }

                    if ((mobile.ActionFlags & ActionFlags.Reload) != 0) _reloadLatched = true;
                    if ((mobile.ActionFlags & ActionFlags.Interact) != 0) _interactLatched = true;
                    if ((mobile.ActionFlags & ActionFlags.Respawn) != 0) _respawnLatched = true;

                    if (mobile.RequestedWeaponSlot != PlayerInputState.WeaponSlotNoChange)
                    {
                        _requestedWeaponSlot = mobile.RequestedWeaponSlot;
                    }

                    if (mobile.QuickUseSlot != QuickUseSlot.None)
                    {
                        _quickUseLatched = mobile.QuickUseSlot;
                    }
                }
            }

            if (!_webglOverlayActive && !textBlocked)
            {
                PollTouchscreenFallback(ref move);
            }

            _currentMove = move.sqrMagnitude > 1f ? move.normalized : move;

            // On mobile, when walking without touching the right aim stick, face movement direction naturally.
            if (IsMobileMode &&
                _currentMove.sqrMagnitude > 0.04f &&
                (Time.unscaledTime - _lastMobileAimTime) > 0.45f)
            {
                _currentAim = _currentMove.normalized;
            }
        }

        public C2S_Input ConsumeInputForTick(Vector2 localPlayerWorldPos, bool isLocalPlayerDead, uint clientTick)
        {
            UpdateAimDirection(localPlayerWorldPos);

            byte flags = ActionFlags.None;
            if (!isLocalPlayerDead)
            {
                if (_mouseFireHeld || _mobileFireHeld || _fireLatched) flags |= ActionFlags.Fire;
                if (_reloadLatched) flags |= ActionFlags.Reload;
                if (_interactLatched) flags |= ActionFlags.Interact;
                if (_keyboardStealthHeld || _mobileStealthHeld)
                {
                    flags |= ActionFlags.Stealth;
                }
                else if (_keyboardSprintActive || _mobileSprintHeld)
                {
                    flags |= ActionFlags.Sprint;
                }
            }
            else if (_respawnLatched)
            {
                flags |= ActionFlags.Respawn;
            }

            C2S_Input cmd = new C2S_Input
            {
                InputSeq = 0u, // Assigned by ClientPredictionController
                ClientTick = clientTick,
                MoveX = isLocalPlayerDead ? 0f : _currentMove.x,
                MoveY = isLocalPlayerDead ? 0f : _currentMove.y,
                AimX = _currentAim.x,
                AimY = _currentAim.y,
                ActionFlags = flags,
                WeaponSlot = _requestedWeaponSlot,
                QuickUseSlot = isLocalPlayerDead ? QuickUseSlot.None : _quickUseLatched
            };

            _fireLatched = false;
            _reloadLatched = false;
            _interactLatched = false;
            _respawnLatched = false;
            _requestedWeaponSlot = PlayerInputState.WeaponSlotNoChange;
            _quickUseLatched = QuickUseSlot.None;

            return cmd;
        }

        private void PollTouchscreenFallback(ref Vector2 move)
        {
            Touchscreen ts = Touchscreen.current;
            if (ts == null)
            {
                return;
            }

            float stickRadius = Mathf.Clamp(Mathf.Min(Screen.width, Screen.height) * 0.14f, 48f, 110f);
            float halfWidth = Screen.width * 0.5f;
            bool leftSeen = false;
            bool rightSeen = false;

            var touches = ts.touches;
            for (int i = 0; i < touches.Count; i++)
            {
                TouchControl touch = touches[i];
                TouchPhase phase = touch.phase.ReadValue();
                if (phase == TouchPhase.None)
                {
                    continue;
                }

                int id = touch.touchId.ReadValue();
                Vector2 pos = touch.position.ReadValue();
                bool active = phase == TouchPhase.Began || phase == TouchPhase.Moved || phase == TouchPhase.Stationary;

                if (phase == TouchPhase.Began)
                {
                    _isMobileMode = true;
                    if (EventSystem.current != null && EventSystem.current.IsPointerOverGameObject(id))
                    {
                        continue;
                    }

                    if (pos.x < halfWidth && _leftTouchId < 0)
                    {
                        _leftTouchId = id;
                        _leftTouchOrigin = pos;
                    }
                    else if (pos.x >= halfWidth && _rightTouchId < 0)
                    {
                        _rightTouchId = id;
                        _rightTouchOrigin = pos;
                    }
                }

                if (id == _leftTouchId)
                {
                    if (!active)
                    {
                        _leftTouchId = -1;
                    }
                    else
                    {
                        leftSeen = true;
                        Vector2 delta = (pos - _leftTouchOrigin) / stickRadius;
                        float mag = delta.magnitude;
                        if (mag > TouchStickDeadzone)
                        {
                            float scaled = Mathf.Clamp01((mag - TouchStickDeadzone) / (1f - TouchStickDeadzone));
                            move = (delta / mag) * scaled;
                            if (mag >= TouchAutoSprintThreshold)
                            {
                                _mobileSprintHeld = true;
                            }
                        }
                    }
                }
                else if (id == _rightTouchId)
                {
                    if (!active)
                    {
                        _rightTouchId = -1;
                    }
                    else
                    {
                        rightSeen = true;
                        Vector2 delta = (pos - _rightTouchOrigin) / stickRadius;
                        float mag = delta.magnitude;
                        if (mag > TouchStickDeadzone)
                        {
                            _currentAim = delta / mag;
                            _lastMobileAimTime = Time.unscaledTime;
                            if (mag >= TouchAutoFireThreshold)
                            {
                                _mobileFireHeld = true;
                                _fireLatched = true;
                            }
                        }
                    }
                }
            }

            if (!leftSeen) _leftTouchId = -1;
            if (!rightSeen) _rightTouchId = -1;
        }

        private void UpdateAimDirection(Vector2 localPlayerWorldPos)
        {
            if (IsMobileMode)
            {
                return;
            }

            Camera cam = aimCamera != null ? aimCamera : Camera.main;
            Mouse mouse = Mouse.current;
            if (cam == null || mouse == null)
            {
                return;
            }

            Vector2 screenPos = mouse.position.ReadValue();
            float depth = Mathf.Abs(cam.transform.position.z);
            Vector3 worldPoint = cam.ScreenToWorldPoint(new Vector3(screenPos.x, screenPos.y, depth));
            Vector2 delta = new Vector2(worldPoint.x - localPlayerWorldPos.x, worldPoint.y - localPlayerWorldPos.y);
            if (delta.sqrMagnitude > 0.0004f)
            {
                _currentAim = delta.normalized;
            }
        }

        private void HandleDirectionTap(int dirIndex, bool pressedThisFrame, float now)
        {
            if (!pressedThisFrame)
            {
                return;
            }

            if ((now - _lastDirTapTime[dirIndex]) <= DoubleTapWindowSeconds && _localStamina > PlayerMovementSystem.SprintMinStamina)
            {
                _keyboardSprintActive = true;
                _lastDirTapTime[dirIndex] = -10f;
            }
            else
            {
                _lastDirTapTime[dirIndex] = now;
            }
        }

        private static bool IsUiInputFieldFocused()
        {
            if (EventSystem.current == null || EventSystem.current.currentSelectedGameObject == null)
            {
                return false;
            }

            GameObject selected = EventSystem.current.currentSelectedGameObject;
            return selected.GetComponent<TMPro.TMP_InputField>() != null
                || selected.GetComponent<UnityEngine.UI.InputField>() != null;
        }
    }
}
