using System;

namespace DyingHorizon.Shared.Math
{
    // 2D Perlin gradient noise and FBM seeded via SplitMix64.
    public sealed class FastNoise2D
    {
        private readonly byte[] _perm = new byte[512];

        private static readonly float[] GradX = new float[]
        {
            1f, -1f, 1f, -1f, 1f, -1f, 0f, 0f
        };

        private static readonly float[] GradY = new float[]
        {
            1f, 1f, -1f, -1f, 0f, 0f, 1f, -1f
        };

        public FastNoise2D(int seed)
        {
            byte[] p = new byte[256];
            for (int i = 0; i < 256; i++)
            {
                p[i] = (byte)i;
            }

            ulong state = (ulong)(uint)seed ^ 0xA5A5A5A55A5A5A5AUL;
            for (int i = 255; i > 0; i--)
            {
                ulong r = DeterministicRng.SplitMix64(ref state);
                int j = (int)(r % (ulong)(i + 1));
                byte tmp = p[i];
                p[i] = p[j];
                p[j] = tmp;
            }

            for (int i = 0; i < 512; i++)
            {
                _perm[i] = p[i & 255];
            }
        }

        private static float Fade(float t)
        {
            return t * t * t * ((t * ((t * 6f) - 15f)) + 10f);
        }

        private static float Lerp(float a, float b, float t)
        {
            return a + (t * (b - a));
        }

        private static float Grad(int hash, float x, float y)
        {
            int h = hash & 7;
            return (GradX[h] * x) + (GradY[h] * y);
        }

        // Returns 2D Perlin noise in [-1, 1].
        public float Noise(float x, float y)
        {
            int xi = (int)MathF.Floor(x);
            int yi = (int)MathF.Floor(y);

            float xf = x - xi;
            float yf = y - yi;

            int X = xi & 255;
            int Y = yi & 255;

            float u = Fade(xf);
            float v = Fade(yf);

            int aa = _perm[_perm[X] + Y];
            int ab = _perm[_perm[X] + Y + 1];
            int ba = _perm[_perm[X + 1] + Y];
            int bb = _perm[_perm[X + 1] + Y + 1];

            float x1 = Lerp(Grad(aa, xf, yf), Grad(ba, xf - 1f, yf), u);
            float x2 = Lerp(Grad(ab, xf, yf - 1f), Grad(bb, xf - 1f, yf - 1f), u);

            float val = Lerp(x1, x2, v);
            if (val < -1f) return -1f;
            if (val > 1f) return 1f;
            return val;
        }

        public float Perlin01(float x, float y)
        {
            return (Noise(x, y) * 0.5f) + 0.5f;
        }

        // Returns multi-octave FBM in [-1, 1].
        public float Fbm(float x, float y, int octaves, float lacunarity = 2.0f, float gain = 0.5f)
        {
            if (octaves <= 0)
            {
                return 0f;
            }

            float sum = 0f;
            float amplitude = 1f;
            float frequency = 1f;
            float norm = 0f;

            for (int i = 0; i < octaves; i++)
            {
                sum += Noise(x * frequency, y * frequency) * amplitude;
                norm += amplitude;
                amplitude *= gain;
                frequency *= lacunarity;
            }

            return norm > 0f ? sum / norm : 0f;
        }

        public float Fbm01(float x, float y, int octaves, float lacunarity = 2.0f, float gain = 0.5f)
        {
            return (Fbm(x, y, octaves, lacunarity, gain) * 0.5f) + 0.5f;
        }
    }
}
