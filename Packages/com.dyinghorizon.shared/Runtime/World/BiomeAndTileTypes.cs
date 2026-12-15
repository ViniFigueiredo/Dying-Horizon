using System;
using DyingHorizon.Shared.Components;
using DyingHorizon.Shared.Math;

namespace DyingHorizon.Shared.World
{
    public enum BiomeType : byte
    {
        DeepOcean = 0,
        ShallowCoast = 1,
        CoastalBeach = 2,
        CoastalGrass = 3,
        UrbanRuins = 4,
        IndustrialWasteland = 5,
        RadiationZone = 6
    }

    public enum TileType : byte
    {
        Ocean = 0,
        ShallowWater = 1,
        Sand = 2,
        CoastalGrass = 3,
        DirtRoad = 4,
        RuinsFloor = 5,
        IndustrialFloor = 6,
        RadiationGround = 7,
        AsphaltRoad = 8
    }

    public static class TileFlags
    {
        public const byte None = 0;
        public const byte Solid = 1 << 0;
        public const byte HasFoam = 1 << 1;
        public const byte IsRoad = 1 << 2;
        public const byte IsIrradiated = 1 << 3;
        public const byte HasStaticProp = 1 << 4;
    }

    public readonly struct TileData : IEquatable<TileData>
    {
        public readonly BiomeType Biome;
        public readonly TileType Tile;
        public readonly byte Flags;
        public readonly byte RadiationByte;

        public TileData(BiomeType biome, TileType tile, byte flags, byte radiationByte = 0)
        {
            Biome = biome;
            Tile = tile;
            Flags = flags;
            RadiationByte = radiationByte;
        }

        public bool IsSolid => (Flags & TileFlags.Solid) != 0;
        public bool HasFoam => (Flags & TileFlags.HasFoam) != 0;
        public bool IsRoad => (Flags & TileFlags.IsRoad) != 0;
        public bool IsIrradiated => (Flags & TileFlags.IsIrradiated) != 0;
        public float RadiationPerSecond => RadiationByte * 0.1f;

        public bool Equals(TileData other)
        {
            return Biome == other.Biome
                && Tile == other.Tile
                && Flags == other.Flags
                && RadiationByte == other.RadiationByte;
        }

        public override bool Equals(object obj) => obj is TileData other && Equals(other);

        public override int GetHashCode() => HashCode.Combine((byte)Biome, (byte)Tile, Flags, RadiationByte);

        public static bool operator ==(TileData a, TileData b) => a.Equals(b);
        public static bool operator !=(TileData a, TileData b) => !a.Equals(b);
    }

    public enum PropKind : byte
    {
        SeaRock = 0,
        CoastalRock = 1,
        Driftwood = 2,
        WreckedBoat = 3,
        ShelterCampfire = 4,
        CoastalPalm = 5,
        CoastalPine = 6,
        DeadTree = 7,
        AbandonedShack = 8,
        RustedCar = 9,
        RustedBarrel = 10,
        SpikeTrap = 11,
        CraterDebris = 12,
        MilitaryTent = 13,
        AbandonedHouse = 14,
        SandbagBarricade = 15,
        WreckedCar = 16,
        ShippingContainer = 17,
        MilitaryCrate = 18,
        RadiationBarrel = 19
    }

    public readonly struct StaticPropPlacement : IEquatable<StaticPropPlacement>
    {
        public readonly PropKind Kind;
        public readonly Vec2 Position;
        public readonly Vec2 ColliderHalfExtents;
        public readonly Vec2 ColliderOffset;
        public readonly bool IsSolid;
        public readonly bool HasCanopy;

        public StaticPropPlacement(
            PropKind kind,
            Vec2 position,
            Vec2 colliderHalfExtents,
            Vec2 colliderOffset,
            bool isSolid,
            bool hasCanopy)
        {
            Kind = kind;
            Position = position;
            ColliderHalfExtents = colliderHalfExtents;
            ColliderOffset = colliderOffset;
            IsSolid = isSolid;
            HasCanopy = hasCanopy;
        }

        public Vec2 ColliderCenter => Position + ColliderOffset;

        public bool Equals(StaticPropPlacement other)
        {
            return Kind == other.Kind
                && Position == other.Position
                && ColliderHalfExtents == other.ColliderHalfExtents
                && ColliderOffset == other.ColliderOffset
                && IsSolid == other.IsSolid
                && HasCanopy == other.HasCanopy;
        }

        public override bool Equals(object obj) => obj is StaticPropPlacement other && Equals(other);

        public override int GetHashCode()
        {
            return HashCode.Combine((byte)Kind, Position, ColliderHalfExtents, ColliderOffset, IsSolid, HasCanopy);
        }
    }

    public readonly struct ChunkSpawnAnchor : IEquatable<ChunkSpawnAnchor>
    {
        public readonly EntityKind Kind;
        public readonly byte SubType;
        public readonly Vec2 Position;
        public readonly byte ExtraSubType;

        public ChunkSpawnAnchor(EntityKind kind, byte subType, Vec2 position, byte extraSubType = 0)
        {
            Kind = kind;
            SubType = subType;
            Position = position;
            ExtraSubType = extraSubType;
        }

        public bool Equals(ChunkSpawnAnchor other)
        {
            return Kind == other.Kind
                && SubType == other.SubType
                && Position == other.Position
                && ExtraSubType == other.ExtraSubType;
        }

        public override bool Equals(object obj) => obj is ChunkSpawnAnchor other && Equals(other);

        public override int GetHashCode() => HashCode.Combine((byte)Kind, SubType, Position, ExtraSubType);
    }
}
