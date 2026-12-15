using System;
using System.Globalization;

namespace DyingHorizon.Shared.Math
{
    public readonly struct Vec2 : IEquatable<Vec2>
    {
        public static readonly Vec2 Zero = new Vec2(0f, 0f);
        public static readonly Vec2 One = new Vec2(1f, 1f);
        public static readonly Vec2 Right = new Vec2(1f, 0f);
        public static readonly Vec2 Left = new Vec2(-1f, 0f);
        public static readonly Vec2 Up = new Vec2(0f, 1f);
        public static readonly Vec2 Down = new Vec2(0f, -1f);

        public readonly float X;
        public readonly float Y;

        public Vec2(float x, float y)
        {
            X = x;
            Y = y;
        }

        public float SqrMagnitude => (X * X) + (Y * Y);

        public float Magnitude => MathF.Sqrt((X * X) + (Y * Y));

        public Vec2 Normalized
        {
            get
            {
                float sqr = SqrMagnitude;
                if (float.IsNaN(sqr) || float.IsInfinity(sqr) || sqr <= 1e-12f)
                {
                    return Zero;
                }

                float inv = 1f / MathF.Sqrt(sqr);
                return new Vec2(X * inv, Y * inv);
            }
        }

        public Vec2 Perpendicular()
        {
            return new Vec2(-Y, X);
        }

        public float ToAngle()
        {
            return MathF.Atan2(Y, X);
        }

        public Vec2 Rotate(float radians)
        {
            float c = MathF.Cos(radians);
            float s = MathF.Sin(radians);
            return new Vec2((X * c) - (Y * s), (X * s) + (Y * c));
        }

        public Vec2 ClampMagnitude(float maxLength)
        {
            if (maxLength <= 0f)
            {
                return Zero;
            }

            float sqr = SqrMagnitude;
            float maxSqr = maxLength * maxLength;
            if (sqr > maxSqr)
            {
                float scale = maxLength / MathF.Sqrt(sqr);
                return new Vec2(X * scale, Y * scale);
            }

            return this;
        }

        public static float Dot(Vec2 a, Vec2 b)
        {
            return (a.X * b.X) + (a.Y * b.Y);
        }

        public static float DistanceSquared(Vec2 a, Vec2 b)
        {
            float dx = a.X - b.X;
            float dy = a.Y - b.Y;
            return (dx * dx) + (dy * dy);
        }

        public static float Distance(Vec2 a, Vec2 b)
        {
            return MathF.Sqrt(DistanceSquared(a, b));
        }

        public static Vec2 FromAngle(float radians)
        {
            return new Vec2(MathF.Cos(radians), MathF.Sin(radians));
        }

        public static Vec2 Lerp(Vec2 a, Vec2 b, float t)
        {
            if (t <= 0f)
            {
                return a;
            }

            if (t >= 1f)
            {
                return b;
            }

            return new Vec2(a.X + ((b.X - a.X) * t), a.Y + ((b.Y - a.Y) * t));
        }

        public static Vec2 operator +(Vec2 a, Vec2 b) => new Vec2(a.X + b.X, a.Y + b.Y);
        public static Vec2 operator -(Vec2 a, Vec2 b) => new Vec2(a.X - b.X, a.Y - b.Y);
        public static Vec2 operator -(Vec2 v) => new Vec2(-v.X, -v.Y);
        public static Vec2 operator *(Vec2 v, float scalar) => new Vec2(v.X * scalar, v.Y * scalar);
        public static Vec2 operator *(float scalar, Vec2 v) => new Vec2(v.X * scalar, v.Y * scalar);
        public static Vec2 operator /(Vec2 v, float scalar) => new Vec2(v.X / scalar, v.Y / scalar);

        public static bool operator ==(Vec2 a, Vec2 b) => a.X == b.X && a.Y == b.Y;
        public static bool operator !=(Vec2 a, Vec2 b) => !(a == b);

        public bool Equals(Vec2 other) => X.Equals(other.X) && Y.Equals(other.Y);

        public override bool Equals(object obj) => obj is Vec2 other && Equals(other);

        public override int GetHashCode() => HashCode.Combine(X, Y);

        public override string ToString()
        {
            return string.Format(CultureInfo.InvariantCulture, "({0:F3}, {1:F3})", X, Y);
        }
    }
}
