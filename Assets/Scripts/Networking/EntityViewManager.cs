using System.Collections.Generic;
using DyingHorizon.Shared.Components;
using TMPro;
using UnityEngine;

namespace DyingHorizon.Client
{
    public sealed class EntityViewManager : MonoBehaviour
    {
        private const int ProjectileSortingOrder = 31000;
        private const int VfxSortingOrder = 31300;
        private const int PopupSortingOrder = 31500;

        private static readonly int[] Legacy3FrameCycle = new int[] { 0, 1, 0, 2 };
        private static readonly Color[] RemoteSurvivorTints = new Color[]
        {
            Color.white,
            new Color(0.94f, 0.98f, 1.00f, 1f),
            new Color(1.00f, 0.96f, 0.91f, 1f),
            new Color(0.93f, 1.00f, 0.94f, 1f),
            new Color(0.98f, 0.94f, 1.00f, 1f)
        };

        [System.Serializable]
        public sealed class WeaponDirectionalSprites
        {
            public Sprite[] walkRight = new Sprite[8];
            public Sprite[] runRight = new Sprite[8];
            public Sprite[] up = new Sprite[8];
            public Sprite[] upRight = new Sprite[8];
            public Sprite[] downRight = new Sprite[8];
            public Sprite[] down = new Sprite[8];
        }

        private enum AimSector : byte
        {
            Right = 0,
            UpRight = 1,
            Up = 2,
            UpLeft = 3,
            Left = 4,
            DownLeft = 5,
            Down = 6,
            DownRight = 7
        }

        private sealed class EntityViewInstance
        {
            public uint NetId;
            public EntityKind Kind;
            public byte SubType;
            public GameObject Root;
            public SpriteRenderer MainRenderer;
            public ClientYSort2D YSort;
            public SpriteRenderer ShadowRenderer;
            public SpriteRenderer RadGlowRenderer;
            public Transform WeaponHolder;
            public SpriteRenderer MuzzleFlashRenderer;
            public TextMeshPro NameLabel;

            public float AnimTimer;
            public int AnimStep;
            public bool WasSprintingAnim;
            public sbyte LastAnimWeaponSlot;
            public AimSector LastAimSector;
            public float HitFlashTimer;
            public float MuzzleFlashTimer;
            public float MeleeSwingTimer;
            public float RecoilOffset;
            public bool IsLocalPlayer;
        }

        private sealed class PixelParticleInstance
        {
            public GameObject Go;
            public SpriteRenderer Sr;
            public Vector3 Velocity;
            public float Age;
            public float Lifetime;
            public float StartScale;
            public float EndScale;
            public Color BaseColor;
            public bool FadeOut;
        }

        private sealed class WorldPopupInstance
        {
            public GameObject Go;
            public TextMeshPro Tmp;
            public float Age;
            public float Lifetime;
            public Color BaseColor;
        }

        [Header("Containers")]
        public Transform entitiesContainer;

        [Header("Survivor Sprites")]
        public Sprite[] survivorWalkSprites = new Sprite[8];
        public Sprite[] survivorRunSprites = new Sprite[8];
        public WeaponDirectionalSprites survivorHatchet = new WeaponDirectionalSprites();
        public WeaponDirectionalSprites survivorPistol = new WeaponDirectionalSprites();
        public WeaponDirectionalSprites survivorShotgun = new WeaponDirectionalSprites();
        public WeaponDirectionalSprites survivorRifle = new WeaponDirectionalSprites();
        public WeaponDirectionalSprites survivorSniper = new WeaponDirectionalSprites();
        public Sprite shadowSprite;
        public float playerScale = 1.04f;
        public float playerShadowScale = 0.58f;

        [Header("Weapons & Projectiles")]
        public Sprite hatchetSprite;
        public Sprite pistolSprite;
        public Sprite shotgunSprite;
        public Sprite rifleSprite;
        public Sprite sniperRifleSprite;
        public Sprite bulletSprite;
        public Sprite muzzleFlashSprite;

        [Header("Enemy Sprites")]
        public Sprite[] walkerWalkSprites = new Sprite[8];
        public float walkerScale = 1.05f;
        public Sprite[] runnerWalkSprites = new Sprite[8];
        public float runnerScale = 1.02f;
        public Sprite[] militaryZombieWalkSprites = new Sprite[8];
        public float militaryZombieScale = 1.12f;
        public Sprite[] irradiatedBruteWalkSprites = new Sprite[8];
        public float irradiatedBruteScale = 1.42f;

        [Header("Loot Sprites")]
        public Sprite supplyCrateSprite;
        public Sprite bandageSprite;
        public Sprite waterBottleSprite;
        public Sprite medkitSprite;
        public Sprite rationSprite;
        public Sprite antiRadSprite;

        [Header("Animation")]
        public float walkAnimationFps = 10f;
        public float sprintAnimationFps = 14f;
        public float runnerAnimationFps = 13.5f;

        [Header("Camera Feedback")]
        public ClientCameraFollow2D cameraFollow;

        private readonly Dictionary<uint, EntityViewInstance> _activeViews = new Dictionary<uint, EntityViewInstance>(256);
        private readonly Dictionary<EntityKind, Stack<EntityViewInstance>> _pools = new Dictionary<EntityKind, Stack<EntityViewInstance>>(4);
        private readonly List<uint> _staleScratch = new List<uint>(32);

        private readonly List<PixelParticleInstance> _activeParticles = new List<PixelParticleInstance>(64);
        private readonly Stack<PixelParticleInstance> _particlePool = new Stack<PixelParticleInstance>(64);
        private readonly List<WorldPopupInstance> _activePopups = new List<WorldPopupInstance>(24);
        private readonly Stack<WorldPopupInstance> _popupPool = new Stack<WorldPopupInstance>(24);

        private Transform _vfxContainer;
        private Texture2D _pixelDotTex;
        private Sprite _pixelDotSprite;
        private Texture2D _slashArcTex;
        private Sprite _slashArcSprite;
        private Texture2D _radGlowTex;
        private Sprite _radGlowSprite;

        private uint _localPlayerNetId;
        private bool _wasLocalBleeding;

        public Transform LocalPlayerTransform { get; private set; }
        public int ActiveViewCount => _activeViews.Count;

        private void Awake()
        {
            EnsureContainer();
            EnsurePools();
            EnsureProceduralVfxSprites();
        }

        private void OnDestroy()
        {
            if (_pixelDotSprite != null) Destroy(_pixelDotSprite);
            if (_slashArcSprite != null) Destroy(_slashArcSprite);
            if (_radGlowSprite != null) Destroy(_radGlowSprite);
            if (_pixelDotTex != null) Destroy(_pixelDotTex);
            if (_slashArcTex != null) Destroy(_slashArcTex);
            if (_radGlowTex != null) Destroy(_radGlowTex);
        }

        public void ClearAllViews()
        {
            foreach (KeyValuePair<uint, EntityViewInstance> kvp in _activeViews)
            {
                ReturnToPool(kvp.Value);
            }

            _activeViews.Clear();
            LocalPlayerTransform = null;
            ClientCanopyFader2D.LocalPlayerTransform = null;
            _localPlayerNetId = 0u;
            _wasLocalBleeding = false;

            for (int i = _activeParticles.Count - 1; i >= 0; i--)
            {
                ReturnParticleToPool(_activeParticles[i]);
            }
            _activeParticles.Clear();

            for (int i = _activePopups.Count - 1; i >= 0; i--)
            {
                ReturnPopupToPool(_activePopups[i]);
            }
            _activePopups.Clear();
        }

        public void HandleCombatEvent(in CombatEvent ev)
        {
            EnsureProceduralVfxSprites();
            Vector3 pos = new Vector3(ev.Position.X, ev.Position.Y, 0f);
            Vector2 dir = new Vector2(ev.Direction.X, ev.Direction.Y);
            if (dir.sqrMagnitude < 1e-4f) dir = Vector2.right;
            else dir.Normalize();

            switch (ev.Type)
            {
                case CombatEventType.ShotFired:
                    if (_activeViews.TryGetValue(ev.SourceNetId, out EntityViewInstance shooter))
                    {
                        TriggerShotVfx(shooter);
                    }
                    SpawnTracerStreak(pos, dir, ev.SubType);
                    if (ev.SourceNetId == _localPlayerNetId && cameraFollow != null)
                    {
                        float amp = ev.SubType == WeaponCatalog.SlotShotgun ? 0.11f :
                            (ev.SubType == WeaponCatalog.SlotHuntingRifle ? 0.13f : 0.05f);
                        cameraFollow.TriggerShake(amp, 0.08f);
                    }
                    break;

                case CombatEventType.MeleeSwing:
                    if (_activeViews.TryGetValue(ev.SourceNetId, out EntityViewInstance swinger))
                    {
                        swinger.MeleeSwingTimer = 0.22f;
                    }
                    SpawnSlashArc(pos + new Vector3(dir.x * 0.72f, dir.y * 0.72f, 0f), dir);
                    if (ev.SourceNetId == _localPlayerNetId && cameraFollow != null)
                    {
                        cameraFollow.TriggerShake(0.05f, 0.07f);
                    }
                    break;

                case CombatEventType.HitConfirm:
                    if (_activeViews.TryGetValue(ev.TargetNetId, out EntityViewInstance hitTarget))
                    {
                        hitTarget.HitFlashTimer = 0.12f;
                    }
                    SpawnBloodBurst(pos, dir, 5, new Color(0.84f, 0.12f, 0.14f, 1f));
                    if (ev.Value > 0)
                    {
                        SpawnWorldPopup(pos + new Vector3(0f, 0.55f, 0f), "-" + ev.Value, new Color(1.0f, 0.88f, 0.35f, 1f));
                    }
                    break;

                case CombatEventType.MutantAttack:
                    if (_activeViews.TryGetValue(ev.TargetNetId, out EntityViewInstance victim))
                    {
                        victim.HitFlashTimer = 0.15f;
                    }
                    SpawnBloodBurst(pos, dir, 6, new Color(0.95f, 0.10f, 0.10f, 1f));
                    if (ev.TargetNetId == _localPlayerNetId)
                    {
                        if (cameraFollow != null)
                        {
                            cameraFollow.TriggerShake(0.16f, 0.14f);
                        }
                        if (ev.Value > 0)
                        {
                            SpawnWorldPopup(pos + new Vector3(0f, 0.65f, 0f), "-" + ev.Value, new Color(1.0f, 0.30f, 0.30f, 1f));
                        }
                    }
                    break;

                case CombatEventType.EntityDied:
                    SpawnBloodBurst(pos, Vector2.up, 9, new Color(0.68f, 0.06f, 0.08f, 1f));
                    if (ev.SourceNetId == _localPlayerNetId && ev.TargetNetId != _localPlayerNetId)
                    {
                        SpawnWorldPopup(pos + new Vector3(0f, 0.78f, 0f), "KILL!", new Color(1.0f, 0.42f, 0.28f, 1f));
                    }
                    break;

                case CombatEventType.PickupCollected:
                    if (ev.SourceNetId == _localPlayerNetId || ev.TargetNetId == _localPlayerNetId)
                    {
                        string label = FormatLootPickupPopup((LootKind)ev.SubType, ev.Value);
                        SpawnWorldPopup(pos + new Vector3(0f, 0.60f, 0f), label, new Color(0.55f, 1.0f, 0.62f, 1f));
                    }
                    break;

                case CombatEventType.ItemUsed:
                    if (ev.SourceNetId == _localPlayerNetId)
                    {
                        string usedLabel = FormatItemUsedPopup(ev.SubType);
                        SpawnWorldPopup(pos + new Vector3(0f, 0.75f, 0f), usedLabel, new Color(0.52f, 0.94f, 1.0f, 1f));
                    }
                    break;
            }
        }

        public void SyncViews(ClientEcsSession session, float renderTime, float interpolationDelay, Vector2 localAimOverride, float dt)
        {
            if (session == null || !session.HasWelcome)
            {
                return;
            }

            EnsureContainer();
            EnsurePools();
            EnsureProceduralVfxSprites();

            _localPlayerNetId = session.LocalPlayerNetId;
            IReadOnlyList<uint> activeNetIds = session.ActiveNetIds;

            bool isBleedingNow = session.LocalVitals.RunState == SurvivorRunState.Alive &&
                                 (session.LocalVitals.StatusFlags & SurvivorStatusFlags.Bleeding) != 0;
            if (isBleedingNow && !_wasLocalBleeding && LocalPlayerTransform != null)
            {
                SpawnWorldPopup(
                    LocalPlayerTransform.position + new Vector3(0f, 0.95f, 0f),
                    "BLEEDING!",
                    new Color(1.0f, 0.22f, 0.22f, 1f));
            }
            _wasLocalBleeding = isBleedingNow;

            _staleScratch.Clear();
            foreach (KeyValuePair<uint, EntityViewInstance> kvp in _activeViews)
            {
                if (!ContainsNetId(activeNetIds, kvp.Key))
                {
                    _staleScratch.Add(kvp.Key);
                }
            }

            for (int i = 0; i < _staleScratch.Count; i++)
            {
                uint staleId = _staleScratch[i];
                if (_activeViews.TryGetValue(staleId, out EntityViewInstance staleView))
                {
                    if (staleView.IsLocalPlayer)
                    {
                        LocalPlayerTransform = null;
                        ClientCanopyFader2D.LocalPlayerTransform = null;
                    }

                    ReturnToPool(staleView);
                    _activeViews.Remove(staleId);
                }
            }

            bool localSprinting = (session.LocalVitals.StatusFlags & SurvivorStatusFlags.Sprinting) != 0;
            bool localStealth = (session.LocalVitals.StatusFlags & SurvivorStatusFlags.Stealth) != 0;
            for (int i = 0; i < activeNetIds.Count; i++)
            {
                uint netId = activeNetIds[i];
                if (!session.TryGetInterpolatedEntity(netId, renderTime, interpolationDelay, out InterpolatedEntityView state))
                {
                    continue;
                }

                if (!_activeViews.TryGetValue(netId, out EntityViewInstance view))
                {
                    view = AcquireFromPool(state.Kind, state.NetId, state.SubType);
                    _activeViews[netId] = view;
                }
                else if (view.Kind != state.Kind)
                {
                    ReturnToPool(view);
                    view = AcquireFromPool(state.Kind, state.NetId, state.SubType);
                    _activeViews[netId] = view;
                }

                view.SubType = state.SubType;
                view.IsLocalPlayer = state.IsLocalPlayer;

                if (state.IsLocalPlayer)
                {
                    LocalPlayerTransform = view.Root.transform;
                    ClientCanopyFader2D.LocalPlayerTransform = LocalPlayerTransform;
                }

                bool entitySprinting = state.IsLocalPlayer
                    ? localSprinting
                    : (state.Velocity.SqrMagnitude > 27.0f);
                bool entityStealth = state.IsLocalPlayer
                    ? localStealth
                    : ((state.Flags & EntitySnapshotFlags.IsStealth) != 0);
                UpdateView(view, in state, localAimOverride, entitySprinting, entityStealth, dt);
            }

            UpdateVfx(dt);
        }

        private void UpdateView(EntityViewInstance view, in InterpolatedEntityView state, Vector2 localAimOverride, bool isSprinting, bool isStealth, float dt)
        {
            if ((state.Flags & EntitySnapshotFlags.HitFlash) != 0 && view.HitFlashTimer <= 0f)
            {
                view.HitFlashTimer = 0.12f;
            }

            if (view.HitFlashTimer > 0f)
            {
                view.HitFlashTimer = Mathf.Max(0f, view.HitFlashTimer - dt);
            }

            if (view.MeleeSwingTimer > 0f)
            {
                view.MeleeSwingTimer = Mathf.Max(0f, view.MeleeSwingTimer - dt);
            }

            switch (state.Kind)
            {
                case EntityKind.Player:
                    UpdatePlayerView(view, in state, localAimOverride, isSprinting, isStealth, dt);
                    break;
                case EntityKind.Mutant:
                    UpdateMutantView(view, in state, dt);
                    break;
                case EntityKind.Projectile:
                    UpdateProjectileView(view, in state);
                    break;
                case EntityKind.Loot:
                    UpdateLootView(view, in state);
                    break;
            }
        }

        private void UpdatePlayerView(EntityViewInstance view, in InterpolatedEntityView state, Vector2 localAimOverride, bool isSprinting, bool isStealth, float dt)
        {
            bool isDead = (state.Flags & EntitySnapshotFlags.IsDead) != 0;
            bool crouching = !isDead && isStealth;
            view.MainRenderer.enabled = true;

            Vector2 aimDir = state.IsLocalPlayer && localAimOverride.sqrMagnitude > 0.001f
                ? localAimOverride.normalized
                : new Vector2(Mathf.Cos(state.AimRad), Mathf.Sin(state.AimRad));

            bool isMoving = !isDead && ((state.Flags & EntitySnapshotFlags.IsMoving) != 0 || state.Velocity.SqrMagnitude > 0.04f);

            AimSector aimSector = ResolveAimSector(aimDir, out bool sectorFlipX);
            Sprite[] activeFrames = GetSurvivorFrames(state.WeaponSlot, aimSector, isMoving && isSprinting && !crouching, out bool usingSprintSheet);
            if (usingSprintSheet != view.WasSprintingAnim || state.WeaponSlot != view.LastAnimWeaponSlot || aimSector != view.LastAimSector)
            {
                view.WasSprintingAnim = usingSprintSheet;
                view.LastAnimWeaponSlot = state.WeaponSlot;
                view.LastAimSector = aimSector;
                view.AnimTimer = 0f;
            }

            Sprite chosenSprite = null;
            if (HasValidSprites(activeFrames))
            {
                float fps = crouching
                    ? (walkAnimationFps * 0.65f)
                    : (usingSprintSheet || isSprinting ? sprintAnimationFps : walkAnimationFps);
                if (activeFrames.Length >= 4 && activeFrames[3] != null)
                {
                    chosenSprite = StepSpriteCycle(view, activeFrames, isMoving, fps, dt);
                }
                else if (activeFrames.Length >= 3)
                {
                    if (isMoving)
                    {
                        view.AnimTimer += dt * fps;
                        if (view.AnimTimer >= 1f)
                        {
                            view.AnimTimer -= 1f;
                            view.AnimStep = (view.AnimStep + 1) % Legacy3FrameCycle.Length;
                        }
                        chosenSprite = activeFrames[Legacy3FrameCycle[view.AnimStep]];
                    }
                    else
                    {
                        view.AnimTimer = 0f;
                        view.AnimStep = 0;
                        chosenSprite = activeFrames[0];
                    }
                }
                else
                {
                    chosenSprite = activeFrames[0];
                }
            }

            if (chosenSprite != null)
            {
                view.MainRenderer.sprite = chosenSprite;
            }

            bool bottomPivoted = chosenSprite != null && chosenSprite.rect.height > 0f && (chosenSprite.pivot.y / chosenSprite.rect.height) < 0.20f;
            float yDrawOffset = bottomPivoted ? -0.36f : 0f;

            Vector2 bodyKick = Vector2.zero;
            if (state.WeaponSlot == PlayerInputState.WeaponSlotMelee && view.MeleeSwingTimer > 0f)
            {
                float lunge = Mathf.Sin((1f - Mathf.Clamp01(view.MeleeSwingTimer / 0.22f)) * Mathf.PI) * 0.14f;
                bodyKick = aimDir * lunge;
            }
            else if (view.RecoilOffset > 0.001f)
            {
                bodyKick = -aimDir * (view.RecoilOffset * 0.35f);
            }

            view.Root.transform.position = new Vector3(state.Position.X + bodyKick.x, state.Position.Y + yDrawOffset + bodyKick.y, 0f);
            float scaleX = crouching ? (playerScale * 1.04f) : playerScale;
            float scaleY = crouching ? (playerScale * 0.84f) : playerScale;
            view.Root.transform.localScale = new Vector3(scaleX, scaleY, 1f);

            view.MainRenderer.flipX = sectorFlipX;

            Color tint = state.IsLocalPlayer
                ? Color.white
                : RemoteSurvivorTints[state.NetId % (uint)RemoteSurvivorTints.Length];
            Color baseColor = isDead
                ? new Color(0.45f, 0.45f, 0.45f, 0.45f)
                : (crouching ? new Color(tint.r * 0.82f, tint.g * 0.87f, tint.b * 0.92f, 0.86f) : tint);
            view.MainRenderer.color = view.HitFlashTimer > 0f ? new Color(1f, 0.35f, 0.35f, baseColor.a) : baseColor;

            if (view.YSort != null)
            {
                view.YSort.pivotOffsetY = bottomPivoted ? 0f : -0.36f;
                view.YSort.UpdateSortOrder();
            }

            if (view.ShadowRenderer != null)
            {
                view.ShadowRenderer.enabled = !isDead && shadowSprite != null;
                view.ShadowRenderer.sprite = shadowSprite;
                view.ShadowRenderer.transform.localPosition = new Vector3(0f, bottomPivoted ? 0.02f : -0.36f, 0f);
                view.ShadowRenderer.transform.localScale = new Vector3(playerShadowScale, playerShadowScale, 1f);
            }

            if (view.MuzzleFlashTimer > 0f)
            {
                view.MuzzleFlashTimer -= dt;
                if (view.MuzzleFlashTimer <= 0f && view.MuzzleFlashRenderer != null)
                {
                    view.MuzzleFlashRenderer.enabled = false;
                }
            }

            view.RecoilOffset = Mathf.MoveTowards(view.RecoilOffset, 0f, dt * 0.9f);
            UpdatePlayerWeaponVisual(view, state.WeaponSlot, aimDir, isDead, bottomPivoted);

            if (view.NameLabel != null)
            {
                string displayName = string.IsNullOrEmpty(state.Label)
                    ? (state.IsLocalPlayer ? "You" : "Survivor #" + state.NetId)
                    : state.Label;

                if (view.NameLabel.text != displayName)
                {
                    view.NameLabel.text = displayName;
                }

                view.NameLabel.transform.localPosition = new Vector3(0f, bottomPivoted ? (crouching ? 0.96f : 1.08f) : 0.68f, 0f);
                view.NameLabel.color = state.IsLocalPlayer
                    ? (crouching ? new Color(0.46f, 0.86f, 0.90f, 0.88f) : new Color(0.58f, 1.0f, 0.66f, 0.94f))
                    : (crouching ? new Color(0.84f, 0.86f, 0.82f, 0.42f) : new Color(0.96f, 0.95f, 0.84f, 0.92f));
                view.NameLabel.sortingOrder = Mathf.Min(30500, view.MainRenderer.sortingOrder + 5);
            }
        }

        private void UpdatePlayerWeaponVisual(
            EntityViewInstance view,
            sbyte weaponSlot,
            Vector2 aimDir,
            bool isDead,
            bool bottomPivoted)
        {
            if (view.MuzzleFlashRenderer == null)
            {
                return;
            }

            if (isDead || weaponSlot == PlayerInputState.WeaponSlotMelee || view.MuzzleFlashTimer <= 0f)
            {
                view.MuzzleFlashRenderer.enabled = false;
                return;
            }

            float parentScale = Mathf.Max(0.1f, playerScale);
            float muzzleReach = weaponSlot == WeaponCatalog.SlotHuntingRifle ? 0.48f :
                (weaponSlot == WeaponCatalog.SlotPistol ? 0.34f : 0.42f);
            float shoulderY = bottomPivoted ? 0.44f : 0.05f;
            float aimAngle = Mathf.Atan2(aimDir.y, aimDir.x) * Mathf.Rad2Deg;

            if (view.WeaponHolder != null)
            {
                view.WeaponHolder.localPosition = new Vector3(
                    (aimDir.x * muzzleReach) / parentScale,
                    (shoulderY + (aimDir.y * muzzleReach)) / parentScale,
                    0f);
                view.WeaponHolder.rotation = Quaternion.Euler(0f, 0f, aimAngle);
                view.WeaponHolder.localScale = new Vector3(1f / parentScale, 1f / parentScale, 1f);
            }

            view.MuzzleFlashRenderer.transform.localPosition = Vector3.zero;
            view.MuzzleFlashRenderer.transform.localScale = new Vector3(0.36f, 0.36f, 1f);
            view.MuzzleFlashRenderer.sortingOrder = aimDir.y > 0.55f
                ? (view.MainRenderer.sortingOrder - 1)
                : (view.MainRenderer.sortingOrder + 2);
        }

        private static AimSector ResolveAimSector(Vector2 aimDir, out bool flipX)
        {
            if (aimDir.sqrMagnitude < 1e-4f)
            {
                flipX = false;
                return AimSector.Right;
            }

            float deg = Mathf.Atan2(aimDir.y, aimDir.x) * Mathf.Rad2Deg;
            if (deg >= -22.5f && deg < 22.5f) { flipX = false; return AimSector.Right; }
            if (deg >= 22.5f && deg < 67.5f) { flipX = false; return AimSector.UpRight; }
            if (deg >= 67.5f && deg < 112.5f) { flipX = false; return AimSector.Up; }
            if (deg >= 112.5f && deg < 157.5f) { flipX = true; return AimSector.UpLeft; }
            if (deg >= 157.5f || deg < -157.5f) { flipX = true; return AimSector.Left; }
            if (deg >= -157.5f && deg < -112.5f) { flipX = true; return AimSector.DownLeft; }
            if (deg >= -112.5f && deg < -67.5f) { flipX = false; return AimSector.Down; }
            flipX = false;
            return AimSector.DownRight;
        }

        private WeaponDirectionalSprites GetWeaponDirectionalSet(sbyte weaponSlot)
        {
            switch ((int)weaponSlot)
            {
                case PlayerInputState.WeaponSlotMelee: return survivorHatchet;
                case WeaponCatalog.SlotPistol: return survivorPistol;
                case WeaponCatalog.SlotShotgun: return survivorShotgun;
                case WeaponCatalog.SlotRifle: return survivorRifle;
                case WeaponCatalog.SlotHuntingRifle: return survivorSniper;
                default: return null;
            }
        }

        private Sprite[] GetSurvivorFrames(sbyte weaponSlot, AimSector sector, bool sprinting, out bool usingSprintSheet)
        {
            WeaponDirectionalSprites set = GetWeaponDirectionalSet(weaponSlot);
            usingSprintSheet = false;

            if (set != null)
            {
                switch (sector)
                {
                    case AimSector.Up:
                        if (HasValidSprites(set.up)) return set.up;
                        break;
                    case AimSector.UpRight:
                    case AimSector.UpLeft:
                        if (HasValidSprites(set.upRight)) return set.upRight;
                        break;
                    case AimSector.DownRight:
                    case AimSector.DownLeft:
                        if (HasValidSprites(set.downRight)) return set.downRight;
                        break;
                    case AimSector.Down:
                        if (HasValidSprites(set.down)) return set.down;
                        break;
                    case AimSector.Right:
                    case AimSector.Left:
                    default:
                        if (sprinting && HasValidSprites(set.runRight))
                        {
                            usingSprintSheet = true;
                            return set.runRight;
                        }
                        if (HasValidSprites(set.walkRight)) return set.walkRight;
                        break;
                }

                if (sprinting && HasValidSprites(set.runRight))
                {
                    usingSprintSheet = true;
                    return set.runRight;
                }
                if (HasValidSprites(set.walkRight)) return set.walkRight;
            }

            if (sprinting && HasValidSprites(survivorRunSprites))
            {
                usingSprintSheet = true;
                return survivorRunSprites;
            }
            return survivorWalkSprites;
        }

        private void UpdateMutantView(EntityViewInstance view, in InterpolatedEntityView state, float dt)
        {
            bool isDead = (state.Flags & EntitySnapshotFlags.IsDead) != 0;
            view.MainRenderer.enabled = !isDead;
            if (view.ShadowRenderer != null)
            {
                view.ShadowRenderer.enabled = !isDead && shadowSprite != null;
            }
            if (view.RadGlowRenderer != null)
            {
                view.RadGlowRenderer.enabled = false;
            }

            if (isDead)
            {
                return;
            }

            MutantKind kind = (MutantKind)state.SubType;
            bool isMoving = (state.Flags & EntitySnapshotFlags.IsMoving) != 0 || state.Velocity.SqrMagnitude > 0.04f;

            Sprite[] frames;
            float scale;
            float fps;
            Color baseTint = Color.white;
            bool showRadGlow = false;

            switch (kind)
            {
                case MutantKind.Runner:
                    frames = HasValidSprites(runnerWalkSprites) ? runnerWalkSprites : walkerWalkSprites;
                    scale = runnerScale;
                    fps = runnerAnimationFps;
                    break;

                case MutantKind.MilitaryZombie:
                    frames = HasValidSprites(militaryZombieWalkSprites) ? militaryZombieWalkSprites : walkerWalkSprites;
                    scale = militaryZombieScale;
                    fps = 9.0f;
                    break;

                case MutantKind.IrradiatedBrute:
                    frames = HasValidSprites(irradiatedBruteWalkSprites) ? irradiatedBruteWalkSprites : walkerWalkSprites;
                    scale = irradiatedBruteScale;
                    fps = 8.0f;
                    showRadGlow = true;
                    break;

                case MutantKind.Walker:
                default:
                    frames = walkerWalkSprites;
                    scale = walkerScale;
                    fps = 9.0f;
                    break;
            }

            Sprite chosenSprite = HasValidSprites(frames) ? StepSpriteCycle(view, frames, isMoving, fps, dt) : null;
            if (chosenSprite != null)
            {
                view.MainRenderer.sprite = chosenSprite;
            }

            bool bottomPivoted = chosenSprite != null && chosenSprite.rect.height > 0f && (chosenSprite.pivot.y / chosenSprite.rect.height) < 0.20f;
            float yDrawOffset = bottomPivoted ? -0.36f : 0f;

            view.Root.transform.position = new Vector3(state.Position.X, state.Position.Y + yDrawOffset, 0f);
            view.Root.transform.localScale = new Vector3(scale, scale, 1f);

            if (state.Velocity.X < -0.05f) view.MainRenderer.flipX = true;
            else if (state.Velocity.X > 0.05f) view.MainRenderer.flipX = false;
            else view.MainRenderer.flipX = (state.Flags & EntitySnapshotFlags.FlipX) != 0;

            view.MainRenderer.color = view.HitFlashTimer > 0f ? new Color(1f, 0.32f, 0.32f, 1f) : baseTint;

            if (view.YSort != null)
            {
                view.YSort.pivotOffsetY = bottomPivoted ? 0f : -0.36f;
                view.YSort.UpdateSortOrder();
            }

            if (view.ShadowRenderer != null)
            {
                view.ShadowRenderer.sprite = shadowSprite;
                view.ShadowRenderer.transform.localPosition = new Vector3(0f, bottomPivoted ? 0.02f : -0.34f, 0f);
                view.ShadowRenderer.transform.localScale = new Vector3(0.55f, 0.55f, 1f);
            }

            if (showRadGlow && view.RadGlowRenderer != null && _radGlowSprite != null)
            {
                float pulse = 0.20f + (Mathf.Sin((Time.time * 4.2f) + (state.NetId % 19u)) * 0.08f);
                view.RadGlowRenderer.sprite = _radGlowSprite;
                view.RadGlowRenderer.color = new Color(0.45f, 1.0f, 0.30f, pulse);
                view.RadGlowRenderer.transform.localPosition = new Vector3(0f, bottomPivoted ? 0.42f : 0f, 0f);
                view.RadGlowRenderer.transform.localScale = new Vector3(1.15f, 1.15f, 1f);
                view.RadGlowRenderer.sortingOrder = Mathf.Max(55, view.MainRenderer.sortingOrder - 1);
                view.RadGlowRenderer.enabled = true;
            }
        }

        private void UpdateProjectileView(EntityViewInstance view, in InterpolatedEntityView state)
        {
            view.MainRenderer.enabled = true;
            view.Root.transform.position = new Vector3(state.Position.X, state.Position.Y, 0f);
            view.Root.transform.localScale = new Vector3(0.75f, 0.75f, 1f);

            float angleDeg = state.Velocity.SqrMagnitude > 0.01f
                ? Mathf.Atan2(state.Velocity.Y, state.Velocity.X) * Mathf.Rad2Deg
                : state.AimRad * Mathf.Rad2Deg;

            view.Root.transform.rotation = Quaternion.Euler(0f, 0f, angleDeg);
            view.MainRenderer.sprite = bulletSprite != null ? bulletSprite : _pixelDotSprite;
            view.MainRenderer.color = Color.white;
            view.MainRenderer.sortingOrder = ProjectileSortingOrder;
        }

        private void UpdateLootView(EntityViewInstance view, in InterpolatedEntityView state)
        {
            bool isAvailable = (state.Flags & EntitySnapshotFlags.IsAvailable) != 0;
            view.MainRenderer.enabled = isAvailable;
            if (!isAvailable)
            {
                return;
            }

            LootKind lootKind = (LootKind)state.SubType;
            Sprite sprite;
            Color tint = Color.white;
            float scale = 0.80f;

            switch (lootKind)
            {
                case LootKind.WeaponPickup:
                    sprite = GetWeaponSprite(state.WeaponSlot);
                    if (sprite == null) sprite = pistolSprite != null ? pistolSprite : supplyCrateSprite;
                    scale = 0.68f;
                    break;

                case LootKind.Bandage:
                    sprite = bandageSprite != null ? bandageSprite : medkitSprite;
                    scale = 0.72f;
                    break;

                case LootKind.WaterBottle:
                    sprite = waterBottleSprite != null ? waterBottleSprite : rationSprite;
                    scale = 0.72f;
                    break;

                case LootKind.Medkit:
                    sprite = medkitSprite != null ? medkitSprite : supplyCrateSprite;
                    if (medkitSprite == null) tint = new Color(1.0f, 0.45f, 0.45f, 1f);
                    break;

                case LootKind.Ration:
                    sprite = rationSprite != null ? rationSprite : supplyCrateSprite;
                    if (rationSprite == null) tint = new Color(1.0f, 0.82f, 0.40f, 1f);
                    break;

                case LootKind.AntiRad:
                    sprite = antiRadSprite != null ? antiRadSprite : supplyCrateSprite;
                    if (antiRadSprite == null) tint = new Color(0.55f, 1.0f, 0.45f, 1f);
                    break;

                case LootKind.ResourceCrate:
                default:
                    sprite = supplyCrateSprite;
                    scale = 0.90f;
                    break;
            }

            float bob = Mathf.Sin((Time.time * 3.0f) + (state.NetId % 97u)) * 0.08f;
            view.Root.transform.position = new Vector3(state.Position.X, state.Position.Y + bob, 0f);
            view.Root.transform.localScale = new Vector3(scale, scale, 1f);
            view.MainRenderer.sprite = sprite;
            view.MainRenderer.color = tint;

            if (view.YSort != null)
            {
                view.YSort.pivotOffsetY = -0.25f;
                view.YSort.UpdateSortOrder();
            }
        }

        private void TriggerShotVfx(EntityViewInstance shooter)
        {
            shooter.RecoilOffset = 0.10f;
            if (shooter.MuzzleFlashRenderer != null && muzzleFlashSprite != null)
            {
                shooter.MuzzleFlashRenderer.sprite = muzzleFlashSprite;
                shooter.MuzzleFlashRenderer.enabled = true;
                shooter.MuzzleFlashTimer = 0.05f;
            }
        }

        private void SpawnBloodBurst(Vector3 pos, Vector2 biasDir, int count, Color color)
        {
            if (_pixelDotSprite == null) return;
            for (int i = 0; i < count; i++)
            {
                PixelParticleInstance p = AcquireParticle();
                float angle = Mathf.Atan2(biasDir.y, biasDir.x) + Random.Range(-1.15f, 1.15f);
                float spd = Random.Range(1.4f, 4.2f);
                p.Go.transform.position = new Vector3(pos.x, pos.y, 0f);
                p.Go.transform.rotation = Quaternion.identity;
                p.Sr.sprite = _pixelDotSprite;
                p.Sr.sortingOrder = VfxSortingOrder;
                p.Velocity = new Vector3(Mathf.Cos(angle) * spd, Mathf.Sin(angle) * spd, 0f);
                p.Age = 0f;
                p.Lifetime = Random.Range(0.20f, 0.36f);
                p.StartScale = Random.Range(0.10f, 0.17f);
                p.EndScale = 0.03f;
                p.BaseColor = color;
                p.FadeOut = true;
                p.Go.transform.localScale = Vector3.one * p.StartScale;
                p.Sr.color = color;
                p.Go.SetActive(true);
                _activeParticles.Add(p);
            }
        }

        private void SpawnSlashArc(Vector3 pos, Vector2 dir)
        {
            if (_slashArcSprite == null) return;
            PixelParticleInstance p = AcquireParticle();
            float angle = Mathf.Atan2(dir.y, dir.x) * Mathf.Rad2Deg;
            p.Go.transform.position = new Vector3(pos.x, pos.y, 0f);
            p.Go.transform.rotation = Quaternion.Euler(0f, 0f, angle);
            p.Sr.sprite = _slashArcSprite;
            p.Sr.sortingOrder = VfxSortingOrder + 10;
            p.Velocity = new Vector3(dir.x * 1.2f, dir.y * 1.2f, 0f);
            p.Age = 0f;
            p.Lifetime = 0.16f;
            p.StartScale = 1.05f;
            p.EndScale = 1.35f;
            p.BaseColor = new Color(0.95f, 0.98f, 1.0f, 0.92f);
            p.FadeOut = true;
            p.Go.transform.localScale = Vector3.one * p.StartScale;
            p.Sr.color = p.BaseColor;
            p.Go.SetActive(true);
            _activeParticles.Add(p);
        }

        private void SpawnTracerStreak(Vector3 pos, Vector2 dir, byte weaponSlot)
        {
            if (_pixelDotSprite == null) return;
            PixelParticleInstance p = AcquireParticle();
            float angle = Mathf.Atan2(dir.y, dir.x) * Mathf.Rad2Deg;
            p.Go.transform.position = new Vector3(pos.x + (dir.x * 0.55f), pos.y + (dir.y * 0.55f), 0f);
            p.Go.transform.rotation = Quaternion.Euler(0f, 0f, angle);
            p.Sr.sprite = _pixelDotSprite;
            p.Sr.sortingOrder = ProjectileSortingOrder + 5;
            float speed = weaponSlot == WeaponCatalog.SlotHuntingRifle ? 28f : 20f;
            p.Velocity = new Vector3(dir.x * speed, dir.y * speed, 0f);
            p.Age = 0f;
            p.Lifetime = 0.08f;
            p.StartScale = 1f;
            p.EndScale = 1f;
            p.BaseColor = new Color(1.0f, 0.95f, 0.60f, 0.85f);
            p.FadeOut = true;
            p.Go.transform.localScale = new Vector3(0.55f, 0.07f, 1f);
            p.Sr.color = p.BaseColor;
            p.Go.SetActive(true);
            _activeParticles.Add(p);
        }

        private void SpawnWorldPopup(Vector3 pos, string text, Color color)
        {
            if (string.IsNullOrEmpty(text)) return;
            WorldPopupInstance pop = AcquirePopup();
            pop.Go.transform.position = new Vector3(pos.x, pos.y, 0f);
            pop.Tmp.text = text;
            pop.Tmp.color = color;
            pop.Tmp.sortingOrder = PopupSortingOrder;
            pop.BaseColor = color;
            pop.Age = 0f;
            pop.Lifetime = 0.95f;
            pop.Go.SetActive(true);
            _activePopups.Add(pop);
        }

        private void UpdateVfx(float dt)
        {
            for (int i = _activeParticles.Count - 1; i >= 0; i--)
            {
                PixelParticleInstance p = _activeParticles[i];
                p.Age += dt;
                if (p.Age >= p.Lifetime)
                {
                    ReturnParticleToPool(p);
                    _activeParticles.RemoveAt(i);
                    continue;
                }

                float t = p.Age / p.Lifetime;
                p.Go.transform.position += p.Velocity * dt;
                p.Velocity *= Mathf.Exp(-6f * dt);

                if (!Mathf.Approximately(p.StartScale, p.EndScale))
                {
                    float s = Mathf.Lerp(p.StartScale, p.EndScale, t);
                    p.Go.transform.localScale = new Vector3(s, s, 1f);
                }

                if (p.FadeOut)
                {
                    Color c = p.BaseColor;
                    c.a = p.BaseColor.a * (1f - t);
                    p.Sr.color = c;
                }
            }

            for (int i = _activePopups.Count - 1; i >= 0; i--)
            {
                WorldPopupInstance pop = _activePopups[i];
                pop.Age += dt;
                if (pop.Age >= pop.Lifetime)
                {
                    ReturnPopupToPool(pop);
                    _activePopups.RemoveAt(i);
                    continue;
                }

                float t = pop.Age / pop.Lifetime;
                pop.Go.transform.position += new Vector3(0f, 0.85f * dt, 0f);
                Color c = pop.BaseColor;
                c.a = t > 0.55f ? (1f - ((t - 0.55f) / 0.45f)) : 1f;
                pop.Tmp.color = c;
            }
        }

        private PixelParticleInstance AcquireParticle()
        {
            if (_particlePool.Count > 0)
            {
                return _particlePool.Pop();
            }

            EnsureContainer();
            GameObject go = new GameObject("VfxParticle");
            go.transform.SetParent(_vfxContainer, false);
            SpriteRenderer sr = go.AddComponent<SpriteRenderer>();
            return new PixelParticleInstance { Go = go, Sr = sr };
        }

        private void ReturnParticleToPool(PixelParticleInstance p)
        {
            if (p == null || p.Go == null) return;
            p.Go.SetActive(false);
            _particlePool.Push(p);
        }

        private WorldPopupInstance AcquirePopup()
        {
            if (_popupPool.Count > 0)
            {
                return _popupPool.Pop();
            }

            EnsureContainer();
            GameObject go = new GameObject("WorldPopup");
            go.transform.SetParent(_vfxContainer, false);
            TextMeshPro tmp = go.AddComponent<TextMeshPro>();
            tmp.alignment = TextAlignmentOptions.Center;
            tmp.fontSize = 3.0f;
            tmp.fontStyle = FontStyles.Bold;
            tmp.textWrappingMode = TextWrappingModes.NoWrap;
            tmp.rectTransform.sizeDelta = new Vector2(5f, 0.8f);
            return new WorldPopupInstance { Go = go, Tmp = tmp };
        }

        private void ReturnPopupToPool(WorldPopupInstance pop)
        {
            if (pop == null || pop.Go == null) return;
            pop.Go.SetActive(false);
            _popupPool.Push(pop);
        }

        private static string FormatLootPickupPopup(LootKind kind, short value)
        {
            switch (kind)
            {
                case LootKind.Bandage: return "+1 Bandage";
                case LootKind.WaterBottle: return "+1 Water";
                case LootKind.Medkit: return "+1 Medkit";
                case LootKind.Ration: return "+1 Ration";
                case LootKind.AntiRad: return "+1 AntiRad";
                case LootKind.ResourceCrate: return "+1 Supply";
                case LootKind.WeaponPickup:
                    return WeaponCatalog.TryGet(value, out WeaponDef def) ? "+ " + def.Name : "Weapon Acquired!";
                default:
                    return "+ Loot";
            }
        }

        private static string FormatItemUsedPopup(byte quickUseSlot)
        {
            switch (quickUseSlot)
            {
                case QuickUseSlot.Bandage: return "BANDAGED!";
                case QuickUseSlot.Medkit: return "+55 HP!";
                case QuickUseSlot.Ration: return "+FOOD";
                case QuickUseSlot.Water: return "+WATER";
                case QuickUseSlot.AntiRad: return "-RAD";
                default: return "USED";
            }
        }

        private Sprite StepSpriteCycle(EntityViewInstance view, Sprite[] frames, bool isMoving, float fps, float dt)
        {
            if (isMoving)
            {
                view.AnimTimer += dt * fps;
                if (view.AnimTimer >= 1f)
                {
                    view.AnimTimer -= 1f;
                    view.AnimStep = (view.AnimStep + 1) % frames.Length;
                }

                return frames[view.AnimStep % frames.Length];
            }

            view.AnimTimer = 0f;
            view.AnimStep = 0;
            return frames[0];
        }

        private Sprite GetWeaponSprite(sbyte slot)
        {
            switch ((int)slot)
            {
                case PlayerInputState.WeaponSlotMelee:
                    return hatchetSprite;
                case WeaponCatalog.SlotPistol:
                    return pistolSprite;
                case WeaponCatalog.SlotShotgun:
                    return shotgunSprite;
                case WeaponCatalog.SlotRifle:
                    return rifleSprite;
                case WeaponCatalog.SlotHuntingRifle:
                    return sniperRifleSprite != null ? sniperRifleSprite : rifleSprite;
                default:
                    return null;
            }
        }

        private EntityViewInstance AcquireFromPool(EntityKind kind, uint netId, byte subType)
        {
            EntityViewInstance instance = null;
            if (_pools.TryGetValue(kind, out Stack<EntityViewInstance> stack) && stack.Count > 0)
            {
                instance = stack.Pop();
            }

            if (instance == null || instance.Root == null)
            {
                instance = CreateViewInstance(kind);
            }

            instance.NetId = netId;
            instance.Kind = kind;
            instance.SubType = subType;
            instance.AnimTimer = 0f;
            instance.AnimStep = 0;
            instance.HitFlashTimer = 0f;
            instance.MuzzleFlashTimer = 0f;
            instance.MeleeSwingTimer = 0f;
            instance.RecoilOffset = 0f;
            instance.IsLocalPlayer = false;
            instance.Root.name = kind + "_" + netId;
            instance.Root.transform.rotation = Quaternion.identity;
            instance.MainRenderer.enabled = true;
            instance.MainRenderer.color = Color.white;
            if (instance.MuzzleFlashRenderer != null)
            {
                instance.MuzzleFlashRenderer.enabled = false;
            }
            if (instance.RadGlowRenderer != null)
            {
                instance.RadGlowRenderer.enabled = false;
            }

            instance.Root.SetActive(true);
            return instance;
        }

        private void ReturnToPool(EntityViewInstance view)
        {
            if (view == null || view.Root == null)
            {
                return;
            }

            view.Root.SetActive(false);
            if (_pools.TryGetValue(view.Kind, out Stack<EntityViewInstance> stack))
            {
                stack.Push(view);
            }
        }

        private EntityViewInstance CreateViewInstance(EntityKind kind)
        {
            EnsureContainer();
            GameObject root = new GameObject("View_" + kind);
            root.transform.SetParent(entitiesContainer, false);

            SpriteRenderer sr = root.AddComponent<SpriteRenderer>();
            var view = new EntityViewInstance
            {
                Kind = kind,
                Root = root,
                MainRenderer = sr
            };

            if (kind != EntityKind.Projectile)
            {
                ClientYSort2D ysort = root.AddComponent<ClientYSort2D>();
                ysort.isStatic = false;
                view.YSort = ysort;
            }

            if (kind == EntityKind.Player || kind == EntityKind.Mutant)
            {
                GameObject shadowGO = new GameObject("Shadow");
                shadowGO.transform.SetParent(root.transform, false);
                shadowGO.transform.localPosition = new Vector3(0f, -0.36f, 0f);
                shadowGO.transform.localScale = new Vector3(playerShadowScale, playerShadowScale, 1f);
                SpriteRenderer shSr = shadowGO.AddComponent<SpriteRenderer>();
                shSr.sprite = shadowSprite;
                view.ShadowRenderer = shSr;

                if (kind == EntityKind.Mutant)
                {
                    GameObject radGO = new GameObject("RadGlow");
                    radGO.transform.SetParent(root.transform, false);
                    SpriteRenderer radSr = radGO.AddComponent<SpriteRenderer>();
                    radSr.enabled = false;
                    view.RadGlowRenderer = radSr;
                }

                if (view.YSort != null)
                {
                    view.YSort.CacheRenderers();
                }
            }

            if (kind == EntityKind.Player)
            {
                GameObject weaponHolderGO = new GameObject("MuzzlePivot");
                weaponHolderGO.transform.SetParent(root.transform, false);
                view.WeaponHolder = weaponHolderGO.transform;

                GameObject flashGO = new GameObject("MuzzleFlash");
                flashGO.transform.SetParent(weaponHolderGO.transform, false);
                flashGO.transform.localPosition = Vector3.zero;
                flashGO.transform.localScale = new Vector3(0.36f, 0.36f, 1f);
                SpriteRenderer flashSr = flashGO.AddComponent<SpriteRenderer>();
                flashSr.sprite = muzzleFlashSprite;
                flashSr.enabled = false;
                view.MuzzleFlashRenderer = flashSr;

                GameObject labelGO = new GameObject("NameLabel");
                labelGO.transform.SetParent(root.transform, false);
                labelGO.transform.localPosition = new Vector3(0f, 0.95f, 0f);
                TextMeshPro tmp = labelGO.AddComponent<TextMeshPro>();
                tmp.alignment = TextAlignmentOptions.Center;
                tmp.fontSize = 2.4f;
                tmp.textWrappingMode = TextWrappingModes.NoWrap;
                tmp.rectTransform.sizeDelta = new Vector2(4f, 0.6f);
                view.NameLabel = tmp;
            }

            return view;
        }

        private void EnsureContainer()
        {
            if (entitiesContainer == null)
            {
                GameObject go = new GameObject("Networked_Entities");
                go.transform.SetParent(transform, false);
                entitiesContainer = go.transform;
            }

            if (_vfxContainer == null)
            {
                GameObject vfxGo = new GameObject("Combat_VFX");
                vfxGo.transform.SetParent(entitiesContainer, false);
                _vfxContainer = vfxGo.transform;
            }
        }

        private void EnsurePools()
        {
            if (_pools.Count > 0)
            {
                return;
            }

            _pools[EntityKind.Player] = new Stack<EntityViewInstance>(16);
            _pools[EntityKind.Mutant] = new Stack<EntityViewInstance>(64);
            _pools[EntityKind.Projectile] = new Stack<EntityViewInstance>(64);
            _pools[EntityKind.Loot] = new Stack<EntityViewInstance>(64);
        }

        private void EnsureProceduralVfxSprites()
        {
            if (_pixelDotSprite == null)
            {
                _pixelDotTex = new Texture2D(4, 4, TextureFormat.RGBA32, false)
                {
                    filterMode = FilterMode.Point,
                    wrapMode = TextureWrapMode.Clamp
                };
                Color[] px = new Color[16];
                for (int i = 0; i < px.Length; i++) px[i] = Color.white;
                _pixelDotTex.SetPixels(px);
                _pixelDotTex.Apply(false, false);
                _pixelDotSprite = Sprite.Create(_pixelDotTex, new Rect(0, 0, 4, 4), new Vector2(0.5f, 0.5f), 4f);
            }

            if (_slashArcSprite == null)
            {
                const int s = 16;
                _slashArcTex = new Texture2D(s, s, TextureFormat.RGBA32, false)
                {
                    filterMode = FilterMode.Point,
                    wrapMode = TextureWrapMode.Clamp
                };
                Color[] px = new Color[s * s];
                float c = (s - 1) * 0.5f;
                for (int y = 0; y < s; y++)
                {
                    for (int x = 0; x < s; x++)
                    {
                        float nx = (x - c) / c;
                        float ny = (y - c) / c;
                        float r = Mathf.Sqrt((nx * nx) + (ny * ny));
                        bool crescent = nx > -0.1f && r >= 0.55f && r <= 0.96f;
                        px[(y * s) + x] = crescent ? Color.white : Color.clear;
                    }
                }
                _slashArcTex.SetPixels(px);
                _slashArcTex.Apply(false, false);
                _slashArcSprite = Sprite.Create(_slashArcTex, new Rect(0, 0, s, s), new Vector2(0.5f, 0.5f), 16f);
            }

            if (_radGlowSprite == null)
            {
                const int g = 24;
                _radGlowTex = new Texture2D(g, g, TextureFormat.RGBA32, false)
                {
                    filterMode = FilterMode.Bilinear,
                    wrapMode = TextureWrapMode.Clamp
                };
                Color[] px = new Color[g * g];
                float c = (g - 1) * 0.5f;
                for (int y = 0; y < g; y++)
                {
                    for (int x = 0; x < g; x++)
                    {
                        float nx = (x - c) / c;
                        float ny = (y - c) / c;
                        float r = Mathf.Sqrt((nx * nx) + (ny * ny));
                        float a = Mathf.Clamp01(1f - Mathf.SmoothStep(0.15f, 1.0f, r));
                        px[(y * g) + x] = new Color(1f, 1f, 1f, a);
                    }
                }
                _radGlowTex.SetPixels(px);
                _radGlowTex.Apply(false, false);
                _radGlowSprite = Sprite.Create(_radGlowTex, new Rect(0, 0, g, g), new Vector2(0.5f, 0.5f), 24f);
            }
        }

        private static bool HasValidSprites(Sprite[] sprites)
        {
            return sprites != null && sprites.Length > 0 && sprites[0] != null;
        }

        private static bool ContainsNetId(IReadOnlyList<uint> list, uint target)
        {
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i] == target)
                {
                    return true;
                }
            }
            return false;
        }
    }
}
