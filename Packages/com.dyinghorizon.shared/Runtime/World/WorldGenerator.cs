using System;
using System.Collections.Generic;
using DyingHorizon.Shared.Components;
using DyingHorizon.Shared.Math;

namespace DyingHorizon.Shared.World
{
    // Procedural island generator. Generates identical chunks on server and client regardless of chunk order.
    public sealed class WorldGenerator
    {
        private enum PoiKind : byte
        {
            CoastalVillage = 0,
            MilitaryCheckpoint = 1,
            InlandTown = 2
        }

        private readonly struct RadiationHotspot
        {
            public readonly float NormX;
            public readonly float NormY;
            public readonly float RadiusNorm;
            public readonly float PeakRadPerSec;

            public RadiationHotspot(float normX, float normY, float radiusNorm, float peakRadPerSec)
            {
                NormX = normX;
                NormY = normY;
                RadiusNorm = radiusNorm;
                PeakRadPerSec = peakRadPerSec;
            }
        }

        private readonly struct WorldPoi
        {
            public readonly PoiKind Kind;
            public readonly int CenterTileX;
            public readonly int CenterTileY;
            public readonly int RadiusTiles;
            public readonly float AxisAngle;

            public WorldPoi(PoiKind kind, int centerTileX, int centerTileY, int radiusTiles, float axisAngle)
            {
                Kind = kind;
                CenterTileX = centerTileX;
                CenterTileY = centerTileY;
                RadiusTiles = radiusTiles;
                AxisAngle = axisAngle;
            }
        }

        private readonly WorldConfig _config;
        private readonly FastNoise2D _coastNoise;
        private readonly FastNoise2D _sectorNoise;
        private readonly FastNoise2D _detailNoise;
        private readonly FastNoise2D _roadNoise;
        private readonly RadiationHotspot[] _hotspots;
        private readonly float[] _arterialAngles;
        private readonly float[] _dirtTrailAngles;
        private readonly WorldPoi[] _pois;

        public WorldConfig Config => _config;

        public WorldGenerator(WorldConfig config)
        {
            _config = config;
            _coastNoise = new FastNoise2D(config.Seed ^ 0x1B873593);
            _sectorNoise = new FastNoise2D(config.Seed ^ 0x5BF03635);
            _detailNoise = new FastNoise2D(config.Seed ^ 0x2C1B3C6D);
            _roadNoise = new FastNoise2D(config.Seed ^ 0x7E3779B9);

            var rng = new DeterministicRng((ulong)(uint)config.Seed ^ 0x4F1BBCDCBFA53E0AUL);

            // Outer radiation hotspots in the mid-island band.
            _hotspots = new RadiationHotspot[3];
            float baseAngle = rng.NextFloat() * (MathF.PI * 2f);
            for (int i = 0; i < _hotspots.Length; i++)
            {
                float angle = baseAngle + (i * (MathF.PI * 2f / 3f)) + rng.NextRange(-0.28f, 0.28f);
                float dist = rng.NextRange(0.36f, 0.50f);
                float radius = rng.NextRange(0.065f, 0.095f);
                float peak = rng.NextRange(6.5f, 10.5f);
                _hotspots[i] = new RadiationHotspot(MathF.Cos(angle) * dist, MathF.Sin(angle) * dist, radius, peak);
            }

            // 4 asphalt arterial spokes and 4 dirt connector trails between them.
            float roadBase = rng.NextFloat() * (MathF.PI * 2f);
            _arterialAngles = new float[4];
            _dirtTrailAngles = new float[4];
            for (int i = 0; i < 4; i++)
            {
                float spoke = roadBase + (i * (MathF.PI * 0.5f)) + rng.NextRange(-0.14f, 0.14f);
                _arterialAngles[i] = spoke;
                _dirtTrailAngles[i] = spoke + (MathF.PI * 0.25f) + rng.NextRange(-0.12f, 0.12f);
            }

            // 10 POIs: 4 checkpoints on the ring (r ~ 0.55), 4 coastal villages (r ~ 0.65), 2 inland towns (r ~ 0.39).
            float halfW = config.WidthTiles * 0.5f;
            float halfH = config.HeightTiles * 0.5f;
            _pois = new WorldPoi[10];

            for (int i = 0; i < 4; i++)
            {
                float angle = _arterialAngles[i];
                int cx = (int)MathF.Floor(MathF.Cos(angle) * halfW * 0.55f);
                int cy = (int)MathF.Floor(MathF.Sin(angle) * halfH * 0.55f);
                _pois[i] = new WorldPoi(PoiKind.MilitaryCheckpoint, cx, cy, 9, angle);
            }

            for (int i = 0; i < 4; i++)
            {
                float angle = _dirtTrailAngles[i];
                int cx = (int)MathF.Floor(MathF.Cos(angle) * halfW * 0.65f);
                int cy = (int)MathF.Floor(MathF.Sin(angle) * halfH * 0.65f);
                _pois[4 + i] = new WorldPoi(PoiKind.CoastalVillage, cx, cy, 8, angle);
            }

            for (int i = 0; i < 2; i++)
            {
                float angle = _arterialAngles[i * 2] + 0.35f;
                int cx = (int)MathF.Floor(MathF.Cos(angle) * halfW * 0.39f);
                int cy = (int)MathF.Floor(MathF.Sin(angle) * halfH * 0.39f);
                _pois[8 + i] = new WorldPoi(PoiKind.InlandTown, cx, cy, 9, angle);
            }
        }

        public TileData SampleTile(int tileX, int tileY)
        {
            if (!_config.IsTileInBounds(tileX, tileY))
            {
                return new TileData(BiomeType.DeepOcean, TileType.Ocean, TileFlags.Solid, 0);
            }

            // Keep the 1-tile outer border as ocean.
            if (tileX == _config.MinTileX || tileX == _config.MaxTileX - 1 ||
                tileY == _config.MinTileY || tileY == _config.MaxTileY - 1)
            {
                return new TileData(BiomeType.DeepOcean, TileType.Ocean, TileFlags.Solid, 0);
            }

            float halfW = _config.WidthTiles * 0.5f;
            float halfH = _config.HeightTiles * 0.5f;
            float nx = (tileX + 0.5f) / halfW;
            float ny = (tileY + 0.5f) / halfH;

            // Normalized superellipse radius (0 at center, 1 along edges).
            float absNx = MathF.Abs(nx);
            float absNy = MathF.Abs(ny);
            float baseR = MathF.Pow(MathF.Pow(absNx, 2.4f) + MathF.Pow(absNy, 2.4f), 1.0f / 2.4f);

            if (baseR >= 0.92f)
            {
                return new TileData(BiomeType.DeepOcean, TileType.Ocean, TileFlags.Solid, 0);
            }

            // Perturb coastline with FBM, fading out near the border.
            float coastPerturb = _coastNoise.Fbm(nx * 2.8f, ny * 2.8f, 3, 2.0f, 0.5f) * 0.085f;
            float edgeDamp = baseR > 0.80f ? Clamp01((0.92f - baseR) / 0.12f) : 1.0f;
            float r = baseR + (coastPerturb * edgeDamp);

            if (r > 0.90f)
            {
                return new TileData(BiomeType.DeepOcean, TileType.Ocean, TileFlags.Solid, 0);
            }

            if (r > 0.85f)
            {
                return new TileData(BiomeType.ShallowCoast, TileType.ShallowWater, (byte)(TileFlags.Solid | TileFlags.HasFoam), 0);
            }

            if (r > 0.73f)
            {
                return new TileData(BiomeType.CoastalBeach, TileType.Sand, TileFlags.None, 0);
            }

            float hotspotRad = EvaluateHotspotRadiation(nx, ny);
            if (r <= 0.22f || hotspotRad >= 5.0f)
            {
                float craterRad = 0f;
                if (r <= 0.22f)
                {
                    float t = Clamp01(1.0f - (r / 0.22f));
                    craterRad = 5.5f + (t * 6.5f); // 5.5 .. 12.0 rad/s
                }

                float rad = MathF.Max(craterRad, hotspotRad);
                if (rad < 5.0f) rad = 5.0f;
                if (rad > 12.0f) rad = 12.0f;
                byte radByte = (byte)MathF.Round(rad * 10f);
                return new TileData(BiomeType.RadiationZone, TileType.RadiationGround, TileFlags.IsIrradiated, radByte);
            }

            bool isAsphalt = IsOnAsphaltHighway(nx, ny, r);
            bool isDirt = !isAsphalt && IsOnDirtRoad(nx, ny, r);
            bool isRoad = isAsphalt || isDirt;

            if (r > 0.50f)
            {
                TileType tile = isAsphalt ? TileType.AsphaltRoad : (isDirt ? TileType.DirtRoad : TileType.CoastalGrass);
                byte flags = isRoad ? TileFlags.IsRoad : TileFlags.None;
                return new TileData(BiomeType.CoastalGrass, tile, flags, 0);
            }

            // Mid-island band (0.22 < r <= 0.50): split between ruins and industrial zones.
            float sectorSignal = _sectorNoise.Fbm(nx * 2.2f, ny * 2.2f, 2, 2.0f, 0.5f) + (0.35f * nx) - (0.20f * ny);
            float detail = _detailNoise.Perlin01(nx * 9.0f, ny * 9.0f);

            if (sectorSignal >= 0f && r > 0.28f)
            {
                float rad = detail > 0.65f ? ((detail - 0.65f) / 0.35f) * 1.5f : 0f;
                byte radByte = (byte)MathF.Round(rad * 10f);
                byte flags = isRoad ? TileFlags.IsRoad : TileFlags.None;
                if (radByte > 0) flags |= TileFlags.IsIrradiated;
                TileType tile = isAsphalt ? TileType.AsphaltRoad : (isDirt ? TileType.DirtRoad : TileType.RuinsFloor);
                return new TileData(BiomeType.UrbanRuins, tile, flags, radByte);
            }
            else
            {
                float rad = 1.0f + (detail * 2.0f); // 1.0 .. 3.0 rad/s
                byte radByte = (byte)MathF.Round(rad * 10f);
                byte flags = (byte)(TileFlags.IsIrradiated | (isRoad ? TileFlags.IsRoad : TileFlags.None));
                TileType tile = isAsphalt ? TileType.AsphaltRoad : (isDirt ? TileType.DirtRoad : TileType.IndustrialFloor);
                return new TileData(BiomeType.IndustrialWasteland, tile, flags, radByte);
            }
        }

        public BiomeType GetBiomeAt(float worldX, float worldY)
        {
            int tx = (int)MathF.Floor(worldX);
            int ty = (int)MathF.Floor(worldY);
            return SampleTile(tx, ty).Biome;
        }

        public float GetRadiationRateAt(float worldX, float worldY)
        {
            int tx = (int)MathF.Floor(worldX);
            int ty = (int)MathF.Floor(worldY);
            return SampleTile(tx, ty).RadiationPerSecond;
        }

        public WorldChunk GenerateChunk(int chunkX, int chunkY)
        {
            if (!_config.IsChunkInBounds(chunkX, chunkY))
            {
                throw new ArgumentOutOfRangeException(
                    "chunkCoords",
                    "Chunk (" + chunkX + "," + chunkY + ") is out of bounds for " + _config.ChunksX + "x" + _config.ChunksY + ".");
            }

            int size = _config.ChunkSize;
            _config.ChunkToOriginTile(chunkX, chunkY, out int originTileX, out int originTileY);

            TileData[] tiles = new TileData[size * size];
            for (int ly = 0; ly < size; ly++)
            {
                for (int lx = 0; lx < size; lx++)
                {
                    tiles[(ly * size) + lx] = SampleTile(originTileX + lx, originTileY + ly);
                }
            }

            DeterministicRng propRng = DeterministicRng.CreateForChunk(_config.Seed, chunkX, chunkY, 0x50524F50u);
            var props = new List<StaticPropPlacement>(28);
            var anchors = new List<ChunkSpawnAnchor>(12);
            var occupied = new bool[size * size];

            StampPoisIntoChunk(originTileX, originTileY, size, tiles, occupied, props, anchors);

            for (int ly = 0; ly < size; ly++)
            {
                for (int lx = 0; lx < size; lx++)
                {
                    int idx = (ly * size) + lx;
                    TileData td = tiles[idx];
                    if (td.IsRoad || occupied[idx])
                    {
                        continue;
                    }

                    // Keep a 1-tile gap around props so entities do not get wedged.
                    if (HasAdjacentOccupied(occupied, size, lx, ly))
                    {
                        continue;
                    }

                    float roll = propRng.NextFloat();
                    Vec2 tileCenter = new Vec2(originTileX + lx + 0.5f, originTileY + ly + 0.5f);

                    if (TryCreatePropForTile(td, tileCenter, roll, propRng, out StaticPropPlacement prop))
                    {
                        props.Add(prop);
                        occupied[idx] = true;
                        tiles[idx] = new TileData(td.Biome, td.Tile, (byte)(td.Flags | TileFlags.HasStaticProp), td.RadiationByte);
                    }
                }
            }

            DeterministicRng spawnRng = DeterministicRng.CreateForChunk(_config.Seed, chunkX, chunkY, 0x5350574Eu);
            GenerateSpawnAnchorsForChunk(originTileX, originTileY, size, tiles, occupied, spawnRng, anchors);

            return new WorldChunk(
                chunkX,
                chunkY,
                size,
                originTileX,
                originTileY,
                tiles,
                props.ToArray(),
                anchors.ToArray());
        }

        // Returns walkable beach spawn points >= 2 tiles from water and clear of solid props.
        public Vec2[] GetPlayerSpawnPoints(int count = 32)
        {
            if (count <= 0)
            {
                return Array.Empty<Vec2>();
            }

            var results = new Vec2[count];
            var chunkCache = new Dictionary<long, WorldChunk>(64);
            float halfW = _config.WidthTiles * 0.5f;
            float halfH = _config.HeightTiles * 0.5f;

            for (int i = 0; i < count; i++)
            {
                float baseAngle = (i * (MathF.PI * 2f)) / count;
                if (TryFindCoastalSpawnNearAngle(baseAngle, halfW, halfH, chunkCache, out Vec2 found))
                {
                    results[i] = found;
                }
                else
                {
                    bool placed = false;
                    for (int step = 1; step <= 16 && !placed; step++)
                    {
                        float delta = step * 0.06f;
                        if (TryFindCoastalSpawnNearAngle(baseAngle + delta, halfW, halfH, chunkCache, out found) ||
                            TryFindCoastalSpawnNearAngle(baseAngle - delta, halfW, halfH, chunkCache, out found))
                        {
                            results[i] = found;
                            placed = true;
                        }
                    }

                    if (!placed)
                    {
                        results[i] = FindAnyWalkableSandTile(chunkCache);
                    }
                }
            }

            return results;
        }

        private void StampPoisIntoChunk(
            int originTileX,
            int originTileY,
            int size,
            TileData[] tiles,
            bool[] occupied,
            List<StaticPropPlacement> props,
            List<ChunkSpawnAnchor> anchors)
        {
            int chunkMaxX = originTileX + size - 1;
            int chunkMaxY = originTileY + size - 1;

            for (int p = 0; p < _pois.Length; p++)
            {
                WorldPoi poi = _pois[p];
                if (poi.CenterTileX + poi.RadiusTiles < originTileX ||
                    poi.CenterTileX - poi.RadiusTiles > chunkMaxX ||
                    poi.CenterTileY + poi.RadiusTiles < originTileY ||
                    poi.CenterTileY - poi.RadiusTiles > chunkMaxY)
                {
                    continue;
                }

                float cos = MathF.Cos(poi.AxisAngle);
                float sin = MathF.Sin(poi.AxisAngle);
                float perpCos = -sin;
                float perpSin = cos;

                if (poi.Kind == PoiKind.MilitaryCheckpoint)
                {
                    TryPlacePoiProp(originTileX, originTileY, size, tiles, occupied, props,
                        poi.CenterTileX + (int)MathF.Round(perpCos * 4f),
                        poi.CenterTileY + (int)MathF.Round(perpSin * 4f),
                        PropKind.MilitaryTent, new Vec2(1.05f, 0.80f), Vec2.Zero, true, false);

                    TryPlacePoiProp(originTileX, originTileY, size, tiles, occupied, props,
                        poi.CenterTileX - (int)MathF.Round(perpCos * 4f),
                        poi.CenterTileY - (int)MathF.Round(perpSin * 4f),
                        PropKind.MilitaryTent, new Vec2(1.05f, 0.80f), Vec2.Zero, true, false);

                    TryPlacePoiProp(originTileX, originTileY, size, tiles, occupied, props,
                        poi.CenterTileX + (int)MathF.Round(perpCos * 2f + cos * 3f),
                        poi.CenterTileY + (int)MathF.Round(perpSin * 2f + sin * 3f),
                        PropKind.SandbagBarricade, new Vec2(0.75f, 0.35f), Vec2.Zero, true, false);

                    TryPlacePoiProp(originTileX, originTileY, size, tiles, occupied, props,
                        poi.CenterTileX - (int)MathF.Round(perpCos * 2f + cos * 3f),
                        poi.CenterTileY - (int)MathF.Round(perpSin * 2f + sin * 3f),
                        PropKind.SandbagBarricade, new Vec2(0.75f, 0.35f), Vec2.Zero, true, false);

                    TryPlacePoiProp(originTileX, originTileY, size, tiles, occupied, props,
                        poi.CenterTileX + (int)MathF.Round(cos * 5f + perpCos * 2f),
                        poi.CenterTileY + (int)MathF.Round(sin * 5f + perpSin * 2f),
                        PropKind.WreckedCar, new Vec2(0.90f, 0.48f), Vec2.Zero, true, false);

                    TryPlacePoiProp(originTileX, originTileY, size, tiles, occupied, props,
                        poi.CenterTileX + (int)MathF.Round(perpCos * 5f - cos * 2f),
                        poi.CenterTileY + (int)MathF.Round(perpSin * 5f - sin * 2f),
                        PropKind.MilitaryCrate, new Vec2(0.45f, 0.35f), Vec2.Zero, true, false);

                    TryAddPoiAnchor(originTileX, originTileY, size, tiles, occupied, anchors,
                        poi.CenterTileX + (int)MathF.Round(perpCos * 3f + cos * 1f),
                        poi.CenterTileY + (int)MathF.Round(perpSin * 3f + sin * 1f),
                        EntityKind.Mutant, (byte)MutantKind.MilitaryZombie, 0);

                    TryAddPoiAnchor(originTileX, originTileY, size, tiles, occupied, anchors,
                        poi.CenterTileX - (int)MathF.Round(perpCos * 3f - cos * 1f),
                        poi.CenterTileY - (int)MathF.Round(perpSin * 3f - sin * 1f),
                        EntityKind.Mutant, (byte)MutantKind.MilitaryZombie, 0);

                    byte highTierWeapon = (p % 2 == 0) ? WeaponCatalog.SlotHuntingRifle : WeaponCatalog.SlotRifle;
                    TryAddPoiAnchor(originTileX, originTileY, size, tiles, occupied, anchors,
                        poi.CenterTileX + (int)MathF.Round(perpCos * 2f - cos * 2f),
                        poi.CenterTileY + (int)MathF.Round(perpSin * 2f - sin * 2f),
                        EntityKind.Loot, (byte)LootKind.WeaponPickup, highTierWeapon);

                    TryAddPoiAnchor(originTileX, originTileY, size, tiles, occupied, anchors,
                        poi.CenterTileX - (int)MathF.Round(perpCos * 2f + cos * 2f),
                        poi.CenterTileY - (int)MathF.Round(perpSin * 2f + sin * 2f),
                        EntityKind.Loot, (byte)LootKind.Medkit, 0);
                }
                else if (poi.Kind == PoiKind.CoastalVillage)
                {
                    TryPlacePoiProp(originTileX, originTileY, size, tiles, occupied, props,
                        poi.CenterTileX + (int)MathF.Round(perpCos * 3f),
                        poi.CenterTileY + (int)MathF.Round(perpSin * 3f),
                        PropKind.AbandonedHouse, new Vec2(1.10f, 0.85f), Vec2.Zero, true, false);

                    TryPlacePoiProp(originTileX, originTileY, size, tiles, occupied, props,
                        poi.CenterTileX - (int)MathF.Round(perpCos * 4f),
                        poi.CenterTileY - (int)MathF.Round(perpSin * 4f),
                        PropKind.AbandonedHouse, new Vec2(1.10f, 0.85f), Vec2.Zero, true, false);

                    TryPlacePoiProp(originTileX, originTileY, size, tiles, occupied, props,
                        poi.CenterTileX + (int)MathF.Round(cos * 4f),
                        poi.CenterTileY + (int)MathF.Round(sin * 4f),
                        PropKind.WreckedCar, new Vec2(0.90f, 0.48f), Vec2.Zero, true, false);

                    TryPlacePoiProp(originTileX, originTileY, size, tiles, occupied, props,
                        poi.CenterTileX - (int)MathF.Round(cos * 3f),
                        poi.CenterTileY - (int)MathF.Round(sin * 3f),
                        PropKind.ShelterCampfire, new Vec2(0.35f, 0.30f), Vec2.Zero, true, false);

                    TryAddPoiAnchor(originTileX, originTileY, size, tiles, occupied, anchors,
                        poi.CenterTileX + (int)MathF.Round(perpCos * 1f - cos * 2f),
                        poi.CenterTileY + (int)MathF.Round(perpSin * 1f - sin * 2f),
                        EntityKind.Mutant, (byte)MutantKind.Walker, 0);

                    TryAddPoiAnchor(originTileX, originTileY, size, tiles, occupied, anchors,
                        poi.CenterTileX + (int)MathF.Round(cos * 2f - perpCos * 2f),
                        poi.CenterTileY + (int)MathF.Round(sin * 2f - perpSin * 2f),
                        EntityKind.Loot, (byte)LootKind.Bandage, 0);

                    TryAddPoiAnchor(originTileX, originTileY, size, tiles, occupied, anchors,
                        poi.CenterTileX - (int)MathF.Round(cos * 1f + perpCos * 2f),
                        poi.CenterTileY - (int)MathF.Round(sin * 1f + perpSin * 2f),
                        EntityKind.Loot, (byte)LootKind.WaterBottle, 0);
                }
                else
                {
                    TryPlacePoiProp(originTileX, originTileY, size, tiles, occupied, props,
                        poi.CenterTileX - 4, poi.CenterTileY + 3,
                        PropKind.AbandonedHouse, new Vec2(1.10f, 0.85f), Vec2.Zero, true, false);

                    TryPlacePoiProp(originTileX, originTileY, size, tiles, occupied, props,
                        poi.CenterTileX + 4, poi.CenterTileY + 3,
                        PropKind.ShippingContainer, new Vec2(1.10f, 0.55f), Vec2.Zero, true, false);

                    TryPlacePoiProp(originTileX, originTileY, size, tiles, occupied, props,
                        poi.CenterTileX - 3, poi.CenterTileY - 4,
                        PropKind.SandbagBarricade, new Vec2(0.75f, 0.35f), Vec2.Zero, true, false);

                    TryPlacePoiProp(originTileX, originTileY, size, tiles, occupied, props,
                        poi.CenterTileX + 3, poi.CenterTileY - 4,
                        PropKind.WreckedCar, new Vec2(0.90f, 0.48f), Vec2.Zero, true, false);

                    TryAddPoiAnchor(originTileX, originTileY, size, tiles, occupied, anchors,
                        poi.CenterTileX, poi.CenterTileY + 1,
                        EntityKind.Mutant, (byte)MutantKind.MilitaryZombie, 0);

                    TryAddPoiAnchor(originTileX, originTileY, size, tiles, occupied, anchors,
                        poi.CenterTileX + 2, poi.CenterTileY - 1,
                        EntityKind.Loot, (byte)LootKind.WeaponPickup, WeaponCatalog.SlotHuntingRifle);
                }
            }
        }

        private static void TryPlacePoiProp(
            int originTileX,
            int originTileY,
            int size,
            TileData[] tiles,
            bool[] occupied,
            List<StaticPropPlacement> props,
            int worldTx,
            int worldTy,
            PropKind kind,
            Vec2 halfExtents,
            Vec2 offset,
            bool isSolid,
            bool hasCanopy)
        {
            int lx = worldTx - originTileX;
            int ly = worldTy - originTileY;
            if (lx < 1 || lx >= size - 1 || ly < 1 || ly >= size - 1)
            {
                return;
            }

            int idx = (ly * size) + lx;
            TileData td = tiles[idx];
            if (td.IsSolid || td.IsRoad || occupied[idx] || HasAdjacentOccupied(occupied, size, lx, ly))
            {
                return;
            }

            Vec2 pos = new Vec2(worldTx + 0.5f, worldTy + 0.5f);
            props.Add(new StaticPropPlacement(kind, pos, halfExtents, offset, isSolid, hasCanopy));
            occupied[idx] = true;
            tiles[idx] = new TileData(td.Biome, td.Tile, (byte)(td.Flags | TileFlags.HasStaticProp), td.RadiationByte);
        }

        private static void TryAddPoiAnchor(
            int originTileX,
            int originTileY,
            int size,
            TileData[] tiles,
            bool[] occupied,
            List<ChunkSpawnAnchor> anchors,
            int worldTx,
            int worldTy,
            EntityKind kind,
            byte subType,
            byte extraSubType)
        {
            int lx = worldTx - originTileX;
            int ly = worldTy - originTileY;
            if (lx < 0 || lx >= size || ly < 0 || ly >= size)
            {
                return;
            }

            int idx = (ly * size) + lx;
            if (tiles[idx].IsSolid || occupied[idx])
            {
                return;
            }

            anchors.Add(new ChunkSpawnAnchor(kind, subType, new Vec2(worldTx + 0.5f, worldTy + 0.5f), extraSubType));
        }

        private bool TryFindCoastalSpawnNearAngle(
            float angle,
            float halfW,
            float halfH,
            Dictionary<long, WorldChunk> chunkCache,
            out Vec2 spawnPos)
        {
            float cos = MathF.Cos(angle);
            float sin = MathF.Sin(angle);

            for (float frac = 0.88f; frac >= 0.62f; frac -= 0.008f)
            {
                int tx = (int)MathF.Floor(cos * halfW * frac);
                int ty = (int)MathF.Floor(sin * halfH * frac);

                if (IsValidCoastalSpawnTile(tx, ty, chunkCache))
                {
                    spawnPos = new Vec2(tx + 0.5f, ty + 0.5f);
                    return true;
                }
            }

            spawnPos = Vec2.Zero;
            return false;
        }

        private bool IsValidCoastalSpawnTile(int tx, int ty, Dictionary<long, WorldChunk> chunkCache)
        {
            TileData center = SampleTile(tx, ty);
            if (center.Biome != BiomeType.CoastalBeach || center.Tile != TileType.Sand || center.IsSolid || center.RadiationByte > 0)
            {
                return false;
            }

            for (int dy = -2; dy <= 2; dy++)
            {
                for (int dx = -2; dx <= 2; dx++)
                {
                    TileData neighbor = SampleTile(tx + dx, ty + dy);
                    if (neighbor.IsSolid)
                    {
                        return false;
                    }
                }
            }

            if (!_config.TileToChunk(tx, ty, out int cx, out int cy, out _, out _))
            {
                return false;
            }

            long key = ((long)cx << 32) | (uint)cy;
            if (!chunkCache.TryGetValue(key, out WorldChunk chunk))
            {
                chunk = GenerateChunk(cx, cy);
                chunkCache[key] = chunk;
            }

            Vec2 pos = new Vec2(tx + 0.5f, ty + 0.5f);
            for (int i = 0; i < chunk.StaticProps.Length; i++)
            {
                StaticPropPlacement p = chunk.StaticProps[i];
                if (!p.IsSolid)
                {
                    continue;
                }

                Vec2 c = p.ColliderCenter;
                float dx = MathF.Abs(pos.X - c.X);
                float dy = MathF.Abs(pos.Y - c.Y);
                if (dx <= p.ColliderHalfExtents.X + 0.65f && dy <= p.ColliderHalfExtents.Y + 0.65f)
                {
                    return false;
                }
            }

            return true;
        }

        private Vec2 FindAnyWalkableSandTile(Dictionary<long, WorldChunk> chunkCache)
        {
            for (int ty = _config.MinTileY + 2; ty < _config.MaxTileY - 2; ty++)
            {
                for (int tx = _config.MinTileX + 2; tx < _config.MaxTileX - 2; tx++)
                {
                    TileData td = SampleTile(tx, ty);
                    if (td.Biome == BiomeType.CoastalBeach && !td.IsSolid)
                    {
                        if (IsValidCoastalSpawnTile(tx, ty, chunkCache))
                        {
                            return new Vec2(tx + 0.5f, ty + 0.5f);
                        }
                    }
                }
            }

            return Vec2.Zero;
        }

        private float EvaluateHotspotRadiation(float nx, float ny)
        {
            float maxRad = 0f;
            for (int i = 0; i < _hotspots.Length; i++)
            {
                RadiationHotspot h = _hotspots[i];
                float dx = nx - h.NormX;
                float dy = ny - h.NormY;
                float d = MathF.Sqrt((dx * dx) + (dy * dy));
                if (d < h.RadiusNorm)
                {
                    float t = 1.0f - (d / h.RadiusNorm);
                    float rad = 5.0f + (t * (h.PeakRadPerSec - 5.0f));
                    if (rad > maxRad)
                    {
                        maxRad = rad;
                    }
                }
            }

            return maxRad;
        }

        private bool IsOnAsphaltHighway(float nx, float ny, float r)
        {
            if (r < 0.24f || r > 0.71f)
            {
                return false;
            }

            // Ring highway at r ~ 0.55.
            float ringWobble = _roadNoise.Fbm(nx * 3.0f, ny * 3.0f, 2, 2.0f, 0.5f) * 0.032f;
            if (MathF.Abs(r - (0.55f + ringWobble)) < 0.015f)
            {
                return true;
            }

            // Arterial spokes from coast to crater edge.
            float angle = MathF.Atan2(ny, nx);
            float spokeWobble = _roadNoise.Noise(nx * 4.5f, ny * 4.5f) * 0.040f;
            for (int i = 0; i < _arterialAngles.Length; i++)
            {
                float diff = WrapAngleDiff(angle, _arterialAngles[i] + spokeWobble);
                float arcDist = MathF.Abs(diff) * r;
                if (arcDist < 0.015f)
                {
                    return true;
                }
            }

            return false;
        }

        private bool IsOnDirtRoad(float nx, float ny, float r)
        {
            if (r < 0.28f || r > 0.72f)
            {
                return false;
            }

            float angle = MathF.Atan2(ny, nx);
            float wobble = _roadNoise.Noise(nx * 5.5f, ny * 5.5f) * 0.055f;
            for (int i = 0; i < _dirtTrailAngles.Length; i++)
            {
                float diff = WrapAngleDiff(angle, _dirtTrailAngles[i] + wobble);
                float arcDist = MathF.Abs(diff) * r;
                if (arcDist < 0.014f)
                {
                    return true;
                }
            }

            return false;
        }

        private static float WrapAngleDiff(float a, float b)
        {
            float diff = (a - b) % (MathF.PI * 2f);
            if (diff > MathF.PI) diff -= MathF.PI * 2f;
            if (diff < -MathF.PI) diff += MathF.PI * 2f;
            return diff;
        }

        private static bool HasAdjacentOccupied(bool[] occupied, int size, int lx, int ly)
        {
            for (int dy = -1; dy <= 1; dy++)
            {
                int ny = ly + dy;
                if (ny < 0 || ny >= size) continue;
                for (int dx = -1; dx <= 1; dx++)
                {
                    int nx = lx + dx;
                    if (nx < 0 || nx >= size) continue;
                    if (occupied[(ny * size) + nx])
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private static bool TryCreatePropForTile(
            TileData td,
            Vec2 pos,
            float roll,
            DeterministicRng rng,
            out StaticPropPlacement prop)
        {
            switch (td.Biome)
            {
                case BiomeType.DeepOcean:
                case BiomeType.ShallowCoast:
                    if (roll < 0.008f)
                    {
                        prop = new StaticPropPlacement(PropKind.SeaRock, pos, new Vec2(0.45f, 0.35f), Vec2.Zero, true, false);
                        return true;
                    }
                    break;

                case BiomeType.CoastalBeach:
                    if (roll < 0.012f)
                    {
                        prop = new StaticPropPlacement(PropKind.CoastalRock, pos, new Vec2(0.42f, 0.32f), Vec2.Zero, true, false);
                        return true;
                    }
                    if (roll < 0.024f)
                    {
                        prop = new StaticPropPlacement(PropKind.Driftwood, pos, new Vec2(0.40f, 0.22f), Vec2.Zero, false, false);
                        return true;
                    }
                    if (roll < 0.028f)
                    {
                        prop = new StaticPropPlacement(PropKind.WreckedBoat, pos, new Vec2(0.85f, 0.45f), Vec2.Zero, true, false);
                        return true;
                    }
                    if (roll < 0.031f)
                    {
                        prop = new StaticPropPlacement(PropKind.ShelterCampfire, pos, new Vec2(0.35f, 0.30f), Vec2.Zero, true, false);
                        return true;
                    }
                    break;

                case BiomeType.CoastalGrass:
                    if (roll < 0.024f)
                    {
                        prop = new StaticPropPlacement(PropKind.CoastalPine, pos, new Vec2(0.28f, 0.24f), new Vec2(0f, -0.35f), true, true);
                        return true;
                    }
                    if (roll < 0.044f)
                    {
                        prop = new StaticPropPlacement(PropKind.CoastalPalm, pos, new Vec2(0.26f, 0.22f), new Vec2(0f, -0.35f), true, true);
                        return true;
                    }
                    if (roll < 0.058f)
                    {
                        prop = new StaticPropPlacement(PropKind.DeadTree, pos, new Vec2(0.26f, 0.22f), new Vec2(0f, -0.30f), true, true);
                        return true;
                    }
                    if (roll < 0.063f)
                    {
                        prop = new StaticPropPlacement(PropKind.AbandonedHouse, pos, new Vec2(1.05f, 0.80f), Vec2.Zero, true, false);
                        return true;
                    }
                    if (roll < 0.067f)
                    {
                        prop = new StaticPropPlacement(PropKind.AbandonedShack, pos, new Vec2(0.95f, 0.75f), Vec2.Zero, true, false);
                        return true;
                    }
                    if (roll < 0.071f)
                    {
                        prop = new StaticPropPlacement(PropKind.WreckedCar, pos, new Vec2(0.88f, 0.46f), Vec2.Zero, true, false);
                        return true;
                    }
                    if (roll < 0.076f)
                    {
                        prop = new StaticPropPlacement(PropKind.SpikeTrap, pos, new Vec2(0.30f, 0.30f), Vec2.Zero, false, false);
                        return true;
                    }
                    break;

                case BiomeType.UrbanRuins:
                    if (roll < 0.018f)
                    {
                        prop = new StaticPropPlacement(PropKind.AbandonedHouse, pos, new Vec2(1.05f, 0.80f), Vec2.Zero, true, false);
                        return true;
                    }
                    if (roll < 0.028f)
                    {
                        prop = new StaticPropPlacement(PropKind.AbandonedShack, pos, new Vec2(0.95f, 0.75f), Vec2.Zero, true, false);
                        return true;
                    }
                    if (roll < 0.042f)
                    {
                        prop = new StaticPropPlacement(PropKind.WreckedCar, pos, new Vec2(0.88f, 0.46f), Vec2.Zero, true, false);
                        return true;
                    }
                    if (roll < 0.050f)
                    {
                        prop = new StaticPropPlacement(PropKind.SandbagBarricade, pos, new Vec2(0.72f, 0.34f), Vec2.Zero, true, false);
                        return true;
                    }
                    if (roll < 0.066f)
                    {
                        prop = new StaticPropPlacement(PropKind.RustedBarrel, pos, new Vec2(0.30f, 0.28f), Vec2.Zero, true, false);
                        return true;
                    }
                    break;

                case BiomeType.IndustrialWasteland:
                    if (roll < 0.018f)
                    {
                        prop = new StaticPropPlacement(PropKind.ShippingContainer, pos, new Vec2(1.10f, 0.55f), Vec2.Zero, true, false);
                        return true;
                    }
                    if (roll < 0.030f)
                    {
                        prop = new StaticPropPlacement(PropKind.WreckedCar, pos, new Vec2(0.88f, 0.46f), Vec2.Zero, true, false);
                        return true;
                    }
                    if (roll < 0.048f)
                    {
                        prop = new StaticPropPlacement(PropKind.RadiationBarrel, pos, new Vec2(0.30f, 0.28f), Vec2.Zero, true, false);
                        return true;
                    }
                    if (roll < 0.058f)
                    {
                        prop = new StaticPropPlacement(PropKind.MilitaryCrate, pos, new Vec2(0.45f, 0.35f), Vec2.Zero, true, false);
                        return true;
                    }
                    if (roll < 0.068f)
                    {
                        prop = new StaticPropPlacement(PropKind.DeadTree, pos, new Vec2(0.26f, 0.22f), new Vec2(0f, -0.30f), true, true);
                        return true;
                    }
                    break;

                case BiomeType.RadiationZone:
                    if (roll < 0.028f)
                    {
                        prop = new StaticPropPlacement(PropKind.DeadTree, pos, new Vec2(0.26f, 0.22f), new Vec2(0f, -0.30f), true, true);
                        return true;
                    }
                    if (roll < 0.054f)
                    {
                        prop = new StaticPropPlacement(PropKind.RadiationBarrel, pos, new Vec2(0.30f, 0.28f), Vec2.Zero, true, false);
                        return true;
                    }
                    if (roll < 0.072f)
                    {
                        prop = new StaticPropPlacement(PropKind.CraterDebris, pos, new Vec2(0.42f, 0.35f), Vec2.Zero, true, false);
                        return true;
                    }
                    break;
            }

            _ = rng;
            prop = default;
            return false;
        }

        private static void GenerateSpawnAnchorsForChunk(
            int originTileX,
            int originTileY,
            int size,
            TileData[] tiles,
            bool[] occupied,
            DeterministicRng rng,
            List<ChunkSpawnAnchor> anchors)
        {
            var freeWalkable = new List<int>(64);
            for (int i = 0; i < tiles.Length; i++)
            {
                if (!tiles[i].IsSolid && !occupied[i])
                {
                    freeWalkable.Add(i);
                }
            }

            if (freeWalkable.Count < 8)
            {
                return;
            }

            float coverage = (float)freeWalkable.Count / (size * size);
            int mutantTarget = coverage > 0.5f ? rng.NextInt(1, 4) : (rng.NextBool(coverage) ? 1 : 0);
            int lootTarget = coverage > 0.4f ? rng.NextInt(1, 3) : (rng.NextBool(coverage) ? 1 : 0);

            for (int m = 0; m < mutantTarget && freeWalkable.Count > 0; m++)
            {
                int pickIdx = rng.NextInt(freeWalkable.Count);
                int tileIdx = freeWalkable[pickIdx];
                freeWalkable.RemoveAt(pickIdx);

                int lx = tileIdx % size;
                int ly = tileIdx / size;
                Vec2 pos = new Vec2(originTileX + lx + 0.5f, originTileY + ly + 0.5f);
                MutantKind kind = PickMutantKind(tiles[tileIdx].Biome, rng);
                anchors.Add(new ChunkSpawnAnchor(EntityKind.Mutant, (byte)kind, pos, 0));
            }

            for (int l = 0; l < lootTarget && freeWalkable.Count > 0; l++)
            {
                int pickIdx = rng.NextInt(freeWalkable.Count);
                int tileIdx = freeWalkable[pickIdx];
                freeWalkable.RemoveAt(pickIdx);

                int lx = tileIdx % size;
                int ly = tileIdx / size;
                Vec2 pos = new Vec2(originTileX + lx + 0.5f, originTileY + ly + 0.5f);
                PickLootForBiome(tiles[tileIdx].Biome, rng, out LootKind lootKind, out byte extraSubType);
                anchors.Add(new ChunkSpawnAnchor(EntityKind.Loot, (byte)lootKind, pos, extraSubType));
            }
        }

        private static MutantKind PickMutantKind(BiomeType biome, DeterministicRng rng)
        {
            float r = rng.NextFloat();
            switch (biome)
            {
                case BiomeType.CoastalBeach:
                    return r < 0.72f ? MutantKind.Walker : MutantKind.Runner;

                case BiomeType.CoastalGrass:
                    if (r < 0.55f) return MutantKind.Walker;
                    if (r < 0.88f) return MutantKind.Runner;
                    return MutantKind.MilitaryZombie;

                case BiomeType.UrbanRuins:
                    if (r < 0.40f) return MutantKind.Walker;
                    if (r < 0.75f) return MutantKind.Runner;
                    return MutantKind.MilitaryZombie;

                case BiomeType.IndustrialWasteland:
                    if (r < 0.25f) return MutantKind.Walker;
                    if (r < 0.50f) return MutantKind.Runner;
                    if (r < 0.85f) return MutantKind.MilitaryZombie;
                    return MutantKind.IrradiatedBrute;

                case BiomeType.RadiationZone:
                    if (r < 0.60f) return MutantKind.IrradiatedBrute;
                    if (r < 0.85f) return MutantKind.MilitaryZombie;
                    return MutantKind.Runner;

                default:
                    return MutantKind.Walker;
            }
        }

        private static void PickLootForBiome(BiomeType biome, DeterministicRng rng, out LootKind lootKind, out byte extraSubType)
        {
            float r = rng.NextFloat();
            extraSubType = 0;
            switch (biome)
            {
                case BiomeType.CoastalBeach:
                    if (r < 0.30f) { lootKind = LootKind.ResourceCrate; }
                    else if (r < 0.50f) { lootKind = LootKind.Bandage; }
                    else if (r < 0.70f) { lootKind = LootKind.WaterBottle; }
                    else if (r < 0.85f) { lootKind = LootKind.Ration; }
                    else { lootKind = LootKind.WeaponPickup; extraSubType = rng.NextBool(0.6f) ? WeaponCatalog.SlotPistol : WeaponCatalog.SlotShotgun; }
                    break;

                case BiomeType.CoastalGrass:
                    if (r < 0.25f) { lootKind = LootKind.ResourceCrate; }
                    else if (r < 0.42f) { lootKind = LootKind.Bandage; }
                    else if (r < 0.58f) { lootKind = LootKind.WaterBottle; }
                    else if (r < 0.72f) { lootKind = LootKind.Ration; }
                    else if (r < 0.88f) { lootKind = LootKind.WeaponPickup; extraSubType = WeaponCatalog.SlotShotgun; }
                    else { lootKind = LootKind.Medkit; }
                    break;

                case BiomeType.UrbanRuins:
                    if (r < 0.22f) { lootKind = LootKind.ResourceCrate; }
                    else if (r < 0.40f) { lootKind = LootKind.Medkit; }
                    else if (r < 0.55f) { lootKind = LootKind.Bandage; }
                    else if (r < 0.68f) { lootKind = LootKind.WaterBottle; }
                    else if (r < 0.90f)
                    {
                        lootKind = LootKind.WeaponPickup;
                        extraSubType = rng.NextBool(0.65f) ? WeaponCatalog.SlotRifle : WeaponCatalog.SlotHuntingRifle;
                    }
                    else { lootKind = LootKind.Ration; }
                    break;

                case BiomeType.IndustrialWasteland:
                    if (r < 0.28f) { lootKind = LootKind.Medkit; }
                    else if (r < 0.58f)
                    {
                        lootKind = LootKind.WeaponPickup;
                        extraSubType = rng.NextBool(0.55f) ? WeaponCatalog.SlotRifle : WeaponCatalog.SlotHuntingRifle;
                    }
                    else if (r < 0.78f) { lootKind = LootKind.AntiRad; }
                    else if (r < 0.90f) { lootKind = LootKind.Bandage; }
                    else { lootKind = LootKind.ResourceCrate; }
                    break;

                case BiomeType.RadiationZone:
                    if (r < 0.40f) { lootKind = LootKind.AntiRad; }
                    else if (r < 0.65f) { lootKind = LootKind.Medkit; }
                    else if (r < 0.85f) { lootKind = LootKind.WeaponPickup; extraSubType = WeaponCatalog.SlotHuntingRifle; }
                    else { lootKind = LootKind.ResourceCrate; }
                    break;

                default:
                    lootKind = LootKind.ResourceCrate;
                    break;
            }
        }

        private static float Clamp01(float v)
        {
            if (v < 0f) return 0f;
            if (v > 1f) return 1f;
            return v;
        }
    }
}
