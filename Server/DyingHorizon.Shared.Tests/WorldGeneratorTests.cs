using System.Collections.Generic;
using DyingHorizon.Shared.Components;
using DyingHorizon.Shared.Math;
using DyingHorizon.Shared.World;
using Xunit;

namespace DyingHorizon.Shared.Tests
{
    public sealed class WorldGeneratorTests
    {
        [Fact]
        public void GenerateChunk_BitForBitIdenticalAcrossRunsAndGenerationOrder()
        {
            var cfg = WorldConfig.Default;
            var genA = new WorldGenerator(cfg);
            var genB = new WorldGenerator(cfg);

            WorldChunk targetDirect = genA.GenerateChunk(7, 11);

            for (int cy = cfg.ChunksY - 1; cy >= 0; cy--)
            {
                for (int cx = cfg.ChunksX - 1; cx >= 0; cx--)
                {
                    _ = genB.GenerateChunk(cx, cy);
                }
            }

            WorldChunk targetAfterMany = genB.GenerateChunk(7, 11);

            Assert.Equal(targetDirect.Tiles.Length, targetAfterMany.Tiles.Length);
            for (int i = 0; i < targetDirect.Tiles.Length; i++)
            {
                Assert.Equal(targetDirect.Tiles[i], targetAfterMany.Tiles[i]);
            }

            Assert.Equal(targetDirect.StaticProps.Length, targetAfterMany.StaticProps.Length);
            for (int i = 0; i < targetDirect.StaticProps.Length; i++)
            {
                Assert.Equal(targetDirect.StaticProps[i], targetAfterMany.StaticProps[i]);
            }

            Assert.Equal(targetDirect.SpawnAnchors.Length, targetAfterMany.SpawnAnchors.Length);
            for (int i = 0; i < targetDirect.SpawnAnchors.Length; i++)
            {
                Assert.Equal(targetDirect.SpawnAnchors[i], targetAfterMany.SpawnAnchors[i]);
            }
        }

        [Fact]
        public void DefaultMap_AllFourBordersAreSolidDeepOcean()
        {
            var cfg = WorldConfig.Default;
            var gen = new WorldGenerator(cfg);
            var collision = new WorldCollision(gen);

            for (int x = cfg.MinTileX; x < cfg.MaxTileX; x++)
            {
                TileData bottom = gen.SampleTile(x, cfg.MinTileY);
                TileData top = gen.SampleTile(x, cfg.MaxTileY - 1);
                Assert.Equal(BiomeType.DeepOcean, bottom.Biome);
                Assert.True(bottom.IsSolid);
                Assert.Equal(BiomeType.DeepOcean, top.Biome);
                Assert.True(top.IsSolid);
                Assert.True(collision.IsTileSolid(x, cfg.MinTileY));
                Assert.True(collision.IsTileSolid(x, cfg.MaxTileY - 1));
            }

            for (int y = cfg.MinTileY; y < cfg.MaxTileY; y++)
            {
                TileData left = gen.SampleTile(cfg.MinTileX, y);
                TileData right = gen.SampleTile(cfg.MaxTileX - 1, y);
                Assert.Equal(BiomeType.DeepOcean, left.Biome);
                Assert.True(left.IsSolid);
                Assert.Equal(BiomeType.DeepOcean, right.Biome);
                Assert.True(right.IsSolid);
                Assert.True(collision.IsTileSolid(cfg.MinTileX, y));
                Assert.True(collision.IsTileSolid(cfg.MaxTileX - 1, y));
            }

            Assert.True(collision.IsTileSolid(cfg.MinTileX - 1, 0));
            Assert.True(collision.IsTileSolid(cfg.MaxTileX, 0));
            Assert.Equal(BiomeType.DeepOcean, gen.SampleTile(cfg.MaxTileX + 5, 0).Biome);
        }

        [Fact]
        public void DefaultMap_ContainsExpectedBiomesRoadsPoisAndEnemies()
        {
            var cfg = WorldConfig.Default;
            var gen = new WorldGenerator(cfg);

            var biomeCounts = new Dictionary<BiomeType, int>();
            var tileCounts = new Dictionary<TileType, int>();
            var propCounts = new Dictionary<PropKind, int>();
            var mutantCounts = new Dictionary<MutantKind, int>();
            var lootCounts = new Dictionary<LootKind, int>();
            var weaponPickupSlots = new HashSet<byte>();

            int centralRadTiles = 0;
            int outerHotspotRadTiles = 0;
            int totalProps = 0;
            int totalSpawnAnchors = 0;

            float halfW = cfg.WidthTiles * 0.5f;
            float halfH = cfg.HeightTiles * 0.5f;

            for (int cy = 0; cy < cfg.ChunksY; cy++)
            {
                for (int cx = 0; cx < cfg.ChunksX; cx++)
                {
                    WorldChunk chunk = gen.GenerateChunk(cx, cy);
                    totalProps += chunk.StaticProps.Length;
                    totalSpawnAnchors += chunk.SpawnAnchors.Length;

                    for (int p = 0; p < chunk.StaticProps.Length; p++)
                    {
                        PropKind pk = chunk.StaticProps[p].Kind;
                        propCounts.TryGetValue(pk, out int pc);
                        propCounts[pk] = pc + 1;
                    }

                    for (int a = 0; a < chunk.SpawnAnchors.Length; a++)
                    {
                        ChunkSpawnAnchor anchor = chunk.SpawnAnchors[a];
                        if (anchor.Kind == EntityKind.Mutant)
                        {
                            Assert.InRange(anchor.SubType, (byte)0, (byte)3);
                            MutantKind mk = (MutantKind)anchor.SubType;
                            mutantCounts.TryGetValue(mk, out int mc);
                            mutantCounts[mk] = mc + 1;
                        }
                        else if (anchor.Kind == EntityKind.Loot)
                        {
                            LootKind lk = (LootKind)anchor.SubType;
                            lootCounts.TryGetValue(lk, out int lc);
                            lootCounts[lk] = lc + 1;
                            if (lk == LootKind.WeaponPickup)
                            {
                                weaponPickupSlots.Add(anchor.ExtraSubType);
                            }
                        }
                    }

                    for (int ly = 0; ly < chunk.ChunkSize; ly++)
                    {
                        for (int lx = 0; lx < chunk.ChunkSize; lx++)
                        {
                            TileData td = chunk.GetTile(lx, ly);
                            biomeCounts.TryGetValue(td.Biome, out int bc);
                            biomeCounts[td.Biome] = bc + 1;

                            tileCounts.TryGetValue(td.Tile, out int tc);
                            tileCounts[td.Tile] = tc + 1;

                            if (td.Tile == TileType.AsphaltRoad || td.Tile == TileType.DirtRoad)
                            {
                                Assert.True(td.IsRoad);
                                Assert.False(td.IsSolid);
                            }

                            if (td.Biome == BiomeType.RadiationZone && td.RadiationPerSecond >= 5.0f)
                            {
                                float nx = (chunk.OriginTileX + lx + 0.5f) / halfW;
                                float ny = (chunk.OriginTileY + ly + 0.5f) / halfH;
                                float r = System.MathF.Sqrt((nx * nx) + (ny * ny));
                                if (r <= 0.25f)
                                {
                                    centralRadTiles++;
                                }
                                else if (r >= 0.30f)
                                {
                                    outerHotspotRadTiles++;
                                }
                            }
                        }
                    }
                }
            }

            Assert.True(biomeCounts.GetValueOrDefault(BiomeType.DeepOcean) > 100);
            Assert.True(biomeCounts.GetValueOrDefault(BiomeType.ShallowCoast) > 100);
            Assert.True(biomeCounts.GetValueOrDefault(BiomeType.CoastalBeach) > 100);
            Assert.True(biomeCounts.GetValueOrDefault(BiomeType.CoastalGrass) > 100);
            Assert.True(biomeCounts.GetValueOrDefault(BiomeType.UrbanRuins) > 50);
            Assert.True(biomeCounts.GetValueOrDefault(BiomeType.IndustrialWasteland) > 50);
            Assert.True(biomeCounts.GetValueOrDefault(BiomeType.RadiationZone) > 100);
            Assert.True(centralRadTiles > 50);
            Assert.True(outerHotspotRadTiles > 20);

            Assert.True(tileCounts.GetValueOrDefault(TileType.AsphaltRoad) > 400);
            Assert.True(tileCounts.GetValueOrDefault(TileType.DirtRoad) > 100);

            Assert.True(propCounts.GetValueOrDefault(PropKind.MilitaryTent) > 0);
            Assert.True(propCounts.GetValueOrDefault(PropKind.AbandonedHouse) > 0);
            Assert.True(propCounts.GetValueOrDefault(PropKind.SandbagBarricade) > 0);
            Assert.True(propCounts.GetValueOrDefault(PropKind.WreckedCar) > 0);
            Assert.True(propCounts.GetValueOrDefault(PropKind.ShippingContainer) > 0);
            Assert.True(propCounts.GetValueOrDefault(PropKind.MilitaryCrate) > 0);
            Assert.True(propCounts.GetValueOrDefault(PropKind.RadiationBarrel) > 0);

            Assert.True(mutantCounts.GetValueOrDefault(MutantKind.Walker) > 20);
            Assert.True(mutantCounts.GetValueOrDefault(MutantKind.Runner) > 15);
            Assert.True(mutantCounts.GetValueOrDefault(MutantKind.MilitaryZombie) > 10);
            Assert.True(mutantCounts.GetValueOrDefault(MutantKind.IrradiatedBrute) > 5);

            Assert.True(lootCounts.GetValueOrDefault(LootKind.Bandage) > 5);
            Assert.True(lootCounts.GetValueOrDefault(LootKind.WaterBottle) > 5);
            Assert.True(lootCounts.GetValueOrDefault(LootKind.Medkit) > 5);
            Assert.True(lootCounts.GetValueOrDefault(LootKind.Ration) > 5);
            Assert.True(lootCounts.GetValueOrDefault(LootKind.AntiRad) > 5);
            Assert.Contains(WeaponCatalog.SlotHuntingRifle, weaponPickupSlots);
            Assert.Contains(WeaponCatalog.SlotRifle, weaponPickupSlots);
            Assert.Contains(WeaponCatalog.SlotShotgun, weaponPickupSlots);

            Assert.True(totalProps > 200);
            Assert.True(totalSpawnAnchors > 200);
        }

        [Fact]
        public void CoastalSpawnRing_AllPointsAreWalkableSafeSandClearOfProps()
        {
            var gen = new WorldGenerator(WorldConfig.Default);
            var collision = new WorldCollision(gen);

            Vec2[] spawns = gen.GetPlayerSpawnPoints(32);
            Assert.Equal(32, spawns.Length);

            for (int i = 0; i < spawns.Length; i++)
            {
                Vec2 p = spawns[i];
                int tx = (int)System.MathF.Floor(p.X);
                int ty = (int)System.MathF.Floor(p.Y);
                TileData td = gen.SampleTile(tx, ty);

                Assert.Equal(BiomeType.CoastalBeach, td.Biome);
                Assert.Equal(TileType.Sand, td.Tile);
                Assert.False(td.IsSolid);
                Assert.Equal(0f, td.RadiationPerSecond);
                Assert.False(collision.OverlapsSolid(p, 0.32f));
            }
        }

        [Fact]
        public void WorldCollision_CircleCastDetectsOceanShoreline()
        {
            var gen = new WorldGenerator(WorldConfig.Default);
            var collision = new WorldCollision(gen);
            Vec2[] spawns = gen.GetPlayerSpawnPoints(8);

            Vec2 start = spawns[0];
            Vec2 outwardDir = start.Normalized;

            bool hit = collision.CircleCastSolid(start, outwardDir, 0.32f, 40f, out Vec2 normal);
            Assert.True(hit);
            Assert.True(normal.Magnitude > 0.9f);
        }
    }
}
