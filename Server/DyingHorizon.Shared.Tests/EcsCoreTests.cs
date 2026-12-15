using System;
using System.Collections.Generic;
using DyingHorizon.Shared.Components;
using DyingHorizon.Shared.Ecs;
using DyingHorizon.Shared.Math;
using Xunit;

namespace DyingHorizon.Shared.Tests
{
    public sealed class EcsCoreTests
    {
        [Fact]
        public void EntityLifecycle_GenerationInvalidationAndSlotReuse()
        {
            var world = new EcsWorld(isServer: true);

            Entity e1 = world.CreateEntity();
            Entity e2 = world.CreateEntity();
            Assert.True(e1.IsValid);
            Assert.True(world.IsAlive(e1));
            Assert.True(world.IsAlive(e2));
            Assert.Equal(2, world.AliveEntityCount);

            world.Set(e1, new Transform2D(new Vec2(10f, 20f)));
            uint netId = world.AllocateNetworkId();
            world.Set(e1, new NetworkIdentity(netId, EntityKind.Player));
            world.RegisterNetworkEntity(netId, e1);
            world.EntityLabels[netId] = "SurvivorOne";

            Assert.True(world.TryGetByNetworkId(netId, out Entity found));
            Assert.Equal(e1, found);

            // Deferred destroy keeps entity alive until FlushDestroyed.
            world.DestroyDeferred(e1);
            Assert.True(world.IsAlive(e1));

            world.FlushDestroyed();
            Assert.False(world.IsAlive(e1));
            Assert.Equal(1, world.AliveEntityCount);
            Assert.False(world.Has<Transform2D>(e1));
            Assert.False(world.TryGetByNetworkId(netId, out _));
            Assert.False(world.EntityLabels.ContainsKey(netId));

            // Slot is reused with incremented generation; stale handle stays dead.
            Entity e3 = world.CreateEntity();
            Assert.Equal(e1.Id, e3.Id);
            Assert.Equal(e1.Generation + 1, e3.Generation);
            Assert.True(world.IsAlive(e3));
            Assert.False(world.IsAlive(e1));
            Assert.NotEqual(e1, e3);
        }

        [Fact]
        public void ComponentStore_SparseSetSwapAndPopIntegrity()
        {
            var store = new ComponentStore<Transform2D>(initialDenseCapacity: 4, initialSparseCapacity: 8);
            var entities = new List<Entity>();
            for (int i = 1; i <= 50; i++)
            {
                var e = new Entity(i, 1);
                entities.Add(e);
                store.Set(e, new Transform2D(new Vec2(i * 1.5f, i * -2.0f), i * 0.1f));
            }

            Assert.Equal(50, store.Count);

            int[] toRemove = new int[] { 1, 25, 50, 10, 49, 2, 17, 33 };
            var removedSet = new HashSet<int>(toRemove);
            foreach (int id in toRemove)
            {
                Assert.True(store.Remove(new Entity(id, 1)));
                Assert.False(store.Remove(new Entity(id, 1)));
                Assert.False(store.HasEntityId(id));
            }

            Assert.Equal(50 - toRemove.Length, store.Count);

            foreach (Entity e in entities)
            {
                if (removedSet.Contains(e.Id))
                {
                    Assert.False(store.TryGet(e, out _));
                }
                else
                {
                    Assert.True(store.TryGet(e, out Transform2D t));
                    Assert.Equal(e.Id * 1.5f, t.Position.X, 4);
                    Assert.Equal(e.Id * -2.0f, t.Position.Y, 4);
                }
            }

            var target = new Entity(12, 1);
            store.Set(target, new Transform2D(new Vec2(999f, -888f)));
            Assert.Equal(50 - toRemove.Length, store.Count);
            Assert.Equal(999f, store.Get(target).Position.X);

            ReadOnlySpan<int> ids = store.DenseEntityIds;
            Span<Transform2D> vals = store.DenseValues;
            Assert.Equal(store.Count, ids.Length);
            Assert.Equal(store.Count, vals.Length);
            for (int i = 0; i < ids.Length; i++)
            {
                Assert.Equal(vals[i].Position, store.GetByEntityId(ids[i]).Position);
            }
        }

        [Fact]
        public void SpatialHashGrid_RadiusAndAabbQueriesMatchBruteForce()
        {
            var grid = new SpatialHashGrid(cellSize: 8.0f);
            var rng = new DeterministicRng(1337);
            var positions = new Dictionary<int, Vec2>(400);

            for (int id = 1; id <= 400; id++)
            {
                Vec2 pos = new Vec2(rng.NextRange(-120f, 120f), rng.NextRange(-120f, 120f));
                positions[id] = pos;
                grid.Insert(id, pos);
            }

            for (int id = 1; id <= 50; id++)
            {
                Vec2 newPos = new Vec2(rng.NextRange(-120f, 120f), rng.NextRange(-120f, 120f));
                positions[id] = newPos;
                grid.Insert(id, newPos);
            }

            for (int id = 51; id <= 80; id++)
            {
                positions.Remove(id);
                grid.Remove(id);
            }

            Assert.Equal(positions.Count, grid.Count);

            var queryResult = new List<int>(64);

            for (int q = 0; q < 25; q++)
            {
                Vec2 center = new Vec2(rng.NextRange(-100f, 100f), rng.NextRange(-100f, 100f));
                float radius = rng.NextRange(2f, 35f);
                grid.QueryRadius(center, radius, queryResult);

                var expected = new HashSet<int>();
                float rSq = radius * radius;
                foreach (KeyValuePair<int, Vec2> kv in positions)
                {
                    if (Vec2.DistanceSquared(center, kv.Value) <= rSq)
                    {
                        expected.Add(kv.Key);
                    }
                }

                Assert.Equal(expected.Count, queryResult.Count);
                Assert.True(expected.SetEquals(queryResult));
            }

            for (int q = 0; q < 25; q++)
            {
                float x1 = rng.NextRange(-100f, 80f);
                float y1 = rng.NextRange(-100f, 80f);
                float x2 = x1 + rng.NextRange(3f, 40f);
                float y2 = y1 + rng.NextRange(3f, 40f);
                grid.QueryAabb(x1, y1, x2, y2, queryResult);

                var expected = new HashSet<int>();
                foreach (KeyValuePair<int, Vec2> kv in positions)
                {
                    if (kv.Value.X >= x1 && kv.Value.X <= x2 && kv.Value.Y >= y1 && kv.Value.Y <= y2)
                    {
                        expected.Add(kv.Key);
                    }
                }

                Assert.Equal(expected.Count, queryResult.Count);
                Assert.True(expected.SetEquals(queryResult));
            }

            grid.Clear();
            Assert.Equal(0, grid.Count);
            grid.QueryRadius(Vec2.Zero, 1000f, queryResult);
            Assert.Empty(queryResult);
        }

        [Fact]
        public void DeterministicRngAndFastNoise_RepeatableAcrossInstances()
        {
            var r1 = DeterministicRng.CreateForChunk(2026, 5, 9, 42u);
            var r2 = DeterministicRng.CreateForChunk(2026, 5, 9, 42u);
            for (int i = 0; i < 100; i++)
            {
                Assert.Equal(r1.NextUInt(), r2.NextUInt());
                float f1 = r1.NextFloat();
                float f2 = r2.NextFloat();
                Assert.Equal(f1, f2);
                Assert.InRange(f1, 0f, 0.99999994f);
            }

            var n1 = new FastNoise2D(2026);
            var n2 = new FastNoise2D(2026);
            for (int y = -10; y <= 10; y++)
            {
                for (int x = -10; x <= 10; x++)
                {
                    float a = n1.Fbm(x * 0.13f, y * 0.17f, 4);
                    float b = n2.Fbm(x * 0.13f, y * 0.17f, 4);
                    Assert.Equal(a, b);
                    Assert.InRange(a, -1f, 1f);
                    Assert.InRange(n1.Perlin01(x * 0.25f, y * 0.25f), 0f, 1f);
                }
            }
        }
    }
}
