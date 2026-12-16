using System;
using DyingHorizon.Shared.Math;

namespace DyingHorizon.Shared.World
{
    public readonly struct WorldConfig : IEquatable<WorldConfig>
    {
        public const int DefaultSeed = 2026;
        public const int DefaultChunksX = 32;
        public const int DefaultChunksY = 32;
        public const int FixedChunkSize = 16;
        public const int MinChunks = 4;
        public const int MaxChunks = 48;

        public static readonly WorldConfig Default = new WorldConfig(DefaultSeed, DefaultChunksX, DefaultChunksY, FixedChunkSize);

        public readonly int Seed;
        public readonly int ChunksX;
        public readonly int ChunksY;
        public readonly int ChunkSize;

        public WorldConfig(int seed = DefaultSeed, int chunksX = DefaultChunksX, int chunksY = DefaultChunksY, int chunkSize = FixedChunkSize)
        {
            Seed = seed;
            ChunksX = Clamp(chunksX, MinChunks, MaxChunks);
            ChunksY = Clamp(chunksY, MinChunks, MaxChunks);
            ChunkSize = chunkSize > 0 ? chunkSize : FixedChunkSize;
        }

        public int WidthTiles => ChunksX * ChunkSize;
        public int HeightTiles => ChunksY * ChunkSize;
        public int MinTileX => -(WidthTiles / 2);
        public int MinTileY => -(HeightTiles / 2);
        public int MaxTileX => MinTileX + WidthTiles;
        public int MaxTileY => MinTileY + HeightTiles;

        public bool IsTileInBounds(int tileX, int tileY)
        {
            return tileX >= MinTileX && tileX < MaxTileX && tileY >= MinTileY && tileY < MaxTileY;
        }

        public bool IsChunkInBounds(int chunkX, int chunkY)
        {
            return chunkX >= 0 && chunkX < ChunksX && chunkY >= 0 && chunkY < ChunksY;
        }

        public void WorldToTile(Vec2 worldPos, out int tileX, out int tileY)
        {
            tileX = (int)MathF.Floor(worldPos.X);
            tileY = (int)MathF.Floor(worldPos.Y);
        }

        public bool TileToChunk(int tileX, int tileY, out int chunkX, out int chunkY, out int localX, out int localY)
        {
            if (!IsTileInBounds(tileX, tileY))
            {
                chunkX = -1;
                chunkY = -1;
                localX = -1;
                localY = -1;
                return false;
            }

            int offsetX = tileX - MinTileX;
            int offsetY = tileY - MinTileY;
            chunkX = offsetX / ChunkSize;
            chunkY = offsetY / ChunkSize;
            localX = offsetX - (chunkX * ChunkSize);
            localY = offsetY - (chunkY * ChunkSize);
            return true;
        }

        public void ChunkToOriginTile(int chunkX, int chunkY, out int originTileX, out int originTileY)
        {
            originTileX = MinTileX + (chunkX * ChunkSize);
            originTileY = MinTileY + (chunkY * ChunkSize);
        }

        public bool Equals(WorldConfig other)
        {
            return Seed == other.Seed
                && ChunksX == other.ChunksX
                && ChunksY == other.ChunksY
                && ChunkSize == other.ChunkSize;
        }

        public override bool Equals(object obj) => obj is WorldConfig other && Equals(other);

        public override int GetHashCode() => HashCode.Combine(Seed, ChunksX, ChunksY, ChunkSize);

        private static int Clamp(int value, int min, int max)
        {
            if (value < min) return min;
            if (value > max) return max;
            return value;
        }
    }
}
