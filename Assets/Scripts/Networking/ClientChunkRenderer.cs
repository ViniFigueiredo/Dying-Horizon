using System.Collections.Generic;
using DyingHorizon.Shared.World;
using UnityEngine;
using UnityEngine.Tilemaps;
using WorldTileData = DyingHorizon.Shared.World.TileData;

namespace DyingHorizon.Client
{
    public sealed class ClientChunkRenderer : MonoBehaviour
    {
        private sealed class LoadedChunkVisual
        {
            public int ChunkX;
            public int ChunkY;
            public int OriginTileX;
            public int OriginTileY;
            public int ChunkSize;
            public readonly List<GameObject> Props = new List<GameObject>(32);
        }

        [Header("Tilemap Layers")]
        public Tilemap groundTilemap;
        public Tilemap oceanTilemap;
        public Tilemap waveFoamTilemap;
        public Tilemap decoTilemap;
        public Transform propsContainer;

        [Header("Terrain Tiles")]
        public TileBase grassPrimaryTile;
        public TileBase grassVariantTile;
        public TileBase sandCoastalHqTile;
        public TileBase oceanDeepHqTile;
        public TileBase asphaltRoadHqTile;
        public TileBase dirtRoadHqTile;
        public TileBase urbanConcreteHqTile;
        public TileBase industrialMetalHqTile;
        public TileBase radiationCraterHqTile;

        [Header("Terrain Transitions")]
        public TileBase[] oceanSandHqWangTiles = new TileBase[16];
        public TileBase[] sandGrassHqWangTiles = new TileBase[16];
        public TileBase[] grassDirtHqWangTiles = new TileBase[16];
        public TileBase[] grassAsphaltHqWangTiles = new TileBase[16];
        public TileBase[] urbanRadiationHqWangTiles = new TileBase[16];

        [Header("Ocean & Fallbacks")]
        public TileBase oceanAnimatedTile;
        public TileBase oceanFoamAnimatedTile;
        public TileBase oceanBarrierTile;
        public TileBase[] oceanBeachTiles = new TileBase[16];
        public TileBase[] beachGrassTiles = new TileBase[16];
        public TileBase[] dirtGrassTiles = new TileBase[16];
        public TileBase rulePraiaAreia;
        public TileBase ruleVegetacaoCosteira;
        public TileBase ruleTrilhaTerra;
        public TileBase ruinsFloorTile;
        public TileBase industrialFloorTile;
        public TileBase radiationGroundTile;
        public TileBase[] ruinsRadiationWangTiles = new TileBase[16];

        [Header("Raw Tile Sprites")]
        public Sprite ruinsFloorSprite;
        public Sprite industrialFloorSprite;
        public Sprite radiationGroundSprite;

        [Header("Deco Tiles")]
        public TileBase driftwoodTile;
        public TileBase spikeTrapTile;

        [Header("Structures & Props")]
        public Sprite militaryTentSprite;
        public Sprite abandonedHouseSprite;
        public Sprite sandbagBarricadeSprite;
        public Sprite wreckedCarSprite;
        public Sprite pineTreeHqSprite;
        public Sprite deadTreeHqSprite;
        public Sprite militaryCrateSprite;
        public Sprite radiationBarrelSprite;

        [Header("Legacy Props")]
        public Sprite campfireSprite;
        public Sprite wreckedBoatSprite;
        public Sprite abandonedShackSprite;
        public Sprite rustedCarSprite;
        public Sprite coastalPalmSprite;
        public Sprite deadTreeSprite;
        public Sprite coastalPineSprite;
        public Sprite coastalRockSprite;
        public Sprite seaRockSprite;
        public Sprite rustedBarrelSprite;
        public Sprite driftwoodSprite;
        public Sprite spikeTrapSprite;

        private WorldGenerator _generator;
        private WorldCollision _collision;
        private WorldConfig _config;
        private int _chunkRadius = 2;
        private int _centerChunkX = int.MinValue;
        private int _centerChunkY = int.MinValue;

        private readonly Dictionary<long, LoadedChunkVisual> _loadedChunks = new Dictionary<long, LoadedChunkVisual>(32);
        private readonly List<long> _unloadScratch = new List<long>(16);
        private readonly Stack<GameObject> _propPool = new Stack<GameObject>(128);
        private WorldTileData[] _cornerScratch;

        // Runtime-generated Tile fallbacks when generated .asset tiles haven't been created yet.
        private Tile _runtimeRuinsTile;
        private Tile _runtimeIndustrialTile;
        private Tile _runtimeRadiationTile;
        private readonly List<Tile> _ownedRuntimeTiles = new List<Tile>(4);

        public int LoadedChunkCount => _loadedChunks.Count;

        public void Initialize(WorldGenerator generator, WorldCollision collision, int chunkRadius = 2)
        {
            ClearAll();
            _generator = generator;
            _collision = collision;
            _config = generator != null ? generator.Config : WorldConfig.Default;
            _chunkRadius = Mathf.Clamp(chunkRadius, 1, 4);
            _centerChunkX = int.MinValue;
            _centerChunkY = int.MinValue;

            EnsureRuntimeFallbackTiles();
            EnsurePropsContainer();
            EnsureDualGridAlignment();
        }

        public void UpdateAroundWorldPosition(Vector2 worldPos)
        {
            if (_generator == null || groundTilemap == null || oceanTilemap == null)
            {
                return;
            }

            int tx = Mathf.FloorToInt(worldPos.x);
            int ty = Mathf.FloorToInt(worldPos.y);
            int cx;
            int cy;
            if (!_config.TileToChunk(tx, ty, out cx, out cy, out _, out _))
            {
                cx = Mathf.Clamp((tx - _config.MinTileX) / _config.ChunkSize, 0, _config.ChunksX - 1);
                cy = Mathf.Clamp((ty - _config.MinTileY) / _config.ChunkSize, 0, _config.ChunksY - 1);
            }

            if (cx == _centerChunkX && cy == _centerChunkY && _loadedChunks.Count > 0)
            {
                return;
            }

            _centerChunkX = cx;
            _centerChunkY = cy;
            StreamWindow(cx, cy);
        }

        public void ClearAll()
        {
            foreach (KeyValuePair<long, LoadedChunkVisual> kvp in _loadedChunks)
            {
                ReturnPropsToPool(kvp.Value);
            }

            _loadedChunks.Clear();
            _centerChunkX = int.MinValue;
            _centerChunkY = int.MinValue;

            if (groundTilemap != null) groundTilemap.ClearAllTiles();
            if (oceanTilemap != null) oceanTilemap.ClearAllTiles();
            if (waveFoamTilemap != null) waveFoamTilemap.ClearAllTiles();
            if (decoTilemap != null) decoTilemap.ClearAllTiles();
        }

        private void OnDestroy()
        {
            for (int i = 0; i < _ownedRuntimeTiles.Count; i++)
            {
                if (_ownedRuntimeTiles[i] != null)
                {
                    Destroy(_ownedRuntimeTiles[i]);
                }
            }
            _ownedRuntimeTiles.Clear();
        }

        private void StreamWindow(int centerCx, int centerCy)
        {
            int minCx = Mathf.Max(0, centerCx - _chunkRadius);
            int maxCx = Mathf.Min(_config.ChunksX - 1, centerCx + _chunkRadius);
            int minCy = Mathf.Max(0, centerCy - _chunkRadius);
            int maxCy = Mathf.Min(_config.ChunksY - 1, centerCy + _chunkRadius);

            _unloadScratch.Clear();
            foreach (KeyValuePair<long, LoadedChunkVisual> kvp in _loadedChunks)
            {
                LoadedChunkVisual v = kvp.Value;
                if (v.ChunkX < minCx || v.ChunkX > maxCx || v.ChunkY < minCy || v.ChunkY > maxCy)
                {
                    _unloadScratch.Add(kvp.Key);
                }
            }

            for (int i = 0; i < _unloadScratch.Count; i++)
            {
                long key = _unloadScratch[i];
                if (_loadedChunks.TryGetValue(key, out LoadedChunkVisual chunkVis))
                {
                    UnloadChunkVisual(chunkVis);
                    _loadedChunks.Remove(key);
                }
            }

            for (int cy = minCy; cy <= maxCy; cy++)
            {
                for (int cx = minCx; cx <= maxCx; cx++)
                {
                    long key = PackChunkKey(cx, cy);
                    if (!_loadedChunks.ContainsKey(key))
                    {
                        LoadChunkVisual(cx, cy, key);
                    }
                }
            }
        }

        private void LoadChunkVisual(int chunkX, int chunkY, long key)
        {
            WorldChunk chunk = _collision != null
                ? _collision.GetOrLoadChunk(chunkX, chunkY)
                : _generator.GenerateChunk(chunkX, chunkY);

            if (chunk == null)
            {
                return;
            }

            int size = chunk.ChunkSize;
            int ox = chunk.OriginTileX;
            int oy = chunk.OriginTileY;

            var visual = new LoadedChunkVisual
            {
                ChunkX = chunkX,
                ChunkY = chunkY,
                OriginTileX = ox,
                OriginTileY = oy,
                ChunkSize = size
            };

            TileBase deepOceanTile = oceanDeepHqTile != null
                ? oceanDeepHqTile
                : (oceanAnimatedTile != null ? oceanAnimatedTile : GetWangTile(oceanBeachTiles, 0, null));

            TileBase sandSolidTile = sandCoastalHqTile != null
                ? sandCoastalHqTile
                : GetWangTile(oceanBeachTiles, 15, GetWangTile(beachGrassTiles, 0, rulePraiaAreia));

            TileBase grassATile = grassPrimaryTile != null
                ? grassPrimaryTile
                : GetWangTile(beachGrassTiles, 15, GetWangTile(dirtGrassTiles, 15, ruleVegetacaoCosteira ?? sandSolidTile));
            TileBase grassBTile = grassVariantTile != null ? grassVariantTile : grassATile;

            TileBase dirtSolidTile = dirtRoadHqTile != null
                ? dirtRoadHqTile
                : GetWangTile(dirtGrassTiles, 0, ruleTrilhaTerra ?? sandSolidTile);

            TileBase asphaltSolidTile = asphaltRoadHqTile != null ? asphaltRoadHqTile : dirtSolidTile;
            TileBase ruinsTile = urbanConcreteHqTile != null ? urbanConcreteHqTile : (ruinsFloorTile != null ? ruinsFloorTile : _runtimeRuinsTile);
            TileBase industrialTile = industrialMetalHqTile != null ? industrialMetalHqTile : (industrialFloorTile != null ? industrialFloorTile : _runtimeIndustrialTile);
            TileBase radiationTile = radiationCraterHqTile != null ? radiationCraterHqTile : (radiationGroundTile != null ? radiationGroundTile : _runtimeRadiationTile);

            int stride = size + 1;
            int requiredCorners = stride * stride;
            if (_cornerScratch == null || _cornerScratch.Length < requiredCorners)
            {
                _cornerScratch = new WorldTileData[requiredCorners];
            }

            for (int cy = 0; cy < size; cy++)
            {
                int rowOffset = cy * stride;
                for (int cx = 0; cx < size; cx++)
                {
                    _cornerScratch[rowOffset + cx] = chunk.GetTile(cx, cy);
                }

                _cornerScratch[rowOffset + size] = _generator.SampleTile(ox + size, oy + cy);
            }

            int topRowOffset = size * stride;
            for (int cx = 0; cx <= size; cx++)
            {
                _cornerScratch[topRowOffset + cx] = _generator.SampleTile(ox + cx, oy + size);
            }

            for (int ly = 0; ly < size; ly++)
            {
                int row0 = ly * stride;
                int row1 = (ly + 1) * stride;
                for (int lx = 0; lx < size; lx++)
                {
                    int wx = ox + lx;
                    int wy = oy + ly;
                    Vector3Int cell = new Vector3Int(wx, wy, 0);

                    WorldTileData sw = _cornerScratch[row0 + lx];
                    WorldTileData se = _cornerScratch[row0 + lx + 1];
                    WorldTileData nw = _cornerScratch[row1 + lx];
                    WorldTileData ne = _cornerScratch[row1 + lx + 1];

                    TileBase grassVariant = PickDeterministicGrassVariant(wx, wy, grassATile, grassBTile);

                    PaintDualGridCell(
                        cell,
                        in sw,
                        in se,
                        in nw,
                        in ne,
                        deepOceanTile,
                        sandSolidTile,
                        grassVariant,
                        dirtSolidTile,
                        asphaltSolidTile,
                        ruinsTile,
                        industrialTile,
                        radiationTile);
                }
            }

            StaticPropPlacement[] props = chunk.StaticProps;
            for (int i = 0; i < props.Length; i++)
            {
                StaticPropPlacement p = props[i];
                if (p.Kind == PropKind.Driftwood && driftwoodTile != null && decoTilemap != null)
                {
                    decoTilemap.SetTile(new Vector3Int(Mathf.FloorToInt(p.Position.X), Mathf.FloorToInt(p.Position.Y), 0), driftwoodTile);
                    continue;
                }

                if (p.Kind == PropKind.SpikeTrap && spikeTrapTile != null && decoTilemap != null)
                {
                    decoTilemap.SetTile(new Vector3Int(Mathf.FloorToInt(p.Position.X), Mathf.FloorToInt(p.Position.Y), 0), spikeTrapTile);
                    continue;
                }

                WorldTileData hostTile = _generator.SampleTile(Mathf.FloorToInt(p.Position.X), Mathf.FloorToInt(p.Position.Y));
                Sprite sprite = ResolvePropSprite(p.Kind, hostTile.Biome, out Color tint, out float scale);
                if (sprite == null)
                {
                    continue;
                }

                bool bottomPivoted = sprite.rect.height > 0f && (sprite.pivot.y / sprite.rect.height) < 0.20f;
                float yBaseShift = bottomPivoted ? -0.35f : 0f;

                GameObject propGO = AcquirePropFromPool();
                propGO.name = "Prop_" + p.Kind;
                propGO.transform.position = new Vector3(p.Position.X, p.Position.Y + yBaseShift, 0f);
                propGO.transform.localScale = new Vector3(scale, scale, 1f);

                SpriteRenderer sr = propGO.GetComponent<SpriteRenderer>();
                sr.sprite = sprite;
                sr.color = tint;

                ClientYSort2D ysort = propGO.GetComponent<ClientYSort2D>();
                ysort.isStatic = true;
                ysort.pivotOffsetY = bottomPivoted
                    ? 0.08f
                    : (p.HasCanopy ? -0.75f : (-p.ColliderHalfExtents.Y * 0.9f));
                ysort.UpdateSortOrder();

                ClientCanopyFader2D fader = propGO.GetComponent<ClientCanopyFader2D>();
                bool isTreeCanopy = p.HasCanopy || p.Kind == PropKind.CoastalPine || p.Kind == PropKind.DeadTree || p.Kind == PropKind.CoastalPalm;
                fader.enabled = isTreeCanopy;
                if (isTreeCanopy)
                {
                    fader.canopyOffset = bottomPivoted ? new Vector2(0f, 1.10f) : new Vector2(0f, 0.35f);
                    fader.canopyRadius = 1.05f;
                }

                propGO.SetActive(true);
                visual.Props.Add(propGO);
            }

            _loadedChunks[key] = visual;
        }

        private void PaintDualGridCell(
            Vector3Int cell,
            in WorldTileData sw,
            in WorldTileData se,
            in WorldTileData nw,
            in WorldTileData ne,
            TileBase deepOceanTile,
            TileBase sandSolidTile,
            TileBase grassTile,
            TileBase dirtSolidTile,
            TileBase asphaltSolidTile,
            TileBase ruinsTile,
            TileBase industrialTile,
            TileBase radiationTile)
        {
            bool swWater = IsWaterTile(sw.Tile);
            bool seWater = IsWaterTile(se.Tile);
            bool nwWater = IsWaterTile(nw.Tile);
            bool neWater = IsWaterTile(ne.Tile);

            if (swWater || seWater || nwWater || neWater)
            {
                int hqMask = ComputeHqWangMask(!nwWater, !neWater, !seWater, !swWater);
                if (hqMask == 0)
                {
                    oceanTilemap.SetTile(cell, deepOceanTile);
                    if (oceanDeepHqTile == null &&
                        (sw.HasFoam || se.HasFoam || nw.HasFoam || ne.HasFoam) &&
                        waveFoamTilemap != null &&
                        oceanFoamAnimatedTile != null)
                    {
                        waveFoamTilemap.SetTile(cell, oceanFoamAnimatedTile);
                    }
                }
                else if (HasWang16(oceanSandHqWangTiles))
                {
                    groundTilemap.SetTile(cell, GetWangTile(oceanSandHqWangTiles, hqMask, sandSolidTile));
                }
                else
                {
                    int legacyMask = ((nwWater ? 0 : 1) << 3) | ((neWater ? 0 : 1) << 2) | ((swWater ? 0 : 1) << 1) | (seWater ? 0 : 1);
                    groundTilemap.SetTile(cell, GetWangTile(oceanBeachTiles, legacyMask, sandSolidTile));
                }

                return;
            }

            bool swSand = sw.Tile == TileType.Sand;
            bool seSand = se.Tile == TileType.Sand;
            bool nwSand = nw.Tile == TileType.Sand;
            bool neSand = ne.Tile == TileType.Sand;

            if (swSand || seSand || nwSand || neSand)
            {
                int hqMask = ComputeHqWangMask(!nwSand, !neSand, !seSand, !swSand);
                if (hqMask == 0)
                {
                    groundTilemap.SetTile(cell, sandSolidTile);
                }
                else if (HasWang16(sandGrassHqWangTiles))
                {
                    groundTilemap.SetTile(cell, GetWangTile(sandGrassHqWangTiles, hqMask, sandSolidTile));
                }
                else
                {
                    int legacyMask = ((nwSand ? 0 : 1) << 3) | ((neSand ? 0 : 1) << 2) | ((swSand ? 0 : 1) << 1) | (seSand ? 0 : 1);
                    groundTilemap.SetTile(cell, GetWangTile(beachGrassTiles, legacyMask, sandSolidTile));
                }

                return;
            }

            bool swAsphalt = sw.Tile == TileType.AsphaltRoad;
            bool seAsphalt = se.Tile == TileType.AsphaltRoad;
            bool nwAsphalt = nw.Tile == TileType.AsphaltRoad;
            bool neAsphalt = ne.Tile == TileType.AsphaltRoad;

            if (swAsphalt || seAsphalt || nwAsphalt || neAsphalt)
            {
                int hqMask = ComputeHqWangMask(nwAsphalt, neAsphalt, seAsphalt, swAsphalt);
                if (hqMask == 15)
                {
                    groundTilemap.SetTile(cell, asphaltSolidTile);
                }
                else if (HasWang16(grassAsphaltHqWangTiles))
                {
                    groundTilemap.SetTile(cell, GetWangTile(grassAsphaltHqWangTiles, hqMask, asphaltSolidTile));
                }
                else
                {
                    groundTilemap.SetTile(cell, swAsphalt ? asphaltSolidTile : grassTile);
                }

                return;
            }

            if (IsGrassOrDirt(sw.Tile) && IsGrassOrDirt(se.Tile) && IsGrassOrDirt(nw.Tile) && IsGrassOrDirt(ne.Tile))
            {
                int hqMask = ComputeHqWangMask(
                    nw.Tile == TileType.DirtRoad,
                    ne.Tile == TileType.DirtRoad,
                    se.Tile == TileType.DirtRoad,
                    sw.Tile == TileType.DirtRoad);

                if (hqMask == 0)
                {
                    groundTilemap.SetTile(cell, grassTile);
                }
                else if (hqMask == 15)
                {
                    groundTilemap.SetTile(cell, dirtSolidTile);
                }
                else if (HasWang16(grassDirtHqWangTiles))
                {
                    groundTilemap.SetTile(cell, GetWangTile(grassDirtHqWangTiles, hqMask, dirtSolidTile));
                }
                else
                {
                    int legacyMask = ((nw.Tile == TileType.DirtRoad ? 0 : 1) << 3) |
                                     ((ne.Tile == TileType.DirtRoad ? 0 : 1) << 2) |
                                     ((sw.Tile == TileType.DirtRoad ? 0 : 1) << 1) |
                                     (se.Tile == TileType.DirtRoad ? 0 : 1);
                    groundTilemap.SetTile(cell, GetWangTile(dirtGrassTiles, legacyMask, dirtSolidTile));
                }

                return;
            }

            if (IsRuinsOrRadiation(sw.Tile) && IsRuinsOrRadiation(se.Tile) &&
                IsRuinsOrRadiation(nw.Tile) && IsRuinsOrRadiation(ne.Tile))
            {
                int hqMask = ComputeHqWangMask(
                    nw.Tile == TileType.RadiationGround,
                    ne.Tile == TileType.RadiationGround,
                    se.Tile == TileType.RadiationGround,
                    sw.Tile == TileType.RadiationGround);

                if (hqMask > 0 && hqMask < 15)
                {
                    if (HasWang16(urbanRadiationHqWangTiles))
                    {
                        groundTilemap.SetTile(cell, urbanRadiationHqWangTiles[hqMask]);
                        return;
                    }
                    if (HasWang16(ruinsRadiationWangTiles))
                    {
                        groundTilemap.SetTile(cell, ruinsRadiationWangTiles[hqMask]);
                        return;
                    }
                }
            }

            switch (sw.Tile)
            {
                case TileType.CoastalGrass:
                    groundTilemap.SetTile(cell, grassTile);
                    break;

                case TileType.DirtRoad:
                    groundTilemap.SetTile(cell, dirtSolidTile);
                    break;

                case TileType.AsphaltRoad:
                    groundTilemap.SetTile(cell, asphaltSolidTile);
                    break;

                case TileType.RuinsFloor:
                    groundTilemap.SetTile(cell, ruinsTile ?? dirtSolidTile);
                    break;

                case TileType.IndustrialFloor:
                    groundTilemap.SetTile(cell, industrialTile ?? dirtSolidTile);
                    break;

                case TileType.RadiationGround:
                    groundTilemap.SetTile(cell, radiationTile ?? dirtSolidTile);
                    break;

                default:
                    groundTilemap.SetTile(cell, sandSolidTile);
                    break;
            }
        }

        private void UnloadChunkVisual(LoadedChunkVisual visual)
        {
            int size = visual.ChunkSize;
            int ox = visual.OriginTileX;
            int oy = visual.OriginTileY;

            for (int ly = 0; ly < size; ly++)
            {
                for (int lx = 0; lx < size; lx++)
                {
                    Vector3Int cell = new Vector3Int(ox + lx, oy + ly, 0);
                    if (groundTilemap != null) groundTilemap.SetTile(cell, null);
                    if (oceanTilemap != null) oceanTilemap.SetTile(cell, null);
                    if (waveFoamTilemap != null) waveFoamTilemap.SetTile(cell, null);
                    if (decoTilemap != null) decoTilemap.SetTile(cell, null);
                }
            }

            ReturnPropsToPool(visual);
        }

        private void ReturnPropsToPool(LoadedChunkVisual visual)
        {
            for (int i = 0; i < visual.Props.Count; i++)
            {
                GameObject go = visual.Props[i];
                if (go != null)
                {
                    go.SetActive(false);
                    _propPool.Push(go);
                }
            }
            visual.Props.Clear();
        }

        private GameObject AcquirePropFromPool()
        {
            while (_propPool.Count > 0)
            {
                GameObject pooled = _propPool.Pop();
                if (pooled != null)
                {
                    return pooled;
                }
            }

            EnsurePropsContainer();
            GameObject go = new GameObject("PooledProp");
            go.transform.SetParent(propsContainer, false);
            go.AddComponent<SpriteRenderer>();
            go.AddComponent<ClientYSort2D>();
            ClientCanopyFader2D fader = go.AddComponent<ClientCanopyFader2D>();
            fader.enabled = false;
            return go;
        }

        private Sprite ResolvePropSprite(PropKind kind, BiomeType biome, out Color tint, out float scale)
        {
            tint = Color.white;
            scale = 1f;

            switch (kind)
            {
                case PropKind.MilitaryTent:
                    scale = 1.35f;
                    return militaryTentSprite != null ? militaryTentSprite : abandonedShackSprite;

                case PropKind.AbandonedHouse:
                    scale = 1.45f;
                    return abandonedHouseSprite != null ? abandonedHouseSprite : abandonedShackSprite;

                case PropKind.SandbagBarricade:
                    scale = 1.15f;
                    return sandbagBarricadeSprite != null ? sandbagBarricadeSprite : coastalRockSprite;

                case PropKind.WreckedCar:
                    scale = 1.20f;
                    return wreckedCarSprite != null ? wreckedCarSprite : rustedCarSprite;

                case PropKind.ShippingContainer:
                    scale = 1.30f;
                    tint = new Color(0.74f, 0.80f, 0.86f, 1f);
                    return militaryTentSprite != null ? militaryTentSprite : abandonedHouseSprite;

                case PropKind.MilitaryCrate:
                    scale = 0.95f;
                    return militaryCrateSprite != null ? militaryCrateSprite : rustedBarrelSprite;

                case PropKind.RadiationBarrel:
                    scale = 1.00f;
                    return radiationBarrelSprite != null ? radiationBarrelSprite : rustedBarrelSprite;

                case PropKind.CoastalPine:
                    scale = 1.12f;
                    return pineTreeHqSprite != null ? pineTreeHqSprite : (coastalPineSprite != null ? coastalPineSprite : coastalPalmSprite);

                case PropKind.DeadTree:
                    scale = 1.10f;
                    return deadTreeHqSprite != null ? deadTreeHqSprite : deadTreeSprite;

                case PropKind.SeaRock:
                    return seaRockSprite != null ? seaRockSprite : coastalRockSprite;

                case PropKind.CoastalRock:
                    return coastalRockSprite != null ? coastalRockSprite : seaRockSprite;

                case PropKind.Driftwood:
                    return driftwoodSprite;

                case PropKind.WreckedBoat:
                    return wreckedBoatSprite;

                case PropKind.ShelterCampfire:
                    return campfireSprite;

                case PropKind.CoastalPalm:
                    scale = 1.02f;
                    return pineTreeHqSprite != null ? pineTreeHqSprite : coastalPalmSprite;

                case PropKind.AbandonedShack:
                    scale = 1.25f;
                    return abandonedHouseSprite != null ? abandonedHouseSprite : abandonedShackSprite;

                case PropKind.RustedCar:
                    scale = 1.15f;
                    return wreckedCarSprite != null ? wreckedCarSprite : rustedCarSprite;

                case PropKind.RustedBarrel:
                    if ((biome == BiomeType.RadiationZone || biome == BiomeType.IndustrialWasteland) && radiationBarrelSprite != null)
                    {
                        return radiationBarrelSprite;
                    }
                    return rustedBarrelSprite != null ? rustedBarrelSprite : radiationBarrelSprite;

                case PropKind.SpikeTrap:
                    return spikeTrapSprite;

                case PropKind.CraterDebris:
                    tint = new Color(0.75f, 0.90f, 0.70f, 1f);
                    return coastalRockSprite != null ? coastalRockSprite : seaRockSprite;

                default:
                    return null;
            }
        }

        private static TileBase PickDeterministicGrassVariant(int wx, int wy, TileBase variantA, TileBase variantB)
        {
            if (variantB == null || variantB == variantA)
            {
                return variantA;
            }

            unchecked
            {
                uint h = (uint)((wx * 73856093) ^ (wy * 19349663) ^ 0x2C1B3C6D);
                h ^= h >> 16;
                h *= 0x85EBCA6Bu;
                h ^= h >> 13;
                return (h % 100u) < 38u ? variantB : variantA;
            }
        }

        // 2-corner Wang bitmask order: NW=1, NE=2, SE=4, SW=8.
        private static int ComputeHqWangMask(bool nw, bool ne, bool se, bool sw)
        {
            return (nw ? 1 : 0) | ((ne ? 1 : 0) << 1) | ((se ? 1 : 0) << 2) | ((sw ? 1 : 0) << 3);
        }

        private static bool HasWang16(TileBase[] tiles)
        {
            return tiles != null && tiles.Length >= 16 && tiles[1] != null && tiles[14] != null;
        }

        private static bool IsWaterTile(TileType t)
        {
            return t == TileType.Ocean || t == TileType.ShallowWater;
        }

        private static bool IsGrassOrDirt(TileType t)
        {
            return t == TileType.CoastalGrass || t == TileType.DirtRoad;
        }

        private static bool IsRuinsOrRadiation(TileType t)
        {
            return t == TileType.RuinsFloor || t == TileType.RadiationGround;
        }

        private static TileBase GetWangTile(TileBase[] tiles, int mask, TileBase fallback)
        {
            if (tiles != null && mask >= 0 && mask < tiles.Length && tiles[mask] != null)
            {
                return tiles[mask];
            }

            return fallback;
        }

        private void EnsureDualGridAlignment()
        {
            Vector3 dualOffset = new Vector3(0.5f, 0.5f, 0f);
            if (groundTilemap != null) groundTilemap.transform.localPosition = dualOffset;
            if (oceanTilemap != null) oceanTilemap.transform.localPosition = dualOffset;
            if (waveFoamTilemap != null) waveFoamTilemap.transform.localPosition = dualOffset;
            if (decoTilemap != null) decoTilemap.transform.localPosition = Vector3.zero;
        }

        private void EnsureRuntimeFallbackTiles()
        {
            if (ruinsFloorTile == null && urbanConcreteHqTile == null && _runtimeRuinsTile == null && ruinsFloorSprite != null)
            {
                _runtimeRuinsTile = CreateRuntimeTile(ruinsFloorSprite);
            }

            if (industrialFloorTile == null && industrialMetalHqTile == null && _runtimeIndustrialTile == null && industrialFloorSprite != null)
            {
                _runtimeIndustrialTile = CreateRuntimeTile(industrialFloorSprite);
            }

            if (radiationGroundTile == null && radiationCraterHqTile == null && _runtimeRadiationTile == null && radiationGroundSprite != null)
            {
                _runtimeRadiationTile = CreateRuntimeTile(radiationGroundSprite);
            }
        }

        private Tile CreateRuntimeTile(Sprite sprite)
        {
            Tile tile = ScriptableObject.CreateInstance<Tile>();
            tile.sprite = sprite;
            tile.colliderType = Tile.ColliderType.None;
            _ownedRuntimeTiles.Add(tile);
            return tile;
        }

        private void EnsurePropsContainer()
        {
            if (propsContainer == null)
            {
                GameObject go = new GameObject("Structures_And_Props");
                go.transform.SetParent(transform, false);
                propsContainer = go.transform;
            }
        }

        private static long PackChunkKey(int cx, int cy)
        {
            return ((long)cx << 32) | (uint)cy;
        }
    }
}
