using System;

namespace DyingHorizon.Shared.Components
{
    public readonly struct WeaponDef
    {
        public readonly byte Slot;
        public readonly string Name;
        public readonly float Damage;
        public readonly float FireRate;
        public readonly float ProjectileSpeed;
        public readonly int Pellets;
        public readonly float SpreadDeg;
        public readonly ushort MagSize;
        public readonly ushort InitialReserve;
        public readonly bool Automatic;
        public readonly float ProjectileLifetime;

        public WeaponDef(
            byte slot,
            string name,
            float damage,
            float fireRate,
            float projectileSpeed,
            int pellets,
            float spreadDeg,
            ushort magSize,
            ushort initialReserve,
            bool automatic,
            float projectileLifetime = 1.8f)
        {
            Slot = slot;
            Name = name;
            Damage = damage;
            FireRate = fireRate;
            ProjectileSpeed = projectileSpeed;
            Pellets = pellets;
            SpreadDeg = spreadDeg;
            MagSize = magSize;
            InitialReserve = initialReserve;
            Automatic = automatic;
            ProjectileLifetime = projectileLifetime;
        }

        public float CooldownSeconds => FireRate > 0f ? 1.0f / FireRate : 0.25f;
    }

    public static class WeaponCatalog
    {
        public const int Count = 4;
        public const byte SlotPistol = 0;
        public const byte SlotShotgun = 1;
        public const byte SlotRifle = 2;
        public const byte SlotHuntingRifle = 3;

        private static readonly WeaponDef[] Definitions = new WeaponDef[]
        {
            new WeaponDef(
                slot: 0,
                name: "Pistol M1911",
                damage: 25f,
                fireRate: 4.0f,
                projectileSpeed: 16f,
                pellets: 1,
                spreadDeg: 2.0f,
                magSize: 12,
                initialReserve: 48,
                automatic: false,
                projectileLifetime: 1.8f),
            new WeaponDef(
                slot: 1,
                name: "Pump Shotgun",
                damage: 18f,
                fireRate: 1.3f,
                projectileSpeed: 15f,
                pellets: 4,
                spreadDeg: 20.0f,
                magSize: 6,
                initialReserve: 24,
                automatic: false,
                projectileLifetime: 1.8f),
            new WeaponDef(
                slot: 2,
                name: "AK Assault Rifle",
                damage: 30f,
                fireRate: 8.0f,
                projectileSpeed: 20f,
                pellets: 1,
                spreadDeg: 3.5f,
                magSize: 24,
                initialReserve: 96,
                automatic: true,
                projectileLifetime: 1.8f),
            new WeaponDef(
                slot: 3,
                name: "Hunting Rifle",
                damage: 75f,
                fireRate: 0.85f,
                projectileSpeed: 28f,
                pellets: 1,
                spreadDeg: 0.6f,
                magSize: 5,
                initialReserve: 20,
                automatic: false,
                projectileLifetime: 2.2f)
        };

        public static WeaponDef Get(int slot)
        {
            if (slot < 0 || slot >= Definitions.Length)
            {
                throw new ArgumentOutOfRangeException(nameof(slot), "Invalid weapon slot: " + slot);
            }

            return Definitions[slot];
        }

        public static bool TryGet(int slot, out WeaponDef def)
        {
            if (slot >= 0 && slot < Definitions.Length)
            {
                def = Definitions[slot];
                return true;
            }

            def = default;
            return false;
        }
    }

    public struct WeaponInventory
    {
        public sbyte ActiveSlot;
        public ushort Ammo0;
        public ushort Ammo1;
        public ushort Ammo2;
        public ushort Ammo3;
        public ushort Reserve0;
        public ushort Reserve1;
        public ushort Reserve2;
        public ushort Reserve3;
        public float FireCooldown;
        public bool TriggerWasHeld;

        public static WeaponInventory CreateDefault()
        {
            WeaponDef pistol = WeaponCatalog.Get(0);
            WeaponDef shotgun = WeaponCatalog.Get(1);
            WeaponDef rifle = WeaponCatalog.Get(2);
            WeaponDef huntingRifle = WeaponCatalog.Get(3);
            return new WeaponInventory
            {
                ActiveSlot = 0,
                Ammo0 = pistol.MagSize,
                Ammo1 = shotgun.MagSize,
                Ammo2 = rifle.MagSize,
                Ammo3 = huntingRifle.MagSize,
                Reserve0 = pistol.InitialReserve,
                Reserve1 = shotgun.InitialReserve,
                Reserve2 = rifle.InitialReserve,
                Reserve3 = huntingRifle.InitialReserve,
                FireCooldown = 0f,
                TriggerWasHeld = false
            };
        }

        public ushort GetAmmo(int slot)
        {
            switch (slot)
            {
                case 0: return Ammo0;
                case 1: return Ammo1;
                case 2: return Ammo2;
                case 3: return Ammo3;
                default: return 0;
            }
        }

        public void SetAmmo(int slot, ushort value)
        {
            switch (slot)
            {
                case 0: Ammo0 = value; break;
                case 1: Ammo1 = value; break;
                case 2: Ammo2 = value; break;
                case 3: Ammo3 = value; break;
            }
        }

        public ushort GetReserve(int slot)
        {
            switch (slot)
            {
                case 0: return Reserve0;
                case 1: return Reserve1;
                case 2: return Reserve2;
                case 3: return Reserve3;
                default: return 0;
            }
        }

        public void SetReserve(int slot, ushort value)
        {
            switch (slot)
            {
                case 0: Reserve0 = value; break;
                case 1: Reserve1 = value; break;
                case 2: Reserve2 = value; break;
                case 3: Reserve3 = value; break;
            }
        }

        public void RefillWeapon(int slot)
        {
            if (!WeaponCatalog.TryGet(slot, out WeaponDef def))
            {
                return;
            }

            SetAmmo(slot, def.MagSize);
            ushort currentReserve = GetReserve(slot);
            if (currentReserve < def.InitialReserve)
            {
                SetReserve(slot, def.InitialReserve);
            }
        }
    }

    public struct ProjectileData
    {
        public uint OwnerNetId;
        public float Damage;
        public float Speed;
        public float RemainingLife;
        public byte WeaponSlot;
    }

    public struct HealthData
    {
        public float Current;
        public float Max;
        public float HitFlashTimer;

        public HealthData(float max)
        {
            Current = max;
            Max = max;
            HitFlashTimer = 0f;
        }
    }
}
