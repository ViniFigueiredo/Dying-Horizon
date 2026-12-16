using System;
using System.Collections.Concurrent;
using DyingHorizon.Shared.Math;

namespace DyingHorizon.Shared.World
{
    public sealed class WorldCollision
    {
        private readonly WorldGenerator _generator;
        private readonly WorldConfig _config;
        private readonly ConcurrentDictionary<long, WorldChunk> _chunkCache = new ConcurrentDictionary<long, WorldChunk>();

        public const float TreeCanopyOffsetY = 0.25f;
        public const float TreeCoverRadius = 1.35f;
        public const float TreeSightBlockRadius = 0.95f;
        public const float SolidCoverMargin = 0.45f;
        public const float SightBlockAabbPadding = 0.12f;

        public WorldGenerator Generator => _generator;
        public WorldConfig Config => _config;
        public int CachedChunkCount => _chunkCache.Count;

        public WorldCollision(WorldGenerator generator)
        {
            _generator = generator ?? throw new ArgumentNullException(nameof(generator));
            _config = generator.Config;
        }

        public WorldChunk GetOrLoadChunk(int chunkX, int chunkY)
        {
            if (!_config.IsChunkInBounds(chunkX, chunkY))
            {
                return null;
            }

            long key = PackChunkKey(chunkX, chunkY);
            if (_chunkCache.TryGetValue(key, out WorldChunk cached))
            {
                return cached;
            }

            WorldChunk generated = _generator.GenerateChunk(chunkX, chunkY);
            return _chunkCache.GetOrAdd(key, generated);
        }

        public void PreloadChunk(WorldChunk chunk)
        {
            if (chunk == null)
            {
                return;
            }

            long key = PackChunkKey(chunk.ChunkX, chunk.ChunkY);
            _chunkCache[key] = chunk;
        }

        public bool IsTileSolid(int tileX, int tileY)
        {
            if (!_config.TileToChunk(tileX, tileY, out int cx, out int cy, out int lx, out int ly))
            {
                return true;
            }

            WorldChunk chunk = GetOrLoadChunk(cx, cy);
            return chunk == null || chunk.IsLocalSolid(lx, ly);
        }

        public bool IsPointSolid(Vec2 worldPos)
        {
            return OverlapsSolid(worldPos, 0.01f);
        }

        public bool OverlapsSolid(Vec2 center, float radius)
        {
            int minTx = (int)MathF.Floor(center.X - radius);
            int maxTx = (int)MathF.Floor(center.X + radius);
            int minTy = (int)MathF.Floor(center.Y - radius);
            int maxTy = (int)MathF.Floor(center.Y + radius);

            for (int ty = minTy; ty <= maxTy; ty++)
            {
                for (int tx = minTx; tx <= maxTx; tx++)
                {
                    if (IsTileSolid(tx, ty))
                    {
                        if (CircleIntersectsAabb(center, radius, tx, ty, tx + 1f, ty + 1f))
                        {
                            return true;
                        }
                    }
                }
            }

            // Check solid static props in overlapping chunks (margin of 2 tiles for large props).
            int propMinTx = minTx - 2;
            int propMaxTx = maxTx + 2;
            int propMinTy = minTy - 2;
            int propMaxTy = maxTy + 2;

            int minCx = ClampChunkX(propMinTx);
            int maxCx = ClampChunkX(propMaxTx);
            int minCy = ClampChunkY(propMinTy);
            int maxCy = ClampChunkY(propMaxTy);

            for (int cy = minCy; cy <= maxCy; cy++)
            {
                for (int cx = minCx; cx <= maxCx; cx++)
                {
                    WorldChunk chunk = GetOrLoadChunk(cx, cy);
                    if (chunk == null) continue;

                    StaticPropPlacement[] props = chunk.StaticProps;
                    for (int i = 0; i < props.Length; i++)
                    {
                        StaticPropPlacement prop = props[i];
                        if (!prop.IsSolid) continue;

                        Vec2 c = prop.ColliderCenter;
                        Vec2 h = prop.ColliderHalfExtents;
                        if (CircleIntersectsAabb(center, radius, c.X - h.X, c.Y - h.Y, c.X + h.X, c.Y + h.Y))
                        {
                            return true;
                        }
                    }
                }
            }

            return false;
        }

        public Vec2 ResolveCircleMovement(Vec2 currentPos, Vec2 desiredPos, float radius)
        {
            Vec2 delta = desiredPos - currentPos;
            float dist = delta.Magnitude;
            if (dist <= 1e-6f)
            {
                return PushOutOfSolids(currentPos, radius);
            }

            float maxStep = MathF.Max(0.15f, radius * 0.5f);
            int steps = (int)MathF.Ceiling(dist / maxStep);
            if (steps < 1) steps = 1;
            if (steps > 16) steps = 16;

            Vec2 stepDelta = delta / steps;
            Vec2 pos = currentPos;

            for (int s = 0; s < steps; s++)
            {
                Vec2 candidate = pos + stepDelta;
                if (!OverlapsSolid(candidate, radius))
                {
                    pos = candidate;
                    continue;
                }

                Vec2 slideX = new Vec2(pos.X + stepDelta.X, pos.Y);
                if (MathF.Abs(stepDelta.X) > 1e-6f && !OverlapsSolid(slideX, radius))
                {
                    pos = slideX;
                }

                Vec2 slideY = new Vec2(pos.X, pos.Y + stepDelta.Y);
                if (MathF.Abs(stepDelta.Y) > 1e-6f && !OverlapsSolid(slideY, radius))
                {
                    pos = slideY;
                }

                pos = PushOutOfSolids(pos, radius);
            }

            return pos;
        }

        public bool CircleCastSolid(Vec2 origin, Vec2 direction, float radius, float maxDistance, out Vec2 hitNormal)
        {
            hitNormal = Vec2.Zero;
            if (maxDistance <= 0f)
            {
                return false;
            }

            Vec2 dir = direction.Normalized;
            if (dir.SqrMagnitude <= 1e-6f)
            {
                return false;
            }

            float step = MathF.Min(0.15f, MathF.Max(0.05f, radius * 0.35f));
            float traveled = 0f;

            while (traveled < maxDistance)
            {
                traveled = MathF.Min(maxDistance, traveled + step);
                Vec2 sample = origin + (dir * traveled);
                if (TryFindSolidHitNormal(sample, radius, dir, out hitNormal))
                {
                    return true;
                }
            }

            return false;
        }

        // Returns true when a sneaking player is tucked behind/under a tree or hugging solid cover.
        public bool IsConcealedByCover(Vec2 position)
        {
            int tx = (int)MathF.Floor(position.X);
            int ty = (int)MathF.Floor(position.Y);

            int minCx = ClampChunkX(tx - 2);
            int maxCx = ClampChunkX(tx + 2);
            int minCy = ClampChunkY(ty - 2);
            int maxCy = ClampChunkY(ty + 2);

            float treeCoverRadiusSq = TreeCoverRadius * TreeCoverRadius;

            for (int cy = minCy; cy <= maxCy; cy++)
            {
                for (int cx = minCx; cx <= maxCx; cx++)
                {
                    WorldChunk chunk = GetOrLoadChunk(cx, cy);
                    if (chunk == null) continue;

                    StaticPropPlacement[] props = chunk.StaticProps;
                    for (int i = 0; i < props.Length; i++)
                    {
                        StaticPropPlacement prop = props[i];
                        if (prop.HasCanopy)
                        {
                            Vec2 canopyCenter = new Vec2(prop.Position.X, prop.Position.Y + TreeCanopyOffsetY);
                            if (Vec2.DistanceSquared(position, canopyCenter) <= treeCoverRadiusSq)
                            {
                                return true;
                            }
                        }

                        if (prop.IsSolid)
                        {
                            Vec2 c = prop.ColliderCenter;
                            Vec2 h = prop.ColliderHalfExtents;
                            if (CircleIntersectsAabb(position, SolidCoverMargin, c.X - h.X, c.Y - h.Y, c.X + h.X, c.Y + h.Y))
                            {
                                return true;
                            }
                        }
                    }
                }
            }

            return false;
        }

        // Returns true when a tree canopy or solid obstacle blocks the line of sight between two points.
        public bool IsLineBlockedByCover(Vec2 from, Vec2 to)
        {
            int minTx = (int)MathF.Floor(MathF.Min(from.X, to.X)) - 2;
            int maxTx = (int)MathF.Floor(MathF.Max(from.X, to.X)) + 2;
            int minTy = (int)MathF.Floor(MathF.Min(from.Y, to.Y)) - 2;
            int maxTy = (int)MathF.Floor(MathF.Max(from.Y, to.Y)) + 2;

            int minCx = ClampChunkX(minTx);
            int maxCx = ClampChunkX(maxTx);
            int minCy = ClampChunkY(minTy);
            int maxCy = ClampChunkY(maxTy);

            for (int cy = minCy; cy <= maxCy; cy++)
            {
                for (int cx = minCx; cx <= maxCx; cx++)
                {
                    WorldChunk chunk = GetOrLoadChunk(cx, cy);
                    if (chunk == null) continue;

                    StaticPropPlacement[] props = chunk.StaticProps;
                    for (int i = 0; i < props.Length; i++)
                    {
                        StaticPropPlacement prop = props[i];
                        if (prop.HasCanopy)
                        {
                            Vec2 canopyCenter = new Vec2(prop.Position.X, prop.Position.Y + TreeCanopyOffsetY);
                            if (SegmentIntersectsCircle(from, to, canopyCenter, TreeSightBlockRadius))
                            {
                                return true;
                            }
                        }

                        if (prop.IsSolid)
                        {
                            Vec2 c = prop.ColliderCenter;
                            Vec2 h = prop.ColliderHalfExtents;
                            if (SegmentIntersectsAabb(
                                from,
                                to,
                                c.X - h.X - SightBlockAabbPadding,
                                c.Y - h.Y - SightBlockAabbPadding,
                                c.X + h.X + SightBlockAabbPadding,
                                c.Y + h.Y + SightBlockAabbPadding))
                            {
                                return true;
                            }
                        }
                    }
                }
            }

            return false;
        }

        private Vec2 PushOutOfSolids(Vec2 pos, float radius)
        {
            for (int iter = 0; iter < 3; iter++)
            {
                bool moved = false;

                int minTx = (int)MathF.Floor(pos.X - radius);
                int maxTx = (int)MathF.Floor(pos.X + radius);
                int minTy = (int)MathF.Floor(pos.Y - radius);
                int maxTy = (int)MathF.Floor(pos.Y + radius);

                for (int ty = minTy; ty <= maxTy; ty++)
                {
                    for (int tx = minTx; tx <= maxTx; tx++)
                    {
                        if (!IsTileSolid(tx, ty)) continue;
                        if (TryPushOutAabb(ref pos, radius, tx, ty, tx + 1f, ty + 1f))
                        {
                            moved = true;
                        }
                    }
                }

                int minCx = ClampChunkX(minTx - 2);
                int maxCx = ClampChunkX(maxTx + 2);
                int minCy = ClampChunkY(minTy - 2);
                int maxCy = ClampChunkY(maxTy + 2);

                for (int cy = minCy; cy <= maxCy; cy++)
                {
                    for (int cx = minCx; cx <= maxCx; cx++)
                    {
                        WorldChunk chunk = GetOrLoadChunk(cx, cy);
                        if (chunk == null) continue;

                        StaticPropPlacement[] props = chunk.StaticProps;
                        for (int i = 0; i < props.Length; i++)
                        {
                            StaticPropPlacement prop = props[i];
                            if (!prop.IsSolid) continue;

                            Vec2 c = prop.ColliderCenter;
                            Vec2 h = prop.ColliderHalfExtents;
                            if (TryPushOutAabb(ref pos, radius, c.X - h.X, c.Y - h.Y, c.X + h.X, c.Y + h.Y))
                            {
                                moved = true;
                            }
                        }
                    }
                }

                if (!moved)
                {
                    break;
                }
            }

            return pos;
        }

        private bool TryFindSolidHitNormal(Vec2 center, float radius, Vec2 rayDir, out Vec2 hitNormal)
        {
            int minTx = (int)MathF.Floor(center.X - radius);
            int maxTx = (int)MathF.Floor(center.X + radius);
            int minTy = (int)MathF.Floor(center.Y - radius);
            int maxTy = (int)MathF.Floor(center.Y + radius);

            for (int ty = minTy; ty <= maxTy; ty++)
            {
                for (int tx = minTx; tx <= maxTx; tx++)
                {
                    if (IsTileSolid(tx, ty) && TryComputeAabbHitNormal(center, radius, tx, ty, tx + 1f, ty + 1f, rayDir, out hitNormal))
                    {
                        return true;
                    }
                }
            }

            int minCx = ClampChunkX(minTx - 2);
            int maxCx = ClampChunkX(maxTx + 2);
            int minCy = ClampChunkY(minTy - 2);
            int maxCy = ClampChunkY(maxTy + 2);

            for (int cy = minCy; cy <= maxCy; cy++)
            {
                for (int cx = minCx; cx <= maxCx; cx++)
                {
                    WorldChunk chunk = GetOrLoadChunk(cx, cy);
                    if (chunk == null) continue;

                    StaticPropPlacement[] props = chunk.StaticProps;
                    for (int i = 0; i < props.Length; i++)
                    {
                        StaticPropPlacement prop = props[i];
                        if (!prop.IsSolid) continue;

                        Vec2 c = prop.ColliderCenter;
                        Vec2 h = prop.ColliderHalfExtents;
                        if (TryComputeAabbHitNormal(center, radius, c.X - h.X, c.Y - h.Y, c.X + h.X, c.Y + h.Y, rayDir, out hitNormal))
                        {
                            return true;
                        }
                    }
                }
            }

            hitNormal = Vec2.Zero;
            return false;
        }

        private static bool CircleIntersectsAabb(Vec2 center, float radius, float minX, float minY, float maxX, float maxY)
        {
            float closestX = Clamp(center.X, minX, maxX);
            float closestY = Clamp(center.Y, minY, maxY);
            float dx = center.X - closestX;
            float dy = center.Y - closestY;
            return ((dx * dx) + (dy * dy)) < (radius * radius);
        }

        private static bool TryPushOutAabb(ref Vec2 pos, float radius, float minX, float minY, float maxX, float maxY)
        {
            float closestX = Clamp(pos.X, minX, maxX);
            float closestY = Clamp(pos.Y, minY, maxY);
            float dx = pos.X - closestX;
            float dy = pos.Y - closestY;
            float distSq = (dx * dx) + (dy * dy);
            float rSq = radius * radius;

            if (distSq >= rSq)
            {
                return false;
            }

            if (distSq > 1e-8f)
            {
                float dist = MathF.Sqrt(distSq);
                float push = (radius - dist) + 1e-4f;
                pos = new Vec2(pos.X + ((dx / dist) * push), pos.Y + ((dy / dist) * push));
                return true;
            }

            // Circle center is inside the AABB: push out along minimum penetration axis.
            float penLeft = pos.X - minX;
            float penRight = maxX - pos.X;
            float penBottom = pos.Y - minY;
            float penTop = maxY - pos.Y;

            float minPen = MathF.Min(MathF.Min(penLeft, penRight), MathF.Min(penBottom, penTop));
            if (minPen == penLeft) pos = new Vec2(minX - radius - 1e-4f, pos.Y);
            else if (minPen == penRight) pos = new Vec2(maxX + radius + 1e-4f, pos.Y);
            else if (minPen == penBottom) pos = new Vec2(pos.X, minY - radius - 1e-4f);
            else pos = new Vec2(pos.X, maxY + radius + 1e-4f);
            return true;
        }

        private static bool TryComputeAabbHitNormal(
            Vec2 center,
            float radius,
            float minX,
            float minY,
            float maxX,
            float maxY,
            Vec2 rayDir,
            out Vec2 hitNormal)
        {
            float closestX = Clamp(center.X, minX, maxX);
            float closestY = Clamp(center.Y, minY, maxY);
            float dx = center.X - closestX;
            float dy = center.Y - closestY;
            float distSq = (dx * dx) + (dy * dy);
            if (distSq >= radius * radius)
            {
                hitNormal = Vec2.Zero;
                return false;
            }

            if (distSq > 1e-8f)
            {
                float inv = 1f / MathF.Sqrt(distSq);
                hitNormal = new Vec2(dx * inv, dy * inv);
            }
            else
            {
                hitNormal = -rayDir;
            }

            return true;
        }

        private int ClampChunkX(int tileX)
        {
            int cx = (int)MathF.Floor((float)(tileX - _config.MinTileX) / _config.ChunkSize);
            if (cx < 0) return 0;
            if (cx >= _config.ChunksX) return _config.ChunksX - 1;
            return cx;
        }

        private int ClampChunkY(int tileY)
        {
            int cy = (int)MathF.Floor((float)(tileY - _config.MinTileY) / _config.ChunkSize);
            if (cy < 0) return 0;
            if (cy >= _config.ChunksY) return _config.ChunksY - 1;
            return cy;
        }

        private static long PackChunkKey(int cx, int cy)
        {
            return ((long)cx << 32) | (uint)cy;
        }

        private static bool SegmentIntersectsCircle(Vec2 a, Vec2 b, Vec2 center, float radius)
        {
            Vec2 ab = b - a;
            float abLenSq = ab.SqrMagnitude;
            float t = 0f;
            if (abLenSq > 1e-6f)
            {
                t = Clamp(Vec2.Dot(center - a, ab) / abLenSq, 0f, 1f);
            }

            Vec2 closest = a + (ab * t);
            return Vec2.DistanceSquared(closest, center) <= (radius * radius);
        }

        private static bool SegmentIntersectsAabb(Vec2 a, Vec2 b, float minX, float minY, float maxX, float maxY)
        {
            float tMin = 0f;
            float tMax = 1f;

            if (!ClipAxis(a.X, b.X - a.X, minX, maxX, ref tMin, ref tMax))
            {
                return false;
            }

            if (!ClipAxis(a.Y, b.Y - a.Y, minY, maxY, ref tMin, ref tMax))
            {
                return false;
            }

            return tMax >= tMin;
        }

        private static bool ClipAxis(float origin, float delta, float min, float max, ref float tMin, ref float tMax)
        {
            if (MathF.Abs(delta) < 1e-6f)
            {
                return origin >= min && origin <= max;
            }

            float inv = 1f / delta;
            float t1 = (min - origin) * inv;
            float t2 = (max - origin) * inv;
            if (t1 > t2)
            {
                float swap = t1;
                t1 = t2;
                t2 = swap;
            }

            if (t1 > tMin) tMin = t1;
            if (t2 < tMax) tMax = t2;
            return tMin <= tMax;
        }

        private static float Clamp(float v, float min, float max)
        {
            if (v < min) return min;
            if (v > max) return max;
            return v;
        }
    }
}
