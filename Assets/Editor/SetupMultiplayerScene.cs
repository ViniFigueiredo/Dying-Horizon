using System.Collections.Generic;
using System.IO;
using DyingHorizon.Client;
using TMPro;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEditor.U2D.Sprites;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem.UI;
using UnityEngine.SceneManagement;
using UnityEngine.Tilemaps;
using UnityEngine.UI;

public static class SetupMultiplayerScene
{
    private const string ScenePath = "Assets/Scenes/MultiplayerScene.unity";
    private const string ConfigAssetPath = "Assets/Settings/DefaultClientConfig.asset";
    private const string GeneratedTilesFolder = "Assets/Tilemaps/Generated";

    [MenuItem("DyingHorizon/Setup Multiplayer Client Scene")]
    public static void SetupMenu()
    {
        SetupScene(true);
    }

    public static void SetupScene(bool saveScene = true)
    {
        ConfigureGeneratedPixelAssets();

        Tile grassATile = CreateOrUpdateTileAsset("Assets/Sprites/Generated/Tiles/env_grass_dayz_a.png", GeneratedTilesFolder + "/tile_env_grass_dayz_a.asset");
        Tile grassBTile = CreateOrUpdateTileAsset("Assets/Sprites/Generated/Tiles/env_grass_dayz_b.png", GeneratedTilesFolder + "/tile_env_grass_dayz_b.asset");
        Tile sandHqTile = CreateOrUpdateTileAsset("Assets/Sprites/Generated/Tiles/env_sand_coastal_hq.png", GeneratedTilesFolder + "/tile_env_sand_coastal_hq.asset");
        Tile oceanHqTile = CreateOrUpdateTileAsset("Assets/Sprites/Generated/Tiles/env_ocean_deep_hq.png", GeneratedTilesFolder + "/tile_env_ocean_deep_hq.asset");
        Tile asphaltHqTile = CreateOrUpdateTileAsset("Assets/Sprites/Generated/Tiles/env_asphalt_road_hq.png", GeneratedTilesFolder + "/tile_env_asphalt_road_hq.asset");
        Tile dirtHqTile = CreateOrUpdateTileAsset("Assets/Sprites/Generated/Tiles/env_dirt_road_hq.png", GeneratedTilesFolder + "/tile_env_dirt_road_hq.asset");
        Tile urbanHqTile = CreateOrUpdateTileAsset("Assets/Sprites/Generated/Tiles/env_urban_concrete_hq.png", GeneratedTilesFolder + "/tile_env_urban_concrete_hq.asset");
        Tile industrialHqTile = CreateOrUpdateTileAsset("Assets/Sprites/Generated/Tiles/env_industrial_metal_hq.png", GeneratedTilesFolder + "/tile_env_industrial_metal_hq.asset");
        Tile radiationHqTile = CreateOrUpdateTileAsset("Assets/Sprites/Generated/Tiles/env_radiation_crater_hq.png", GeneratedTilesFolder + "/tile_env_radiation_crater_hq.asset");

        TileBase[] oceanSandHqWang = CreateOrUpdateWangTilesFromSheet("Assets/Sprites/Generated/Tiles/ts_ocean_sand_hq.png", GeneratedTilesFolder + "/ts_ocean_sand_hq");
        TileBase[] sandGrassHqWang = CreateOrUpdateWangTilesFromSheet("Assets/Sprites/Generated/Tiles/ts_sand_grass_hq.png", GeneratedTilesFolder + "/ts_sand_grass_hq");
        TileBase[] grassDirtHqWang = CreateOrUpdateWangTilesFromSheet("Assets/Sprites/Generated/Tiles/ts_grass_dirt_hq.png", GeneratedTilesFolder + "/ts_grass_dirt_hq");
        TileBase[] grassAsphaltHqWang = CreateOrUpdateWangTilesFromSheet("Assets/Sprites/Generated/Tiles/ts_grass_asphalt_hq.png", GeneratedTilesFolder + "/ts_grass_asphalt_hq");
        TileBase[] urbanRadiationHqWang = CreateOrUpdateWangTilesFromSheet("Assets/Sprites/Generated/Tiles/ts_urban_radiation_hq.png", GeneratedTilesFolder + "/ts_urban_radiation_hq");

        Tile ruinsTile = CreateOrUpdateTileAsset("Assets/Sprites/Generated/Tiles/env_ruins_floor_tile.png", GeneratedTilesFolder + "/tile_env_ruins_floor.asset");
        Tile industrialTile = CreateOrUpdateTileAsset("Assets/Sprites/Generated/Tiles/env_industrial_floor_tile.png", GeneratedTilesFolder + "/tile_env_industrial_floor.asset");
        Tile radiationTile = CreateOrUpdateTileAsset("Assets/Sprites/Generated/Tiles/env_radiation_ground_tile.png", GeneratedTilesFolder + "/tile_env_radiation_ground.asset");
        TileBase[] ruinsRadiationWang = CreateOrUpdateWangTilesFromSheet("Assets/Sprites/Generated/Tiles/ts_ruins_radiation.png", GeneratedTilesFolder + "/ts_ruins_radiation");

        ClientConfig clientConfig = EnsureClientConfigAsset();

        Scene scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

        GameObject camGO = new GameObject("Main Camera");
        camGO.tag = "MainCamera";
        camGO.transform.position = new Vector3(0f, 0f, -10f);
        Camera cam = camGO.AddComponent<Camera>();
        cam.orthographic = true;
        cam.orthographicSize = 5.8f;
        cam.backgroundColor = new Color(0.06f, 0.14f, 0.22f, 1f);
        cam.clearFlags = CameraClearFlags.SolidColor;
        camGO.AddComponent<AudioListener>();
        ClientCameraFollow2D camFollow = camGO.AddComponent<ClientCameraFollow2D>();
        camFollow.smoothSpeed = 8.5f;

        GameObject gridGO = new GameObject("World_Grid");
        Grid grid = gridGO.AddComponent<Grid>();
        grid.cellLayout = GridLayout.CellLayout.Rectangle;
        grid.cellSize = new Vector3(1f, 1f, 0f);
        grid.cellSwizzle = GridLayout.CellSwizzle.XYZ;

        Tilemap groundTm = CreateTilemapLayer(gridGO.transform, "Tilemap_Terreno", -20);
        Tilemap oceanTm = CreateTilemapLayer(gridGO.transform, "Tilemap_Oceano", -25);
        Tilemap foamTm = CreateTilemapLayer(gridGO.transform, "Tilemap_Ondas_Espuma", -18);
        Tilemap decoTm = CreateTilemapLayer(gridGO.transform, "Tilemap_Detalhes", -10);

        // Dual-grid offset so Wang transition cells sit centered on tile corners.
        Vector3 dualGridOffset = new Vector3(0.5f, 0.5f, 0f);
        groundTm.transform.localPosition = dualGridOffset;
        oceanTm.transform.localPosition = dualGridOffset;
        foamTm.transform.localPosition = dualGridOffset;
        decoTm.transform.localPosition = Vector3.zero;

        GameObject propsRoot = new GameObject("Structures_And_Props");
        propsRoot.transform.SetParent(gridGO.transform, false);

        GameObject clientGO = new GameObject("MultiplayerClient");
        MultiplayerBootstrap bootstrap = clientGO.AddComponent<MultiplayerBootstrap>();
        ClientInputCollector inputCollector = clientGO.AddComponent<ClientInputCollector>();
        ClientChunkRenderer chunkRenderer = clientGO.AddComponent<ClientChunkRenderer>();
        EntityViewManager viewManager = clientGO.AddComponent<EntityViewManager>();
        ClientAtmosphereController atmosphere = clientGO.AddComponent<ClientAtmosphereController>();
        ClientHudBridge hudBridge = clientGO.AddComponent<ClientHudBridge>();

        bootstrap.config = clientConfig;
        bootstrap.inputCollector = inputCollector;
        bootstrap.chunkRenderer = chunkRenderer;
        bootstrap.entityViewManager = viewManager;
        bootstrap.atmosphereController = atmosphere;
        bootstrap.hudBridge = hudBridge;
        bootstrap.cameraFollow = camFollow;
        inputCollector.aimCamera = cam;
        atmosphere.targetCamera = cam;
        viewManager.cameraFollow = camFollow;

        chunkRenderer.groundTilemap = groundTm;
        chunkRenderer.oceanTilemap = oceanTm;
        chunkRenderer.waveFoamTilemap = foamTm;
        chunkRenderer.decoTilemap = decoTm;
        chunkRenderer.propsContainer = propsRoot.transform;

        chunkRenderer.grassPrimaryTile = grassATile;
        chunkRenderer.grassVariantTile = grassBTile;
        chunkRenderer.sandCoastalHqTile = sandHqTile;
        chunkRenderer.oceanDeepHqTile = oceanHqTile;
        chunkRenderer.asphaltRoadHqTile = asphaltHqTile;
        chunkRenderer.dirtRoadHqTile = dirtHqTile;
        chunkRenderer.urbanConcreteHqTile = urbanHqTile;
        chunkRenderer.industrialMetalHqTile = industrialHqTile;
        chunkRenderer.radiationCraterHqTile = radiationHqTile;

        chunkRenderer.oceanSandHqWangTiles = oceanSandHqWang;
        chunkRenderer.sandGrassHqWangTiles = sandGrassHqWang;
        chunkRenderer.grassDirtHqWangTiles = grassDirtHqWang;
        chunkRenderer.grassAsphaltHqWangTiles = grassAsphaltHqWang;
        chunkRenderer.urbanRadiationHqWangTiles = urbanRadiationHqWang;

        chunkRenderer.oceanAnimatedTile = AssetDatabase.LoadAssetAtPath<TileBase>("Assets/Tilemaps/ZonaLitoral/AnimatedTile_OceanoOndas.asset");
        chunkRenderer.oceanFoamAnimatedTile = AssetDatabase.LoadAssetAtPath<TileBase>("Assets/Tilemaps/ZonaLitoral/AnimatedTile_OndasEspuma.asset");
        chunkRenderer.oceanBarrierTile = AssetDatabase.LoadAssetAtPath<TileBase>("Assets/Tilemaps/ZonaLitoral/Tiles/tile_ocean_barrier.asset");

        chunkRenderer.oceanBeachTiles = LoadCoastalWangTiles("ts_litoral_ocean_beach");
        chunkRenderer.beachGrassTiles = LoadCoastalWangTiles("ts_litoral_beach_grass");
        chunkRenderer.dirtGrassTiles = LoadCoastalWangTiles("ts_litoral_dirt_grass");

        chunkRenderer.rulePraiaAreia = AssetDatabase.LoadAssetAtPath<TileBase>("Assets/Tilemaps/ZonaLitoral/RuleTiles/RuleTile_PraiaAreia.asset");
        chunkRenderer.ruleVegetacaoCosteira = AssetDatabase.LoadAssetAtPath<TileBase>("Assets/Tilemaps/ZonaLitoral/RuleTiles/RuleTile_VegetacaoCosteira.asset");
        chunkRenderer.ruleTrilhaTerra = AssetDatabase.LoadAssetAtPath<TileBase>("Assets/Tilemaps/ZonaLitoral/RuleTiles/RuleTile_TrilhaTerra.asset");

        chunkRenderer.ruinsFloorTile = ruinsTile;
        chunkRenderer.industrialFloorTile = industrialTile;
        chunkRenderer.radiationGroundTile = radiationTile;
        chunkRenderer.ruinsRadiationWangTiles = ruinsRadiationWang;

        chunkRenderer.ruinsFloorSprite = AssetDatabase.LoadAssetAtPath<Sprite>("Assets/Sprites/Generated/Tiles/env_ruins_floor_tile.png");
        chunkRenderer.industrialFloorSprite = AssetDatabase.LoadAssetAtPath<Sprite>("Assets/Sprites/Generated/Tiles/env_industrial_floor_tile.png");
        chunkRenderer.radiationGroundSprite = AssetDatabase.LoadAssetAtPath<Sprite>("Assets/Sprites/Generated/Tiles/env_radiation_ground_tile.png");

        chunkRenderer.driftwoodTile = AssetDatabase.LoadAssetAtPath<TileBase>("Assets/Tilemaps/ZonaLitoral/Tiles/tile_prop_driftwood.asset");
        chunkRenderer.spikeTrapTile = AssetDatabase.LoadAssetAtPath<TileBase>("Assets/Tilemaps/ZonaLitoral/Tiles/tile_prop_spike_trap.asset");

        chunkRenderer.militaryTentSprite = AssetDatabase.LoadAssetAtPath<Sprite>("Assets/Sprites/Generated/Props/prop_military_tent.png");
        chunkRenderer.abandonedHouseSprite = AssetDatabase.LoadAssetAtPath<Sprite>("Assets/Sprites/Generated/Props/prop_abandoned_house.png");
        chunkRenderer.sandbagBarricadeSprite = AssetDatabase.LoadAssetAtPath<Sprite>("Assets/Sprites/Generated/Props/prop_sandbag_barricade.png");
        chunkRenderer.wreckedCarSprite = AssetDatabase.LoadAssetAtPath<Sprite>("Assets/Sprites/Generated/Props/prop_wrecked_car.png");
        chunkRenderer.pineTreeHqSprite = AssetDatabase.LoadAssetAtPath<Sprite>("Assets/Sprites/Generated/Props/prop_pine_tree_hq.png");
        chunkRenderer.deadTreeHqSprite = AssetDatabase.LoadAssetAtPath<Sprite>("Assets/Sprites/Generated/Props/prop_dead_tree_hq.png");
        chunkRenderer.militaryCrateSprite = AssetDatabase.LoadAssetAtPath<Sprite>("Assets/Sprites/Generated/Props/prop_military_crate.png");
        chunkRenderer.radiationBarrelSprite = AssetDatabase.LoadAssetAtPath<Sprite>("Assets/Sprites/Generated/Props/prop_radiation_barrel.png");

        chunkRenderer.campfireSprite = AssetDatabase.LoadAssetAtPath<Sprite>("Assets/Sprites/Environment/prop_shelter_campfire.png");
        chunkRenderer.wreckedBoatSprite = AssetDatabase.LoadAssetAtPath<Sprite>("Assets/Sprites/Environment/ZonaLitoral/Props/prop_wrecked_boat.png");
        chunkRenderer.abandonedShackSprite = AssetDatabase.LoadAssetAtPath<Sprite>("Assets/Sprites/Environment/ZonaLitoral/Props/prop_abandoned_shack.png");
        chunkRenderer.rustedCarSprite = AssetDatabase.LoadAssetAtPath<Sprite>("Assets/Sprites/Environment/ZonaLitoral/Props/prop_rusted_car.png");
        chunkRenderer.coastalPalmSprite = AssetDatabase.LoadAssetAtPath<Sprite>("Assets/Sprites/Environment/ZonaLitoral/Props/prop_coastal_palm.png");
        chunkRenderer.deadTreeSprite = AssetDatabase.LoadAssetAtPath<Sprite>("Assets/Sprites/Environment/ZonaLitoral/Props/prop_dead_tree.png");
        chunkRenderer.coastalPineSprite = AssetDatabase.LoadAssetAtPath<Sprite>("Assets/Sprites/Environment/ZonaLitoral/Props/prop_coastal_pine.png");
        chunkRenderer.coastalRockSprite = AssetDatabase.LoadAssetAtPath<Sprite>("Assets/Sprites/Environment/ZonaLitoral/Props/prop_coastal_rock.png");
        chunkRenderer.seaRockSprite = AssetDatabase.LoadAssetAtPath<Sprite>("Assets/Sprites/Environment/ZonaLitoral/Props/prop_sea_rock_pixellab.png");
        chunkRenderer.rustedBarrelSprite = AssetDatabase.LoadAssetAtPath<Sprite>("Assets/Sprites/Environment/ZonaLitoral/Props/prop_rusted_barrel.png");
        chunkRenderer.driftwoodSprite = AssetDatabase.LoadAssetAtPath<Sprite>("Assets/Sprites/Environment/ZonaLitoral/Props/prop_driftwood.png");
        chunkRenderer.spikeTrapSprite = AssetDatabase.LoadAssetAtPath<Sprite>("Assets/Sprites/Environment/ZonaLitoral/Props/prop_spike_trap.png");

        Sprite[] survivorWalk = LoadSubSpritesOrdered("Assets/Sprites/Generated/Characters/spr_survivor_unmasked_walk.png");
        viewManager.survivorWalkSprites = survivorWalk.Length >= 4
            ? survivorWalk
            : new Sprite[]
            {
                AssetDatabase.LoadAssetAtPath<Sprite>("Assets/Sprites/Survivor_Walk_0.png"),
                AssetDatabase.LoadAssetAtPath<Sprite>("Assets/Sprites/Survivor_Walk_1.png"),
                AssetDatabase.LoadAssetAtPath<Sprite>("Assets/Sprites/Survivor_Walk_2.png")
            };
        Sprite[] survivorRun = LoadSubSpritesOrdered("Assets/Sprites/Generated/Characters/spr_survivor_unmasked_run.png");
        viewManager.survivorRunSprites = survivorRun.Length >= 4 ? survivorRun : viewManager.survivorWalkSprites;

        viewManager.survivorHatchet = LoadWeaponDirectionalSet("hatchet");
        viewManager.survivorPistol = LoadWeaponDirectionalSet("pistol");
        viewManager.survivorShotgun = LoadWeaponDirectionalSet("shotgun");
        viewManager.survivorRifle = LoadWeaponDirectionalSet("rifle");
        viewManager.survivorSniper = LoadWeaponDirectionalSet("sniper");
        viewManager.shadowSprite = AssetDatabase.LoadAssetAtPath<Sprite>("Assets/Sprites/Environment/shadow_circle.png");

        viewManager.hatchetSprite = AssetDatabase.LoadAssetAtPath<Sprite>("Assets/Sprites/Generated/Weapons/wpn_hatchet.png");
        viewManager.pistolSprite = AssetDatabase.LoadAssetAtPath<Sprite>("Assets/Sprites/Weapons/wpn_pistol_1911.png");
        viewManager.shotgunSprite = AssetDatabase.LoadAssetAtPath<Sprite>("Assets/Sprites/Weapons/wpn_shotgun_rusty.png");
        viewManager.rifleSprite = AssetDatabase.LoadAssetAtPath<Sprite>("Assets/Sprites/Weapons/wpn_rifle_assault.png");
        viewManager.sniperRifleSprite = AssetDatabase.LoadAssetAtPath<Sprite>("Assets/Sprites/Generated/Weapons/wpn_sniper_rifle.png");
        viewManager.bulletSprite = AssetDatabase.LoadAssetAtPath<Sprite>("Assets/Sprites/Weapons/spr_bullet_8bit.png");
        viewManager.muzzleFlashSprite = AssetDatabase.LoadAssetAtPath<Sprite>("Assets/Sprites/Weapons/spr_muzzle_flash_8bit.png");

        viewManager.walkerWalkSprites = LoadSubSpritesOrdered("Assets/Sprites/Generated/Mutants/spr_zombie_walker_walk.png");
        viewManager.runnerWalkSprites = LoadSubSpritesOrdered("Assets/Sprites/Generated/Mutants/spr_zombie_runner_walk.png");
        viewManager.militaryZombieWalkSprites = LoadSubSpritesOrdered("Assets/Sprites/Generated/Mutants/spr_zombie_military_walk.png");
        viewManager.irradiatedBruteWalkSprites = LoadSubSpritesOrdered("Assets/Sprites/Generated/Mutants/spr_irradiated_brute_walk.png");

        Sprite militaryCrateLoot = AssetDatabase.LoadAssetAtPath<Sprite>("Assets/Sprites/Generated/Props/prop_military_crate.png");
        viewManager.supplyCrateSprite = militaryCrateLoot != null
            ? militaryCrateLoot
            : AssetDatabase.LoadAssetAtPath<Sprite>("Assets/Sprites/Items/item_supply_crate.png");
        viewManager.bandageSprite = AssetDatabase.LoadAssetAtPath<Sprite>("Assets/Sprites/Generated/Items/item_bandage.png");
        viewManager.waterBottleSprite = AssetDatabase.LoadAssetAtPath<Sprite>("Assets/Sprites/Generated/Items/item_water_bottle.png");
        viewManager.medkitSprite = AssetDatabase.LoadAssetAtPath<Sprite>("Assets/Sprites/Generated/Items/item_medkit.png");
        viewManager.rationSprite = AssetDatabase.LoadAssetAtPath<Sprite>("Assets/Sprites/Generated/Items/item_ration.png");
        viewManager.antiRadSprite = AssetDatabase.LoadAssetAtPath<Sprite>("Assets/Sprites/Generated/Items/item_antirad.png");

        hudBridge.showConnectOverlay = false;
        hudBridge.showMinimap = true;
        BuildHudCanvas(hudBridge);

        GameObject esGO = new GameObject("EventSystem");
        esGO.AddComponent<EventSystem>();
        esGO.AddComponent<InputSystemUIInputModule>();

        if (saveScene)
        {
            EnsureFolderExists("Assets/Scenes");
            EditorSceneManager.MarkSceneDirty(scene);
            EditorSceneManager.SaveScene(scene, ScenePath);
            AssetDatabase.SaveAssets();
            Debug.Log("[SetupMultiplayerScene] Saved " + ScenePath);
        }
    }

    private static void ConfigureGeneratedPixelAssets()
    {
        ConfigureGridSpriteSheet("Assets/Sprites/Generated/Characters/spr_survivor_unmasked_walk.png", 64f, 8, 1, 64, 64, new Vector2(0.5f, 0.0f), "spr_survivor_unmasked_walk");
        ConfigureGridSpriteSheet("Assets/Sprites/Generated/Characters/spr_survivor_unmasked_run.png", 64f, 8, 1, 64, 64, new Vector2(0.5f, 0.0f), "spr_survivor_unmasked_run");
        string[] wpnKeys = new string[] { "hatchet", "pistol", "shotgun", "rifle", "sniper" };
        string[] dirSuffixes = new string[] { "walk", "run", "up", "up_right", "down_right", "down" };
        for (int w = 0; w < wpnKeys.Length; w++)
        {
            for (int d = 0; d < dirSuffixes.Length; d++)
            {
                string sheetName = "spr_survivor_" + wpnKeys[w] + "_" + dirSuffixes[d];
                ConfigureGridSpriteSheet("Assets/Sprites/Generated/Characters/" + sheetName + ".png", 64f, 8, 1, 64, 64, new Vector2(0.5f, 0.0f), sheetName);
            }
        }
        ConfigureGridSpriteSheet("Assets/Sprites/Generated/Mutants/spr_zombie_walker_walk.png", 64f, 8, 1, 64, 64, new Vector2(0.5f, 0.0f), "spr_zombie_walker_walk");
        ConfigureGridSpriteSheet("Assets/Sprites/Generated/Mutants/spr_zombie_runner_walk.png", 64f, 8, 1, 64, 64, new Vector2(0.5f, 0.0f), "spr_zombie_runner_walk");
        ConfigureGridSpriteSheet("Assets/Sprites/Generated/Mutants/spr_zombie_military_walk.png", 64f, 8, 1, 64, 64, new Vector2(0.5f, 0.0f), "spr_zombie_military_walk");
        ConfigureGridSpriteSheet("Assets/Sprites/Generated/Mutants/spr_irradiated_brute_walk.png", 64f, 8, 1, 64, 64, new Vector2(0.5f, 0.0f), "spr_irradiated_brute_walk");

        ConfigureSinglePixelSprite("Assets/Sprites/Generated/Tiles/env_grass_dayz_a.png", 32f, new Vector2(0.5f, 0.5f));
        ConfigureSinglePixelSprite("Assets/Sprites/Generated/Tiles/env_grass_dayz_b.png", 32f, new Vector2(0.5f, 0.5f));
        ConfigureSinglePixelSprite("Assets/Sprites/Generated/Tiles/env_sand_coastal_hq.png", 32f, new Vector2(0.5f, 0.5f));
        ConfigureSinglePixelSprite("Assets/Sprites/Generated/Tiles/env_ocean_deep_hq.png", 32f, new Vector2(0.5f, 0.5f));
        ConfigureSinglePixelSprite("Assets/Sprites/Generated/Tiles/env_asphalt_road_hq.png", 32f, new Vector2(0.5f, 0.5f));
        ConfigureSinglePixelSprite("Assets/Sprites/Generated/Tiles/env_dirt_road_hq.png", 32f, new Vector2(0.5f, 0.5f));
        ConfigureSinglePixelSprite("Assets/Sprites/Generated/Tiles/env_urban_concrete_hq.png", 32f, new Vector2(0.5f, 0.5f));
        ConfigureSinglePixelSprite("Assets/Sprites/Generated/Tiles/env_industrial_metal_hq.png", 32f, new Vector2(0.5f, 0.5f));
        ConfigureSinglePixelSprite("Assets/Sprites/Generated/Tiles/env_radiation_crater_hq.png", 32f, new Vector2(0.5f, 0.5f));

        ConfigureGridSpriteSheet("Assets/Sprites/Generated/Tiles/ts_ocean_sand_hq.png", 32f, 4, 4, 32, 32, new Vector2(0.5f, 0.5f), "ts_ocean_sand_hq");
        ConfigureGridSpriteSheet("Assets/Sprites/Generated/Tiles/ts_sand_grass_hq.png", 32f, 4, 4, 32, 32, new Vector2(0.5f, 0.5f), "ts_sand_grass_hq");
        ConfigureGridSpriteSheet("Assets/Sprites/Generated/Tiles/ts_grass_dirt_hq.png", 32f, 4, 4, 32, 32, new Vector2(0.5f, 0.5f), "ts_grass_dirt_hq");
        ConfigureGridSpriteSheet("Assets/Sprites/Generated/Tiles/ts_grass_asphalt_hq.png", 32f, 4, 4, 32, 32, new Vector2(0.5f, 0.5f), "ts_grass_asphalt_hq");
        ConfigureGridSpriteSheet("Assets/Sprites/Generated/Tiles/ts_urban_radiation_hq.png", 32f, 4, 4, 32, 32, new Vector2(0.5f, 0.5f), "ts_urban_radiation_hq");

        ConfigureSinglePixelSprite("Assets/Sprites/Generated/Tiles/env_ruins_floor_tile.png", 16f, new Vector2(0.5f, 0.5f));
        ConfigureSinglePixelSprite("Assets/Sprites/Generated/Tiles/env_industrial_floor_tile.png", 16f, new Vector2(0.5f, 0.5f));
        ConfigureSinglePixelSprite("Assets/Sprites/Generated/Tiles/env_radiation_ground_tile.png", 16f, new Vector2(0.5f, 0.5f));
        ConfigureGridSpriteSheet("Assets/Sprites/Generated/Tiles/ts_ruins_radiation.png", 16f, 4, 4, 16, 16, new Vector2(0.5f, 0.5f), "ts_ruins_radiation");

        // Bottom-center pivot keeps Y-sorting aligned with prop bases.
        ConfigureSinglePixelSprite("Assets/Sprites/Generated/Props/prop_military_tent.png", 32f, new Vector2(0.5f, 0.0f));
        ConfigureSinglePixelSprite("Assets/Sprites/Generated/Props/prop_abandoned_house.png", 32f, new Vector2(0.5f, 0.0f));
        ConfigureSinglePixelSprite("Assets/Sprites/Generated/Props/prop_sandbag_barricade.png", 32f, new Vector2(0.5f, 0.0f));
        ConfigureSinglePixelSprite("Assets/Sprites/Generated/Props/prop_wrecked_car.png", 32f, new Vector2(0.5f, 0.0f));
        ConfigureSinglePixelSprite("Assets/Sprites/Generated/Props/prop_military_crate.png", 32f, new Vector2(0.5f, 0.0f));
        ConfigureSinglePixelSprite("Assets/Sprites/Generated/Props/prop_radiation_barrel.png", 32f, new Vector2(0.5f, 0.0f));
        ConfigureSinglePixelSprite("Assets/Sprites/Generated/Props/prop_pine_tree_hq.png", 24f, new Vector2(0.5f, 0.0f));
        ConfigureSinglePixelSprite("Assets/Sprites/Generated/Props/prop_dead_tree_hq.png", 24f, new Vector2(0.5f, 0.0f));

        ConfigureSinglePixelSprite("Assets/Sprites/Generated/Items/item_bandage.png", 24f, new Vector2(0.5f, 0.5f));
        ConfigureSinglePixelSprite("Assets/Sprites/Generated/Items/item_water_bottle.png", 24f, new Vector2(0.5f, 0.5f));
        ConfigureSinglePixelSprite("Assets/Sprites/Generated/Items/item_medkit.png", 16f, new Vector2(0.5f, 0.5f));
        ConfigureSinglePixelSprite("Assets/Sprites/Generated/Items/item_ration.png", 16f, new Vector2(0.5f, 0.5f));
        ConfigureSinglePixelSprite("Assets/Sprites/Generated/Items/item_antirad.png", 16f, new Vector2(0.5f, 0.5f));

        ConfigureSinglePixelSprite("Assets/Sprites/Generated/Weapons/wpn_hatchet.png", 32f, new Vector2(0.5f, 0.5f));
        ConfigureSinglePixelSprite("Assets/Sprites/Generated/Weapons/wpn_sniper_rifle.png", 32f, new Vector2(0.5f, 0.5f));

        // Thematic 8-bit HUD frames (9-sliced) & status icons
        ConfigureSlicedUiSprite("Assets/Sprites/Generated/UI/ui_panel_frame.png", 32f, new Vector4(8f, 8f, 8f, 8f));
        ConfigureSlicedUiSprite("Assets/Sprites/Generated/UI/ui_slot_frame.png", 32f, new Vector4(6f, 6f, 6f, 6f));
        ConfigureSlicedUiSprite("Assets/Sprites/Generated/UI/ui_slot_active.png", 32f, new Vector4(6f, 6f, 6f, 6f));
        ConfigureSinglePixelSprite("Assets/Sprites/Generated/UI/ui_icon_hp.png", 24f, new Vector2(0.5f, 0.5f));
        ConfigureSinglePixelSprite("Assets/Sprites/Generated/UI/ui_icon_stamina.png", 24f, new Vector2(0.5f, 0.5f));
        ConfigureSinglePixelSprite("Assets/Sprites/Generated/UI/ui_icon_food.png", 24f, new Vector2(0.5f, 0.5f));
        ConfigureSinglePixelSprite("Assets/Sprites/Generated/UI/ui_icon_water.png", 24f, new Vector2(0.5f, 0.5f));
        ConfigureSinglePixelSprite("Assets/Sprites/Generated/UI/ui_icon_rad.png", 24f, new Vector2(0.5f, 0.5f));
        ConfigureSinglePixelSprite("Assets/Sprites/Generated/UI/ui_icon_stealth.png", 24f, new Vector2(0.5f, 0.5f));
        ConfigureSinglePixelSprite("Assets/Sprites/Generated/UI/ui_icon_sprint.png", 24f, new Vector2(0.5f, 0.5f));
        ConfigureSinglePixelSprite("Assets/Sprites/Generated/UI/ui_icon_bleed.png", 24f, new Vector2(0.5f, 0.5f));
    }

    private static EntityViewManager.WeaponDirectionalSprites LoadWeaponDirectionalSet(string wpnKey)
    {
        return new EntityViewManager.WeaponDirectionalSprites
        {
            walkRight = LoadSubSpritesOrdered("Assets/Sprites/Generated/Characters/spr_survivor_" + wpnKey + "_walk.png"),
            runRight = LoadSubSpritesOrdered("Assets/Sprites/Generated/Characters/spr_survivor_" + wpnKey + "_run.png"),
            up = LoadSubSpritesOrdered("Assets/Sprites/Generated/Characters/spr_survivor_" + wpnKey + "_up.png"),
            upRight = LoadSubSpritesOrdered("Assets/Sprites/Generated/Characters/spr_survivor_" + wpnKey + "_up_right.png"),
            downRight = LoadSubSpritesOrdered("Assets/Sprites/Generated/Characters/spr_survivor_" + wpnKey + "_down_right.png"),
            down = LoadSubSpritesOrdered("Assets/Sprites/Generated/Characters/spr_survivor_" + wpnKey + "_down.png")
        };
    }

    private static void ConfigureSinglePixelSprite(string assetPath, float ppu, Vector2 pivot)
    {
        if (!File.Exists(assetPath))
        {
            return;
        }

        AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceUpdate);
        TextureImporter importer = AssetImporter.GetAtPath(assetPath) as TextureImporter;
        if (importer == null)
        {
            return;
        }

        importer.textureType = TextureImporterType.Sprite;
        importer.spriteImportMode = SpriteImportMode.Single;
        importer.spritePixelsPerUnit = ppu;
        importer.filterMode = FilterMode.Point;
        importer.textureCompression = TextureImporterCompression.Uncompressed;
        importer.mipmapEnabled = false;
        importer.alphaIsTransparency = true;

        TextureImporterSettings settings = new TextureImporterSettings();
        importer.ReadTextureSettings(settings);
        settings.spriteAlignment = (int)SpriteAlignment.Custom;
        settings.spritePivot = pivot;
        importer.SetTextureSettings(settings);

        importer.SaveAndReimport();
    }

    private static void ConfigureSlicedUiSprite(string assetPath, float ppu, Vector4 border)
    {
        if (!File.Exists(assetPath))
        {
            return;
        }

        AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceUpdate);
        TextureImporter importer = AssetImporter.GetAtPath(assetPath) as TextureImporter;
        if (importer == null)
        {
            return;
        }

        importer.textureType = TextureImporterType.Sprite;
        importer.spriteImportMode = SpriteImportMode.Single;
        importer.spritePixelsPerUnit = ppu;
        importer.spriteBorder = border;
        importer.filterMode = FilterMode.Point;
        importer.textureCompression = TextureImporterCompression.Uncompressed;
        importer.mipmapEnabled = false;
        importer.alphaIsTransparency = true;

        TextureImporterSettings settings = new TextureImporterSettings();
        importer.ReadTextureSettings(settings);
        settings.spriteAlignment = (int)SpriteAlignment.Center;
        settings.spritePivot = new Vector2(0.5f, 0.5f);
        importer.SetTextureSettings(settings);

        importer.SaveAndReimport();
    }

    private static void ConfigureGridSpriteSheet(
        string assetPath,
        float ppu,
        int cols,
        int rows,
        int cellW,
        int cellH,
        Vector2 pivot,
        string namePrefix)
    {
        if (!File.Exists(assetPath))
        {
            return;
        }

        AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceUpdate);
        TextureImporter importer = AssetImporter.GetAtPath(assetPath) as TextureImporter;
        if (importer == null)
        {
            return;
        }

        importer.textureType = TextureImporterType.Sprite;
        importer.spriteImportMode = SpriteImportMode.Multiple;
        importer.spritePixelsPerUnit = ppu;
        importer.filterMode = FilterMode.Point;
        importer.textureCompression = TextureImporterCompression.Uncompressed;
        importer.mipmapEnabled = false;
        importer.alphaIsTransparency = true;

        SpriteDataProviderFactories factories = new SpriteDataProviderFactories();
        factories.Init();
        ISpriteEditorDataProvider dataProvider = factories.GetSpriteEditorDataProviderFromObject(importer);
        if (dataProvider != null)
        {
            dataProvider.InitSpriteEditorDataProvider();
            int totalH = rows * cellH;
            var rects = new List<SpriteRect>(cols * rows);
            int idx = 0;

            for (int r = 0; r < rows; r++)
            {
                for (int c = 0; c < cols; c++)
                {
                    int ux = c * cellW;
                    int uy = totalH - ((r + 1) * cellH);
                    var sr = new SpriteRect
                    {
                        name = namePrefix + "_" + idx,
                        spriteID = GUID.Generate(),
                        rect = new Rect(ux, uy, cellW, cellH),
                        alignment = SpriteAlignment.Custom,
                        pivot = pivot
                    };
                    rects.Add(sr);
                    idx++;
                }
            }

            dataProvider.SetSpriteRects(rects.ToArray());
            dataProvider.Apply();
        }

        importer.SaveAndReimport();
    }

    private static Tile CreateOrUpdateTileAsset(string spritePath, string tileAssetPath)
    {
        Sprite sprite = AssetDatabase.LoadAssetAtPath<Sprite>(spritePath);
        if (sprite == null)
        {
            return null;
        }

        EnsureFolderExists(Path.GetDirectoryName(tileAssetPath).Replace("\\", "/"));
        Tile tile = AssetDatabase.LoadAssetAtPath<Tile>(tileAssetPath);
        if (tile == null)
        {
            tile = ScriptableObject.CreateInstance<Tile>();
            AssetDatabase.CreateAsset(tile, tileAssetPath);
        }

        tile.sprite = sprite;
        tile.colliderType = Tile.ColliderType.None;
        EditorUtility.SetDirty(tile);
        return tile;
    }

    private static TileBase[] CreateOrUpdateWangTilesFromSheet(string sheetPath, string outputFolder)
    {
        Sprite[] sprites = LoadSubSpritesOrdered(sheetPath);
        TileBase[] result = new TileBase[16];
        if (sprites == null || sprites.Length < 16)
        {
            return result;
        }

        EnsureFolderExists(outputFolder);
        for (int i = 0; i < 16; i++)
        {
            string tilePath = outputFolder + "/wang_" + i.ToString("D2") + ".asset";
            Tile tile = AssetDatabase.LoadAssetAtPath<Tile>(tilePath);
            if (tile == null)
            {
                tile = ScriptableObject.CreateInstance<Tile>();
                AssetDatabase.CreateAsset(tile, tilePath);
            }

            tile.sprite = sprites[i];
            tile.colliderType = Tile.ColliderType.None;
            EditorUtility.SetDirty(tile);
            result[i] = tile;
        }

        return result;
    }

    private static Sprite[] LoadSubSpritesOrdered(string sheetPath)
    {
        if (!File.Exists(sheetPath))
        {
            return new Sprite[0];
        }

        Object[] allAssets = AssetDatabase.LoadAllAssetsAtPath(sheetPath);
        var list = new List<Sprite>();
        for (int i = 0; i < allAssets.Length; i++)
        {
            if (allAssets[i] is Sprite s)
            {
                list.Add(s);
            }
        }

        list.Sort((a, b) => ExtractTrailingNumber(a.name).CompareTo(ExtractTrailingNumber(b.name)));
        return list.ToArray();
    }

    private static int ExtractTrailingNumber(string name)
    {
        if (string.IsNullOrEmpty(name))
        {
            return 0;
        }

        int underscore = name.LastIndexOf('_');
        if (underscore >= 0 && underscore + 1 < name.Length &&
            int.TryParse(name.Substring(underscore + 1), out int parsed))
        {
            return parsed;
        }

        return 0;
    }

    private static TileBase[] LoadCoastalWangTiles(string prefix)
    {
        string[] codes = new string[]
        {
            "0000", "0001", "0010", "0011",
            "0100", "0101", "0110", "0111",
            "1000", "1001", "1010", "1011",
            "1100", "1101", "1110", "1111"
        };

        TileBase[] arr = new TileBase[16];
        for (int m = 0; m < 16; m++)
        {
            string path = "Assets/Tilemaps/ZonaLitoral/Tiles/" + prefix + "_w" + m.ToString("D2") + "_" + codes[m] + ".asset";
            arr[m] = AssetDatabase.LoadAssetAtPath<Tile>(path);
        }

        return arr;
    }

    private static ClientConfig EnsureClientConfigAsset()
    {
        EnsureFolderExists("Assets/Settings");
        ClientConfig cfg = AssetDatabase.LoadAssetAtPath<ClientConfig>(ConfigAssetPath);
        if (cfg == null)
        {
            cfg = ScriptableObject.CreateInstance<ClientConfig>();
            cfg.serverUrl = ClientConfig.DefaultServerUrl;
            cfg.playerName = ClientConfig.DefaultPlayerName;
            cfg.interpolationDelay = 0.10f;
            cfg.inputSendRateHz = 20;
            cfg.autoConnectOnStart = true;
            AssetDatabase.CreateAsset(cfg, ConfigAssetPath);
            EditorUtility.SetDirty(cfg);
        }

        return cfg;
    }

    private static Tilemap CreateTilemapLayer(Transform parent, string name, int sortingOrder)
    {
        GameObject go = new GameObject(name);
        go.transform.SetParent(parent, false);
        Tilemap tm = go.AddComponent<Tilemap>();
        TilemapRenderer tr = go.AddComponent<TilemapRenderer>();
        tr.sortingOrder = sortingOrder;
        return tm;
    }

    private static void BuildHudCanvas(ClientHudBridge hudBridge)
    {
        GameObject canvasGO = new GameObject("MultiplayerCanvas");
        Canvas canvas = canvasGO.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;

        CanvasScaler scaler = canvasGO.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);
        scaler.matchWidthOrHeight = 0.5f;
        canvasGO.AddComponent<GraphicRaycaster>();

        hudBridge.uiPanelFrameSprite = AssetDatabase.LoadAssetAtPath<Sprite>("Assets/Sprites/Generated/UI/ui_panel_frame.png");
        hudBridge.uiSlotFrameSprite = AssetDatabase.LoadAssetAtPath<Sprite>("Assets/Sprites/Generated/UI/ui_slot_frame.png");
        hudBridge.uiSlotActiveFrameSprite = AssetDatabase.LoadAssetAtPath<Sprite>("Assets/Sprites/Generated/UI/ui_slot_active.png");
        hudBridge.uiHpIcon = AssetDatabase.LoadAssetAtPath<Sprite>("Assets/Sprites/Generated/UI/ui_icon_hp.png");
        hudBridge.uiStaminaIcon = AssetDatabase.LoadAssetAtPath<Sprite>("Assets/Sprites/Generated/UI/ui_icon_stamina.png");
        hudBridge.uiFoodIcon = AssetDatabase.LoadAssetAtPath<Sprite>("Assets/Sprites/Generated/UI/ui_icon_food.png");
        hudBridge.uiWaterIcon = AssetDatabase.LoadAssetAtPath<Sprite>("Assets/Sprites/Generated/UI/ui_icon_water.png");
        hudBridge.uiRadiationIcon = AssetDatabase.LoadAssetAtPath<Sprite>("Assets/Sprites/Generated/UI/ui_icon_rad.png");
        hudBridge.uiStealthIcon = AssetDatabase.LoadAssetAtPath<Sprite>("Assets/Sprites/Generated/UI/ui_icon_stealth.png");
        hudBridge.uiSprintIcon = AssetDatabase.LoadAssetAtPath<Sprite>("Assets/Sprites/Generated/UI/ui_icon_sprint.png");
        hudBridge.uiBleedIcon = AssetDatabase.LoadAssetAtPath<Sprite>("Assets/Sprites/Generated/UI/ui_icon_bleed.png");

        Color panelBg = new Color(0.055f, 0.072f, 0.068f, 0.90f);
        Color panelBorder = new Color(0.30f, 0.40f, 0.34f, 0.95f);

        RectTransform networkPanel = CreateHudPanel(
            canvasGO.transform, "NetworkPanel",
            new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f),
            new Vector2(18f, -14f), new Vector2(520f, 44f),
            panelBg, panelBorder, hudBridge.uiPanelFrameSprite);

        hudBridge.networkInfoText = CreateTmpElement(
            networkPanel, "NetworkInfoText",
            Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f),
            Vector2.zero, new Vector2(-24f, -6f),
            16.5f, TextAlignmentOptions.MidlineLeft, new Color(0.90f, 0.96f, 0.90f));
        hudBridge.networkInfoText.textWrappingMode = TextWrappingModes.NoWrap;

        RectTransform headerPanel = CreateHudPanel(
            canvasGO.transform, "HeaderPanel",
            new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0.5f, 1f),
            new Vector2(0f, -14f), new Vector2(860f, 74f),
            panelBg, panelBorder, hudBridge.uiPanelFrameSprite);

        hudBridge.goalText = CreateTmpElement(
            headerPanel, "GoalText",
            new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0.5f, 1f),
            new Vector2(0f, -8f), new Vector2(832f, 34f),
            22f, TextAlignmentOptions.Center, new Color(0.96f, 0.97f, 0.92f));

        hudBridge.controlsText = CreateTmpElement(
            headerPanel, "ControlsText",
            new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0.5f, 1f),
            new Vector2(0f, -43f), new Vector2(832f, 24f),
            14f, TextAlignmentOptions.Center, new Color(0.72f, 0.88f, 1.0f));

        RectTransform noticePanel = CreateHudPanel(
            canvasGO.transform, "NoticePanel",
            new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0.5f, 0f),
            new Vector2(0f, 160f), new Vector2(720f, 46f),
            panelBg, new Color(0.80f, 0.65f, 0.25f, 0.95f), hudBridge.uiSlotActiveFrameSprite);

        hudBridge.noticeText = CreateTmpElement(
            noticePanel, "NoticeText",
            Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f),
            Vector2.zero, new Vector2(-24f, -6f),
            20f, TextAlignmentOptions.Center, new Color(1.0f, 0.90f, 0.45f));
        hudBridge.noticeText.enabled = false;
        noticePanel.gameObject.SetActive(false);
        hudBridge.noticePanel = noticePanel.gameObject;

        RectTransform deathPanelRect = CreateHudPanel(
            canvasGO.transform, "DeathPanel",
            new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
            Vector2.zero, new Vector2(680f, 230f),
            new Color(0.24f, 0.04f, 0.04f, 0.92f),
            new Color(0.85f, 0.24f, 0.24f, 0.96f));

        TextMeshProUGUI deathTmp = CreateTmpElement(
            deathPanelRect, "DeathText",
            Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f),
            Vector2.zero, new Vector2(-32f, -24f),
            30f, TextAlignmentOptions.Center, Color.white);
        deathTmp.text = "<b>YOU ARE DEAD</b>\n\nWait for auto-respawn or press <b>[SPACE]</b>.";
        deathPanelRect.gameObject.SetActive(false);
        hudBridge.deathPanel = deathPanelRect.gameObject;
    }

    private static RectTransform CreateHudPanel(
        Transform parent,
        string name,
        Vector2 anchorMin,
        Vector2 anchorMax,
        Vector2 pivot,
        Vector2 anchoredPos,
        Vector2 sizeDelta,
        Color fillColor,
        Color borderColor,
        Sprite frameSprite = null)
    {
        GameObject panelGO = new GameObject(name, typeof(RectTransform));
        panelGO.transform.SetParent(parent, false);
        RectTransform rt = panelGO.GetComponent<RectTransform>();
        rt.anchorMin = anchorMin;
        rt.anchorMax = anchorMax;
        rt.pivot = pivot;
        rt.anchoredPosition = anchoredPos;
        rt.sizeDelta = sizeDelta;

        if (frameSprite != null)
        {
            Image frameImg = panelGO.AddComponent<Image>();
            frameImg.sprite = frameSprite;
            frameImg.type = Image.Type.Sliced;
            frameImg.pixelsPerUnitMultiplier = 0.65f;
            frameImg.color = Color.white;
            frameImg.raycastTarget = false;
            return rt;
        }

        Image borderImg = panelGO.AddComponent<Image>();
        borderImg.color = borderColor;
        borderImg.raycastTarget = false;

        GameObject fillGO = new GameObject("Fill", typeof(RectTransform));
        fillGO.transform.SetParent(panelGO.transform, false);
        RectTransform fillRt = fillGO.GetComponent<RectTransform>();
        fillRt.anchorMin = Vector2.zero;
        fillRt.anchorMax = Vector2.one;
        fillRt.pivot = new Vector2(0.5f, 0.5f);
        fillRt.anchoredPosition = Vector2.zero;
        fillRt.sizeDelta = new Vector2(-4f, -4f);

        Image fillImg = fillGO.AddComponent<Image>();
        fillImg.color = fillColor;
        fillImg.raycastTarget = false;

        return rt;
    }

    private static TextMeshProUGUI CreateTmpElement(
        Transform parent,
        string name,
        Vector2 anchorMin,
        Vector2 anchorMax,
        Vector2 pivot,
        Vector2 anchoredPos,
        Vector2 sizeDelta,
        float fontSize,
        TextAlignmentOptions alignment,
        Color color)
    {
        GameObject go = new GameObject(name, typeof(RectTransform));
        go.transform.SetParent(parent, false);
        RectTransform rt = go.GetComponent<RectTransform>();
        rt.anchorMin = anchorMin;
        rt.anchorMax = anchorMax;
        rt.pivot = pivot;
        rt.anchoredPosition = anchoredPos;
        rt.sizeDelta = sizeDelta;

        TextMeshProUGUI tmp = go.AddComponent<TextMeshProUGUI>();
        tmp.fontSize = fontSize;
        tmp.alignment = alignment;
        tmp.color = color;
        tmp.raycastTarget = false;

        Shadow shadow = go.AddComponent<Shadow>();
        shadow.effectColor = new Color(0f, 0f, 0f, 0.88f);
        shadow.effectDistance = new Vector2(1.5f, -1.5f);
        return tmp;
    }

    private static void EnsureFolderExists(string assetFolderPath)
    {
        if (string.IsNullOrEmpty(assetFolderPath) || AssetDatabase.IsValidFolder(assetFolderPath))
        {
            return;
        }

        string[] parts = assetFolderPath.Split('/');
        string current = parts[0];
        for (int i = 1; i < parts.Length; i++)
        {
            string next = current + "/" + parts[i];
            if (!AssetDatabase.IsValidFolder(next))
            {
                AssetDatabase.CreateFolder(current, parts[i]);
            }
            current = next;
        }
    }
}
