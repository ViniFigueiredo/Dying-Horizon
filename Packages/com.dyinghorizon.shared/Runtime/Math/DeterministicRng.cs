using System;

namespace DyingHorizon.Shared.Math
{
    // SplitMix64 seeding into Xoshiro128** so server and client produce identical streams.
    public sealed class DeterministicRng
    {
        private uint _s0;
        private uint _s1;
        private uint _s2;
        private uint _s3;

        public DeterministicRng(int seed)
            : this((ulong)(uint)seed)
        {
        }

        public DeterministicRng(ulong seed)
        {
            Reset(seed);
        }

        public void Reset(ulong seed)
        {
            ulong state = seed;
            ulong a = SplitMix64(ref state);
            ulong b = SplitMix64(ref state);

            _s0 = (uint)a;
            _s1 = (uint)(a >> 32);
            _s2 = (uint)b;
            _s3 = (uint)(b >> 32);

            if ((_s0 | _s1 | _s2 | _s3) == 0u)
            {
                _s0 = 0x9E3779B9u;
                _s1 = 0x85EBCA6Bu;
                _s2 = 0xC2B2AE35u;
                _s3 = 0x27D4EB2Fu;
            }
        }

        public static ulong SplitMix64(ref ulong state)
        {
            ulong z = (state += 0x9E3779B97F4A7C15UL);
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            return z ^ (z >> 31);
        }

        public static ulong HashCoords(int worldSeed, int x, int y, uint salt = 0u)
        {
            ulong h = (ulong)(uint)worldSeed;
            h = SplitMix64(ref h) ^ ((ulong)(uint)x * 0x9E3779B97F4A7C15UL);
            h = SplitMix64(ref h) ^ ((ulong)(uint)y * 0xBF58476D1CE4E5B9UL);
            h = SplitMix64(ref h) ^ ((ulong)salt * 0x94D049BB133111EBUL);
            return SplitMix64(ref h);
        }

        public static DeterministicRng CreateForChunk(int worldSeed, int chunkX, int chunkY, uint salt = 0u)
        {
            return new DeterministicRng(HashCoords(worldSeed, chunkX, chunkY, salt));
        }

        private static uint RotL(uint x, int k)
        {
            return (x << k) | (x >> (32 - k));
        }

        public uint NextUInt()
        {
            uint result = RotL(_s1 * 5u, 7) * 9u;
            uint t = _s1 << 9;

            _s2 ^= _s0;
            _s3 ^= _s1;
            _s1 ^= _s2;
            _s0 ^= _s3;

            _s2 ^= t;
            _s3 = RotL(_s3, 11);

            return result;
        }

        public int NextInt(int maxExclusive)
        {
            if (maxExclusive <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(maxExclusive), "maxExclusive must be positive.");
            }

            return (int)(NextUInt() % (uint)maxExclusive);
        }

        public int NextInt(int minInclusive, int maxExclusive)
        {
            if (maxExclusive <= minInclusive)
            {
                throw new ArgumentOutOfRangeException(nameof(maxExclusive), "maxExclusive must be greater than minInclusive.");
            }

            ulong range = (ulong)((long)maxExclusive - minInclusive);
            return (int)(minInclusive + (long)(NextUInt() % range));
        }

        public float NextFloat()
        {
            // Top 24 bits divided by 2^24 gives a uniform float in [0, 1).
            return (NextUInt() >> 8) * (1.0f / 16777216.0f);
        }

        public float NextRange(float min, float max)
        {
            return min + (NextFloat() * (max - min));
        }

        public bool NextBool(float probability = 0.5f)
        {
            return NextFloat() < probability;
        }

        public Vec2 NextUnitCircle()
        {
            float angle = NextFloat() * (MathF.PI * 2.0f);
            return Vec2.FromAngle(angle);
        }
    }
}
