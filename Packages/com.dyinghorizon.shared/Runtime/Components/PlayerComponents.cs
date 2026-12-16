using DyingHorizon.Shared.Math;

namespace DyingHorizon.Shared.Components
{
    public static class ActionFlags
    {
        public const byte None = 0;
        public const byte Fire = 1 << 0;
        public const byte Reload = 1 << 1;
        public const byte Interact = 1 << 2;
        public const byte Respawn = 1 << 3;
        public const byte Sprint = 1 << 4;
        public const byte Stealth = 1 << 5;
    }

    public static class SurvivorStatusFlags
    {
        public const byte None = 0;
        public const byte Bleeding = 1 << 0;
        public const byte Irradiated = 1 << 1;
        public const byte Sprinting = 1 << 2;
        public const byte Stealth = 1 << 3;
    }

    public static class QuickUseSlot
    {
        public const byte None = 0;
        public const byte Bandage = 1;
        public const byte Medkit = 2;
        public const byte Ration = 3;
        public const byte Water = 4;
        public const byte AntiRad = 5;
    }

    public static class SurvivorRunState
    {
        public const byte Alive = 1;
        public const byte Dead = 2;
    }

    public struct PlayerTag
    {
        public uint SessionId;
        public byte FactionId;

        public PlayerTag(uint sessionId, byte factionId = 0)
        {
            SessionId = sessionId;
            FactionId = factionId;
        }
    }

    public struct PlayerInputState
    {
        public const sbyte WeaponSlotNoChange = -2;
        public const sbyte WeaponSlotUnarmed = -1;
        public const sbyte WeaponSlotMelee = -1;

        public uint LastInputSeq;
        public Vec2 MoveInput;
        public Vec2 AimDirection;
        public byte ActionFlags;
        public sbyte RequestedWeaponSlot;
        public byte QuickUseSlot;

        public static PlayerInputState CreateDefault()
        {
            return new PlayerInputState
            {
                LastInputSeq = 0u,
                MoveInput = Vec2.Zero,
                AimDirection = Vec2.Right,
                ActionFlags = Components.ActionFlags.None,
                RequestedWeaponSlot = WeaponSlotNoChange,
                QuickUseSlot = Components.QuickUseSlot.None
            };
        }
    }

    public struct SurvivorVitals
    {
        public float Health;
        public float MaxHealth;
        public float Hunger;
        public float Thirst;
        public float Radiation;
        public float Stamina;
        public byte StatusFlags;
        public byte RunState;
        public float RespawnTimer;
        public float HitFlashTimer;

        public bool IsAlive => RunState == SurvivorRunState.Alive && Health > 0f;
        public bool IsBleeding => (StatusFlags & SurvivorStatusFlags.Bleeding) != 0;
        public bool IsIrradiated => (StatusFlags & SurvivorStatusFlags.Irradiated) != 0;
        public bool IsSprinting => (StatusFlags & SurvivorStatusFlags.Sprinting) != 0;
        public bool IsStealth => (StatusFlags & SurvivorStatusFlags.Stealth) != 0;

        public static SurvivorVitals CreateDefault()
        {
            return new SurvivorVitals
            {
                Health = 100f,
                MaxHealth = 100f,
                Hunger = 100f,
                Thirst = 100f,
                Radiation = 0f,
                Stamina = 100f,
                StatusFlags = SurvivorStatusFlags.None,
                RunState = SurvivorRunState.Alive,
                RespawnTimer = 0f,
                HitFlashTimer = 0f
            };
        }
    }

    public struct SurvivorInventory
    {
        public const byte MaxCarryPerItem = 5;

        public int ResourcesCollected;
        public int TargetResources;
        public int Kills;
        public ushort UnlockedWeaponsMask;
        public byte Bandages;
        public byte Medkits;
        public byte Rations;
        public byte WaterBottles;
        public byte AntiRads;

        public static SurvivorInventory CreateDefault()
        {
            return new SurvivorInventory
            {
                ResourcesCollected = 0,
                TargetResources = 5,
                Kills = 0,
                UnlockedWeaponsMask = 1, // Slot 0 (Pistol M1911) unlocked by default; Hatchet melee (-1) always available
                Bandages = 2,
                Medkits = 1,
                Rations = 2,
                WaterBottles = 2,
                AntiRads = 1
            };
        }

        public bool HasWeapon(int slot)
        {
            if (slot < 0 || slot >= WeaponCatalog.Count)
            {
                return false;
            }

            return (UnlockedWeaponsMask & (1 << slot)) != 0;
        }

        public void UnlockWeapon(int slot)
        {
            if (slot >= 0 && slot < WeaponCatalog.Count)
            {
                UnlockedWeaponsMask |= (ushort)(1 << slot);
            }
        }

        public void EnsureStarterKit()
        {
            if (Bandages < 1) Bandages = 1;
            if (Rations < 1) Rations = 1;
            if (WaterBottles < 1) WaterBottles = 1;
        }
    }
}
