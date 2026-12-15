using DyingHorizon.Shared.Math;

namespace DyingHorizon.Shared.Components
{
    public enum CombatEventType : byte
    {
        None = 0,
        ShotFired = 1,
        HitConfirm = 2,
        EntityDied = 3,
        PickupCollected = 4,
        PlayerRespawned = 5,
        MutantAttack = 6,
        WeaponReloaded = 7,
        MeleeSwing = 8,
        ItemUsed = 9
    }

    public struct CombatEvent
    {
        public CombatEventType Type;
        public uint SourceNetId;
        public uint TargetNetId;
        public Vec2 Position;
        public Vec2 Direction;
        public byte SubType;
        public short Value;
    }
}
