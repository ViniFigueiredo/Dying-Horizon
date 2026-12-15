using System;

namespace DyingHorizon.Shared.World
{
    public sealed class WorldChunk
    {
        public readonly int ChunkX;
        public readonly int ChunkY;
        public readonly int ChunkSize;
        public readonly int OriginTileX;
        public readonly int OriginTileY;
        public readonly TileData[] Tiles;
        public readonly StaticPropPlacement[] StaticProps;
        public readonly ChunkSpawnAnchor[] SpawnAnchors;

        public WorldChunk(
            int chunkX,
            int chunkY,
            int chunkSize,
            int originTileX,
            int originTileY,
            TileData[] tiles,
            StaticPropPlacement[] staticProps,
            ChunkSpawnAnchor[] spawnAnchors)
        {
            ChunkX = chunkX;
            ChunkY = chunkY;
            ChunkSize = chunkSize;
            OriginTileX = originTileX;
            OriginTileY = originTileY;
            Tiles = tiles ?? throw new ArgumentNullException(nameof(tiles));
            StaticProps = staticProps ?? Array.Empty<StaticPropPlacement>();
            SpawnAnchors = spawnAnchors ?? Array.Empty<ChunkSpawnAnchor>();
        }

        public TileData GetTile(int localX, int localY)
        {
            return Tiles[(localY * ChunkSize) + localX];
        }

        public bool IsLocalSolid(int localX, int localY)
        {
            if (localX < 0 || localX >= ChunkSize || localY < 0 || localY >= ChunkSize)
            {
                return true;
            }

            return Tiles[(localY * ChunkSize) + localX].IsSolid;
        }

        // 4-bit cardinal bitmask: N=1, E=2, S=4, W=8.
        public static byte ComputeCardinalMask(Func<int, int, bool> matchPredicate, int worldTileX, int worldTileY)
        {
            byte mask = 0;
            if (matchPredicate(worldTileX, worldTileY + 1)) mask |= 1;
            if (matchPredicate(worldTileX + 1, worldTileY)) mask |= 2;
            if (matchPredicate(worldTileX, worldTileY - 1)) mask |= 4;
            if (matchPredicate(worldTileX - 1, worldTileY)) mask |= 8;
            return mask;
        }

        // 4-bit 2-corner Wang index: BL=1, BR=2, TL=4, TR=8.
        public static byte ComputeWangCornerMask(Func<int, int, bool> matchPredicate, int worldTileX, int worldTileY)
        {
            byte mask = 0;
            if (matchPredicate(worldTileX, worldTileY)) mask |= 1;
            if (matchPredicate(worldTileX + 1, worldTileY)) mask |= 2;
            if (matchPredicate(worldTileX, worldTileY + 1)) mask |= 4;
            if (matchPredicate(worldTileX + 1, worldTileY + 1)) mask |= 8;
            return mask;
        }
    }
}
