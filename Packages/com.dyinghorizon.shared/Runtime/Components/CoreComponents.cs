using DyingHorizon.Shared.Math;

namespace DyingHorizon.Shared.Components
{
    public enum EntityKind : byte
    {
        None = 0,
        Player = 1,
        Mutant = 2,
        Projectile = 3,
        Loot = 4
    }

    public static class EntitySnapshotFlags
    {
        public const byte None = 0;
        public const byte FlipX = 1 << 0;
        public const byte IsMoving = 1 << 1;
        public const byte IsDead = 1 << 2;
        public const byte HitFlash = 1 << 3;
        public const byte IsAvailable = 1 << 4;
        public const byte IsStealth = 1 << 5;
    }

    public struct NetworkIdentity
    {
        public uint NetId;
        public EntityKind Kind;
        public byte SubType;
        public bool IsDirty;

        public NetworkIdentity(uint netId, EntityKind kind, byte subType = 0, bool isDirty = true)
        {
            NetId = netId;
            Kind = kind;
            SubType = subType;
            IsDirty = isDirty;
        }
    }

    public struct Transform2D
    {
        public Vec2 Position;
        public float RotationRad;

        public Transform2D(Vec2 position, float rotationRad = 0f)
        {
            Position = position;
            RotationRad = rotationRad;
        }
    }

    public struct Velocity2D
    {
        public Vec2 Value;

        public Velocity2D(Vec2 value)
        {
            Value = value;
        }
    }

    public struct Collider2DData
    {
        public float Radius;
        public bool IsSolid;
        public bool IsTrigger;

        public Collider2DData(float radius, bool isSolid = true, bool isTrigger = false)
        {
            Radius = radius;
            IsSolid = isSolid;
            IsTrigger = isTrigger;
        }
    }

    public struct FacingState
    {
        public Vec2 AimDirection;
        public bool FlipX;
        public bool IsMoving;

        public FacingState(Vec2 aimDirection, bool flipX = false, bool isMoving = false)
        {
            AimDirection = aimDirection;
            FlipX = flipX;
            IsMoving = isMoving;
        }
    }
}
