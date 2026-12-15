# Project Instructions & Agent Guidelines — Dying Horizon

This document defines the technical, architectural, gameplay, art, and security guidelines for collaborative development on **Dying Horizon**. Every agent and developer working in this repository must strictly follow the specifications below.

---

## 1. Game Overview
- **Genre:** Post-apocalyptic retro top-down 2D Survival Horror / Roguelike (**multiplayer-first**, targeting a massive-multiplayer-in-one-server *Mini-DayZ*-style experience engineered to production standards as a university project).
- **Engine:** Unity 6 (`6000.6.10f1`), Universal Render Pipeline (URP 2D).
- **Setting:** A radiation-contaminated post-apocalyptic Coastal Zone overrun by infected zombies and irradiated mutants (**zero animals**), featuring asphalt highways, dirt roads, coastal villages, inland towns, military checkpoints, scarce survival resources, and ruins of civilization.
- **Target Platforms:**
  - **Clients:** **PWA-first WebGL (Adaptive Mobile & Desktop)** playable directly in mobile and desktop browsers (installable via Web App Manifest + Service Worker with dual-stick touch controls on mobile and keyboard/mouse on desktop), alongside native PC / Linux / Windows standalone Unity 6 builds (keyboard/mouse and controller support).
  - **Dedicated Server:** Standalone .NET 8 authoritative multiplayer server hosting both the WebSocket gameplay endpoint (`/ws`) and the production static PWA bundle (`/`), designed for one-command local execution and Google Cloud Platform (GCP) deployment.

---

## 2. Essential Art & Sprite Restrictions (Inviolable Rule)
- **Mandatory 8-Bit Pixel Art Style:**
  - Every generated or imported sprite (characters, enemies, weapons, projectiles, tilesets, trees, traps, icons, and items) must adhere strictly to a **retro 8-bit pixel art aesthetic**.
  - Crisp, sharp pixels only — no interpolation, no anti-aliasing, no smooth gradients, and a strictly reduced color palette (`<= 32` colors per sprite/tile).
  - Compact native resolutions:
    - `16x16` (legacy terrain tiles, projectiles, circular shadows) and `24x24` (DayZ consumable items such as `item_bandage`, `item_water_bottle`).
    - `32x32` (high-detail DayZ terrain tiles, firearms, melee weapons, barrels, crates, barricades) and `128x128` (`4x4` sheets of `32x32` `wang-corner16` terrain transitions).
    - `48x48` to `64x64` (high-detail trees, wrecked vehicles, and DayZ structures such as `prop_pine_tree_hq`, `prop_dead_tree_hq`, `prop_wrecked_car`, `prop_military_tent`, `prop_abandoned_house`).
    - `64x64` per frame (`256x64` 4-frame foot-locked sheets) for animated entities: the unmasked human-faced `Survivor` (`spr_survivor_unmasked_walk.png`, zero gas mask) and pure zombie/mutant classes (`Walker`, `Runner`, `MilitaryZombie`, `IrradiatedBrute` — **no animals**).
  - Always use a transparent background in PNG RGBA format with hard binary alpha (strictly `0` or `255` alpha — zero semi-transparent anti-aliased fringe pixels).
- **Mandatory Unity Import Configuration:**
  - All assets under `Assets/Sprites/` must be imported with:
    - `Texture Type = Sprite (2D and UI)` (`textureType: 8`)
    - `Filter Mode = FilterMode.Point (no filter)` (`filterMode: 0`)
    - `Compression = TextureImporterCompression.Uncompressed` (`textureCompression: 0`)
    - `Generate Mip Maps = false` (`enableMipMap: 0`)
    - **Pixels Per Unit (PPU):**
      - `64f`: Characters and pure Zombie/Mutant animated `64x64` sheets — unmasked `Survivor` (`spr_survivor_unmasked_walk.png`) and `Walker`, `Runner`, `MilitaryZombie`, `IrradiatedBrute` (`spr_zombie_walker_walk.png`, `spr_zombie_runner_walk.png`, `spr_zombie_military_walk.png`, `spr_irradiated_brute_walk.png`; **no animals**).
      - `32f`: High-detail `32x32` DayZ terrain tiles & `128x128` (`4x4`) `wang-corner16` transition sheets (preserving `1 tile = 1.0 world unit` with 4x pixel detail), firearms & melee weapons (`wpn_hatchet`, `wpn_sniper_rifle`), barrels, crates, barricades, vehicles, and `48x48`/`64x64` structures/props (`prop_radiation_barrel`, `prop_sandbag_barricade`, `prop_military_crate`, `prop_wrecked_car`, `prop_military_tent`, `prop_abandoned_house`).
      - `24f`: Trees and coastal vegetation (`48x48` HQ `prop_pine_tree_hq`, `prop_dead_tree_hq`; legacy `prop_coastal_palm`, `prop_dead_tree`, `prop_coastal_pine`) and `24x24` DayZ consumable items (`item_bandage`, `item_water_bottle`).
      - `16f`: Legacy `16x16` terrain tiles, `16x16` collectible items (`item_medkit`, `item_ration`, `item_antirad`), projectiles, and circular shadows.

---

## 3. Pixel Art Asset Pipeline Skills (`.agents/skills/`)
To enforce the 8-bit pixel art rules consistently across all generated artwork, the repository includes four project-local Antigravity skills under `.agents/skills/`.

- **Workflow Overview:**
  1. Generate raw pixel-art renders on a flat, high-contrast chroma-key background (e.g., `#FF00FF`) using Antigravity's **Nano Banana** (`image-generator` subagent) and save raw outputs + QA artifacts under `Sprites/Generated/`.
  2. Post-process raw outputs into crisp, game-ready 8-bit RGBA PNGs under `Assets/Sprites/Generated/` using standalone Python scripts executed via `uv run` (PEP 723 inline dependencies for zero manual environment setup).
  3. Visually inspect outputs and validate all PNGs and Unity `.meta` import settings with `pixel-asset-qa` before committing.

- **Installed Skill Suite & Entry Points:**
  - **`.agents/skills/pixel-static-sprite/`** (`SKILL.md`, `scripts/process_static_sprite.py`):
    - Static top-down 8-bit sprites (props, trees, weapons, loot items, structures) with border flood-fill/global chroma-key removal, JPEG chroma despill, strict `0`/`255` alpha binarization, `mode`/`median`/`nearest` pixel-grid downsampling, despeckle cleanup, palette quantization, optional 1px dark outline, and `.report.json` output.
    - **Shared Palette Reference:** `.agents/skills/pixel-static-sprite/references/dying_horizon_palette.json` (curated 32-color Dying Horizon post-apocalyptic palette with 5 presets: `master`, `coastal_terrain`, `props_ruins`, `weapons_gear`, `mutants_radiation`, plus Unity PPU rules).
  - **`.agents/skills/pixel-spritesheet/`** (`SKILL.md`, `scripts/process_spritesheet.py`):
    - Multi-frame animation sheets (walk, idle, attack, death) with grid slicing (`--cols`/`--rows`), connected-component `--auto-detect`, or folder packing; uniform cross-frame scaling and `bottom-center`/`center` anchor alignment (zero foot jitter); shared cross-frame palette quantization (zero color flicker); Unity-ready `.manifest.json`; optional individual frame export (`--export-frames`); and animated QA `--preview-gif`.
  - **`.agents/skills/pixel-tileset/`** (`SKILL.md`, `scripts/process_tileset.py`):
    - Subcommands `tile` (with feature-preserving `--downsample salient`, `--crop-box`, toroidal `--make-seamless`, and 3x3 seam preview), `slice`, `transitions` (`wang-corner16` 4x4 sheets and `cardinal16` 4-bit RuleTile bitmask sheets with `.tileset.json` metadata and 8x8 `--preview-map`), and `check-seamless`.
  - **`.agents/skills/pixel-asset-qa/`** (`SKILL.md`, `scripts/validate_pixel_assets.py`):
    - Audits PNGs and Unity 6 `.meta` files for RGBA format, zero partial-alpha pixels, retro color limit (`<= 32`), native 16/24/32/48/64/128 grid multiples, and Unity import settings (`textureType: 8`, `filterMode: 0`, `enableMipMap: 0`, `textureCompression: 0`, category PPU `64/32/24/16` including `32x32`/`128x128` DayZ terrain tiles at `32f` and `24x24` items at `16f`/`24f`). Exits `0` on pass and non-zero on failure.

- **Pipeline Verification Commands:**
  ```powershell
  # Validate all generated sprites and Unity .meta settings
  uv run .agents/skills/pixel-asset-qa/scripts/validate_pixel_assets.py Assets/Sprites/Generated --recursive

  # Run automated unit & integration tests for all 4 pixel-art pipeline scripts
  uv run --with pytest --with pillow --with numpy pytest .agents/skills/tests/test_pixel_pipeline.py -v
  ```

---

## 4. Workspace & Repository Structure
```text
Dying-Horizon/                                   # Official Git repository & Unity 6 URP 2D project root
├── AGENTS.md                                    # Single governance & architecture guide for agents/developers
├── .gitignore                                   # Blocks secrets, Unity caches, Build/, staged wwwroot/* (keeps .gitkeep), root *.csproj/*.sln, Server bin/obj
├── .dockerignore                                # Keeps Docker & GCP Cloud Build contexts minimal (Packages + Server)
├── .env.example                                 # Documented DH_* server configuration template (zero secrets)
├── docker-compose.yml                           # Local containerized server runner (context: ., Server/Dockerfile)
├── .agents/
│   └── skills/                                  # Project-local Pixel Art Asset Pipeline skills (Nano Banana + uv)
│       ├── pixel-static-sprite/                 # Static sprite processor & dying_horizon_palette.json
│       ├── pixel-spritesheet/                   # Multi-frame spritesheet processor, manifest & GIF QA
│       ├── pixel-tileset/                       # Seamless tile, Wang/cardinal transition & 3x3 preview processor
│       ├── pixel-asset-qa/                      # Automated PNG & Unity .meta validator
│       └── tests/test_pixel_pipeline.py         # Automated pytest suite for all 4 pixel pipeline skills
├── Packages/
│   ├── manifest.json                            # Unity Package Manager manifest
│   └── com.dyinghorizon.shared/                 # Embedded UPM package: shared pure-C# 9.0 ECS & WorldGen
│       ├── package.json
│       └── Runtime/
│           ├── DyingHorizon.Shared.asmdef       # Pure C# ("noEngineReferences": true)
│           ├── Components/                      # Core, Player, Combat, Enemy, Loot, CombatEvent structs
│           ├── Ecs/                             # Entity, ComponentStore<T>, EcsWorld, SpatialHashGrid
│           ├── Math/                            # Vec2, DeterministicRng (SplitMix64/Xoshiro128**), FastNoise2D
│           ├── Protocol/                        # Binary Protocol v2 wire codecs (C2S/S2C), PacketWriter/Reader, INetworkTransport
│           ├── Systems/                         # 7 deterministic simulation systems shared by server & client
│           └── World/                           # WorldConfig, BiomeAndTileTypes, WorldChunk, WorldGenerator, WorldCollision
├── Server/
│   ├── DyingHorizon.Server.sln                  # .NET 8 solution (Shared, Server, Shared.Tests, Server.Tests)
│   ├── Dockerfile                               # Multi-stage .NET 8 container (sdk:8.0 -> aspnet:8.0, non-root, :8080)
│   ├── .dockerignore                            # Server-scoped Docker ignore rules
│   ├── run-local.ps1                            # One-command Windows PowerShell local server launcher
│   ├── run-local.sh                             # One-command Linux/macOS Bash local server launcher
│   ├── DyingHorizon.Shared/                     # netstandard2.1 csproj compiling Packages/com.dyinghorizon.shared/Runtime
│   ├── DyingHorizon.Server/                     # ASP.NET Core 8 Kestrel authoritative server (/, /ws, /healthz, /readyz, /status, /metrics)
│   │   ├── Config/                              # ServerOptions.cs
│   │   ├── Network/                             # WebSocketConnection, ClientSession, InterestManager, PwaStaticFileMiddleware.cs
│   │   ├── Observability/                       # ServerMetrics (tick p50/p95/max & Prometheus text exporter)
│   │   ├── Simulation/                          # ServerWorldRunner & GameServerHost (20 Hz fixed tick loop)
│   │   ├── wwwroot/                             # Staged WebGL PWA static root (contents gitignored; .gitkeep tracked)
│   │   │   └── .gitkeep
│   │   ├── appsettings.json                     # Default server configuration
│   │   └── Program.cs                           # Kestrel, WebSocket & PWA static middleware bootstrap
│   ├── DyingHorizon.Shared.Tests/               # xUnit tests for ECS, DayZ WorldGen, GameplaySystems, Protocol v2
│   └── DyingHorizon.Server.Tests/               # Live Kestrel integration, PWA hosting, DayZ/resync regressions & 64/100-bot load tests
├── Deploy/
│   └── gcp/                                     # Google Cloud Platform deployment automation
│       ├── cloudbuild.yaml                      # Cloud Build -> Artifact Registry -> Cloud Run pipeline
│       ├── prepare-pwa-release.ps1              # Stages PWA release (SHA-256 sw.js hash, .br/.gz, size report)
│       ├── prepare-pwa-release.sh               # Bash equivalent of prepare-pwa-release.ps1
│       ├── deploy-pwa-cloudrun.ps1              # Tier-1 single-origin Cloud Run PWA + /ws deploy (PowerShell)
│       ├── deploy-pwa-cloudrun.sh               # Tier-1 single-origin Cloud Run PWA + /ws deploy (Bash)
│       ├── deploy-pwa-cdn-split.ps1             # Tier-2 GCS + Cloud CDN PWA + Cloud Run /ws deploy (PowerShell)
│       ├── deploy-pwa-cdn-split.sh              # Tier-2 GCS + Cloud CDN PWA + Cloud Run /ws deploy (Bash)
│       ├── deploy-cloudrun.ps1                  # Parameterized Windows PowerShell server-only Cloud Run deploy
│       ├── deploy-cloudrun.sh                   # Parameterized Bash server-only Cloud Run deploy
│       ├── deploy-gce.sh                        # Optional GCE Container-Optimized OS deploy script
│       └── README.md                            # Local/LAN PWA, Cloud Run, GCS+CDN, GCE & wss:// wiring guide
├── Documentacao/
│   ├── ARCHITECTURE_ECS_MULTIPLAYER.md          # Authoritative architectural specification (ARCH-ECS-MP-001)
│   ├── GDD/                                     # Game Design Document (Markdown, DOCX, PDF)
│   ├── Esbocos_Detalhados/                      # Detailed sketch breakdowns and zone docs
│   └── Referencias_Academicas/                  # Academic templates and university reference assets
├── Concept_Art_e_Mapas/                         # Visual sketches, zone concepts, monster designs, and UI mockups
├── Sprites/                                     # Raw source sprites, frames, tilesets & Generated/ QA previews (outside Assets/)
│   ├── Armas/                                   # Original weapon and projectile sprites
│   ├── Inimigos/                                # Legacy raw enemy source frames (active DayZ zombies live in Assets/Sprites/Generated/Mutants/)
│   ├── Personagens/                             # Survivor (idle and walk cycle frames)
│   ├── Tilemaps/                                # Coastal Zone (props, 16x16 Wang tiles, tilesets, ocean waves)
│   └── Generated/                               # Raw Nano Banana renders, 3x3 seam previews, manifests, and QA GIFs
├── Assets/
│   ├── Editor/                                  # Editor builders & WebGL pipeline (SetupMultiplayerScene.cs, BuildSampleScene.cs, WebOptimizer.cs, WebShaderStripper.cs)
│   ├── Plugins/
│   │   └── WebGL/
│   │       └── DyingHorizonWebSocket.jslib      # Browser-native WebSocket + zero-alloc mobile touch P/Invoke bridge
│   ├── Scenes/
│   │   ├── MultiplayerScene.unity               # Multiplayer-first ECS client scene
│   │   └── SampleScene.unity                    # Preserved single-player prototype baseline scene
│   ├── Scripts/
│   │   ├── Networking/                          # DyingHorizon.Client.asmdef: Unity 6 DayZ ECS client, atmosphere, camera, WebGL PWA bridge & 2D presentation
│   │   │   ├── ClientAtmosphereController.cs    # Synchronized Day/Night tint, procedural Flashlight Cone & bleeding vignette
│   │   │   ├── ClientCameraFollow2D.cs          # Standalone smooth 2D camera follower (zero embedded MonoScripts in scene)
│   │   │   └── ...                              # MultiplayerBootstrap, ClientEcsSession, ClientPredictionController, ClientChunkRenderer, EntityViewManager, ClientHudBridge, ClientInputCollector, ClientVisualHelpers, WebSocketClientTransport, WebGlPwaBridge
│   │   ├── Environment/                         # Legacy coastal generator, YSort2D, TreeCanopyFader2D
│   │   └── *.cs                                 # Legacy single-player gameplay scripts (kept intact for reference)
│   ├── Settings/
│   │   └── DefaultClientConfig.asset            # Default ClientConfig ScriptableObject for MultiplayerScene
│   ├── Sprites/
│   │   ├── Generated/                           # Pipeline-processed 8-bit PNGs (Characters, Mutants, Tiles, Props, Items, Weapons)
│   │   └── ...                                  # Imported coastal/character/weapon sprites with strict 8-bit settings
│   ├── Tilemaps/                                # Coastal Zone RuleTiles, tilesets, and Generated/ tiles
│   ├── WebGLTemplates/
│   │   └── DyingHorizonPWA/                     # Adaptive mobile/desktop PWA shell (index.html, manifest.webmanifest, sw.js, pwa.js/css, icons/)
│   └── link.xml                                 # Minimal IL2CPP code-stripping preservation for WebGL High stripping
└── ProjectSettings/                             # Unity 6 project configuration
```

---

## 5. Multiplayer-First ECS Architecture (Client & Server + GCP Deployment)
Dying Horizon uses a **multiplayer-first, server-authoritative Entity-Component-System (ECS)** architecture across both the dedicated .NET 8 server and the Unity 6 client, engineered to run massive concurrent player sessions in a single persistent world.

- **Architectural Specification:** [Documentacao/ARCHITECTURE_ECS_MULTIPLAYER.md](Documentacao/ARCHITECTURE_ECS_MULTIPLAYER.md) (`ARCH-ECS-MP-001`).

### 5.1. Shared Pure-C# ECS Core (`DyingHorizon.Shared`)
- **Zero-Duplication Source Sharing:** Lives in the embedded UPM package at `Packages/com.dyinghorizon.shared/Runtime/` (`DyingHorizon.Shared.asmdef` with `"noEngineReferences": true`) and is compiled directly by `Server/DyingHorizon.Shared/DyingHorizon.Shared.csproj` (`netstandard2.1`, `<LangVersion>9.0</LangVersion>`).
- **Strict Portability Invariant:** All code under `Packages/com.dyinghorizon.shared/Runtime/` MUST remain pure C# 9.0 with **zero** `UnityEngine.*` / `UnityEditor.*` references (no file-scoped namespaces, no `required`, no collection expressions, no `global using`).
- **Namespaces:** `DyingHorizon.Shared.Ecs`, `DyingHorizon.Shared.Components`, `DyingHorizon.Shared.Systems`, `DyingHorizon.Shared.World`, `DyingHorizon.Shared.Math`, `DyingHorizon.Shared.Protocol`.
- **Core Runtime:** Generation-safe `Entity`, dense sparse-set `ComponentStore<T>` (`O(1)` swap-and-pop), `EcsWorld` (including synchronized `WorldTimeOfDay`, `360s` 6-minute Day/Night cycle starting at `0.38f`), pooled `SpatialHashGrid`, deterministic RNG (`SplitMix64` + `Xoshiro128**`), and 7 deterministic gameplay systems executed in fixed order:
  1. `SpatialIndexSystem`
  2. `PlayerMovementSystem` — DayZ Sprint & Stamina (`ActionFlags.Sprint` boosts `4.5 -> 6.6` tiles/s while `Stamina > 5`, draining `22/s` and regenerating `16/s`, halved per starving/dehydrated threshold `< 25`), plus lockstep `StepSinglePlayer(..., ref vitals, ...)` for client prediction.
  3. `WeaponCombatSystem` — Silent Melee Hatchet (`ActiveSlot == -1`, `0.55s` cooldown, `1.6` range, `32` dmg, `0.45` knockback, zero ammo, `CombatEventType.MeleeSwing`) + 4 firearms in `WeaponCatalog`: `0` Pistol M1911, `1` Pump Shotgun, `2` AK Assault Rifle, and `3` Hunting Rifle (`SlotHuntingRifle`, `75` dmg, `0.85` rps, `28` vel, `5` mag / `20` reserve).
  4. `ProjectileSystem`
  5. `MutantAISystem` — Pure zombie/mutant roster (`MutantKind`: `Walker = 0`, `Runner = 1`, `MilitaryZombie = 2`, `IrradiatedBrute = 3`; **zero animals**). Gunshots (`ShotFired`) alert zombies within `16` tiles (`GunshotAlertRadius`) while `MeleeSwing` is silent; melee hits roll per-class `BleedChance` to inflict `SurvivorStatusFlags.Bleeding`.
  6. `SurvivalVitalsSystem` — Advances `EcsWorld.WorldTimeOfDay`, drains `2.5 HP/s` while bleeding, syncs `SurvivorStatusFlags.Irradiated`, and processes backpack `QuickUseSlot` actions (`Bandage`: cure bleed `+15 HP`; `Medkit`: cure bleed `+55 HP`; `Ration`: `+45 Hunger / +5 HP`; `Water`: `+50 Thirst / +15 Stamina`; `AntiRad`: `-45 Rad`; emits `CombatEventType.ItemUsed`).
  7. `LootAndPickupSystem` — Stores DayZ consumables (`Bandage`, `WaterBottle`, `Medkit`, `Ration`, `AntiRad`, cap `5` each via `SurvivorInventory`, initialized with starter kit via `EnsureStarterKit()`) or auto-consumes when full and the relevant stat is low.
- **Protocol v2 (`ProtocolConstants.ProtocolVersion = 2`):**
  - `C2S_Input` carries `byte QuickUseSlot` alongside `ActionFlags` (including `Sprint`), aim, movement, and weapon slot (`-1` Hatchet through `3` Hunting Rifle).
  - `S2C_WorldSnapshot` carries `float WorldTimeOfDay` and an extended `LocalPlayerVitalsDto` (`Stamina`, `StatusFlags`, `Bandages`, `Medkits`, `Rations`, `WaterBottles`, `AntiRads`).

### 5.2. Authoritative Dedicated Server (`DyingHorizon.Server`)
- **Runtime:** ASP.NET Core 8 Kestrel server (`Server/DyingHorizon.Server/DyingHorizon.Server.csproj`, namespaces `DyingHorizon.Server.{Config,Network,Observability,Simulation}`).
- **Network Protocol & Interest Management:**
  - Compact binary little-endian Protocol v2 packets (`C2S 0x01–0x04`, `S2C 0x81–0x85`) over WebSockets (`GET /ws`) behind `INetworkTransport` / `IConnection` with bounded `DropOldest` channels (128 inbound / 32 outbound), `4096`-byte max frame size, non-zero `QuickUseSlot` input latching, and `<= 60 pkt/s` inbound rate limiting.
  - 20 Hz single-threaded fixed-tick loop (`GameServerHost` / `ServerWorldRunner`, `50 ms` tick budget).
  - `InterestManager` filters world snapshots via `SpatialHashGrid` Area of Interest (`enter = 28` tiles, `exit = 32` tiles with hysteresis, dirty-only entity state deltas) to scale cleanly to 100+ concurrent players (`< 25 KB/s` downstream per client).
- **Server-Side Vanishing-Entity Safeguards:**
  - **Local-Player AOI Priority (`InterestManager.cs`):** `session.PlayerEntity` is always processed **first** before iterating `_aoiQueryBuffer` so hitting `MaxSnapshotEntities` in a dense hotspot can never skip the local player, and the exit loop explicitly guards `visibleNetId == session.PlayerNetId` so the local player can never be emitted in `ExitedNetIds`.
  - **DropOldest Resync Recovery (`WebSocketConnection.cs`, `ClientSession.cs`, `InterestManager.cs`):** Outbound `DropOldest` channel drops increment `ServerMetrics.DroppedOutboundPackets` (`dh_dropped_outbound_packets_total`) and trigger `ClientSession.MarkNeedsFullResync()`; on the next tick, `InterestManager` consumes `NeedsFullResync`, clears `VisibleEntities` + `LastSentStates`, and re-emits fresh `Entered` records for every in-scope entity so stalled clients never lose visibility permanently.
- **HTTP Endpoints (`http://0.0.0.0:<PORT|DH_PORT>`, default `8080`):**
  - `GET /` — Production static Unity WebGL PWA bundle (`PwaStaticFileMiddleware.cs`, served from `DH_PWA_ROOT` after API/WS routes).
  - `GET /ws` — Binary WebSocket gameplay endpoint.
  - `GET /healthz` — Liveness probe (`status`, `tick`).
  - `GET /readyz` — Readiness probe (`loadedChunks`, `totalEntities`, returns `503` while booting).
  - `GET /status` — Live JSON telemetry (world seed, dimensions, `worldTimeOfDay`, active/max players, entity count, loaded chunks, tick `p50`/`p95`/`max` ms, uptime).
  - `GET /metrics` — Prometheus text exposition (`dh_active_players`, `dh_total_entities`, `dh_tick_duration_ms_*`, `dh_dropped_outbound_packets_total`, packet/byte counters).
- **Environment Configuration (`.env.example`):** `PORT` / `DH_PORT` (`8080`), `DH_WORLD_SEED` (`2026`), `DH_CHUNKS_X` (`16`, clamped `4..32`), `DH_CHUNKS_Y` (`16`, clamped `4..32`), `DH_MAX_PLAYERS` (`100`), `DH_TICK_RATE` (`20`), `DH_AOI_RADIUS` (`28`), `DH_PVP_ENABLED` (`false`), `DH_PWA_ROOT` (`wwwroot`), `DH_ALLOWED_ORIGINS` (`*`).

### 5.3. Bounded Deterministic Procedural World Generation
- `WorldConfig`, `WorldGenerator`, and `WorldCollision` generate a chunk-order-invariant bounded island (`16x16` chunks of `16x16` tiles = `256x256` default, configurable up to `32x32` chunks, default `seed = 2026`) so clients reconstruct terrain locally with **zero terrain network bandwidth**.
- Enforces an impassable `DeepOcean` world border, generates 7 layered biomes (`DeepOcean`, `ShallowCoast`, `CoastalBeach`, `CoastalGrass`, `UrbanRuins`, `IndustrialWasteland`, `RadiationZone`), radiation hotspots, organic road networks (`TileType.AsphaltRoad` highway ring loop + 4 cross-island arterials + 4 dirt connector trails), deterministic POIs (**4 Military Checkpoints/Roadblocks, 4 Coastal Villages, 2 Inland Towns**), DayZ structures/props (`MilitaryTent`, `AbandonedHouse`, `SandbagBarricade`, `WreckedCar`, `ShippingContainer`, `MilitaryCrate`, `RadiationBarrel`, trees), pure zombie/mutant spawn anchors (`Walker`, `Runner`, `MilitaryZombie`, `IrradiatedBrute` — **zero animals**), DayZ loot/weapon tables (including `Bandage`, `WaterBottle`, and `SlotHuntingRifle`), and safe coastal player spawn points (`GetPlayerSpawnPoints`).

### 5.4. Unity 6 Client ECS & 2D Presentation Bridge (`DyingHorizon.Client`)
- **Assembly:** `Assets/Scripts/Networking/DyingHorizon.Client.asmdef` (namespace `DyingHorizon.Client`; references `DyingHorizon.Shared`, `Unity.InputSystem`, `Unity.TextMeshPro`, `Unity.2D.Tilemap.Extras`; self-contained with zero dependency on `Assembly-CSharp`).
- **Core Client Components:**
  - `MultiplayerBootstrap` & `ClientConfig` (`Assets/Settings/DefaultClientConfig.asset`; supports `-serverUrl=...` and `-playerName=...` CLI overrides plus a toggleable `[F1]` quick-connect & telemetry overlay for local `ws://` or GCP `wss://` servers). Clears all pooled entity views (`entityViewManager?.ClearAllViews()`) in `HandleWelcomeReceived` and on unexpected disconnect to prevent stale NetId collisions on auto-reconnect.
  - `ClientCameraFollow2D.cs` (`Assets/Scripts/Networking/ClientCameraFollow2D.cs`) — Standalone smooth 2D camera follower (extracted from embedded scene scripts so `MultiplayerScene.unity` has **zero** embedded `!u!115` MonoScripts).
  - `ClientAtmosphereController.cs` (`Assets/Scripts/Networking/ClientAtmosphereController.cs`) — Synchronized Day/Night ambient tint driven by `WorldTimeOfDay` (capped ~54% night darkness), zero-shader procedural player Flashlight Cone cutout & warm beam glow, and pulsing red bleeding/low-HP vignette.
  - `WebSocketClientTransport` & `WebGlPwaBridge` (browser-native `DyingHorizonWebSocket.jslib` on WebGL with zero thread/GC overhead; async `ClientWebSocket` marshaling binary frames to the Unity main thread on Editor/Standalone).
  - `ClientEcsSession` & `ClientPredictionController` (client `EcsWorld(isServer: false)`, Protocol v2 snapshots/vitals/`WorldTimeOfDay`, 64-slot input ring buffer running lockstep `PlayerMovementSystem.StepSinglePlayer` with sprint/stamina prediction, server snapshot reconciliation, and `100 ms` remote entity interpolation).
  - `ClientInputCollector` (`UnityEngine.InputSystem`: `WASD`/Arrows, `[Shift]` sprint, 360° mouse aim, `[0]`/`[Q]` silent Hatchet `ActiveSlot = -1`, `[1]`–`[4]` firearms Pistol/Shotgun/AK/Hunting Rifle, `[5]`–`[9]`/`[B]`/`[H]` backpack quick-use Bandage/Medkit/Ration/Water/AntiRad, `[R]` reload, `[E]` interact, `[M]` minimap toggle, `[Space]`/`[Enter]` respawn).
  - `ClientChunkRenderer` (`5x5` deterministic chunk window rendering all 9 HQ `32x32` DayZ tiles at `32f` PPU + 5 `128x128` `4x4` `wang-corner16` transition sheets across 4 Tilemaps + pooled Y-sorted/canopy-faded DayZ structures, props, and trees).
  - `EntityViewManager` (pooled 2D views for the unmasked 4-frame human-faced survivor, all 5 weapons including Hatchet cleave VFX and Hunting Rifle, all 4 pure zombie/mutant classes — zero animals — DayZ loot items, blood bursts, tracers, camera shake, and world popups).
  - `ClientHudBridge` (English DayZ Survival HUD: Day/Night clock, color-coded HP/Stamina/Hunger/Thirst/Radiation bars, flashing `BLEEDING [B]` alert, zone/supplies/kills header, active weapon + survival belt, live `128x128` procedural DayZ Terrain Minimap `[M]`, online players, and RTT ping).
- **Client-Side Vanishing-Entity Safeguards:**
  - **`ClientYSort2D` (`ClientVisualHelpers.cs`):** Clamps entity and prop sorting to `[100..30000]` (`Mathf.Clamp(16000 - Mathf.RoundToInt(baseY * 16f) + sortingOrderOffset, 100, 30000)` with shadow `>= 50` and `z = 0f`) so no sprite ever sorts behind Tilemaps (`sortingOrder` `-25..-10`) anywhere across `256x256`–`512x512` maps.
  - **`EntityViewManager.cs`:** Pins projectiles to `sortingOrder = 31000` (above the Y-sort band), forces `MainRenderer.enabled = true` on active views, and keeps `z = 0f`.
- **Scene Builder:** Open or regenerate `Assets/Scenes/MultiplayerScene.unity` in Unity via menu **`DyingHorizon/Setup Multiplayer Client Scene`** (`Assets/Editor/SetupMultiplayerScene.cs`). Legacy `Assets/Scenes/SampleScene.unity` remains preserved.

### 5.5. Local Run, Test & GCP Deployment Commands
```powershell
# Run dedicated server locally (Windows PowerShell)
.\Server\run-local.ps1

# Run dedicated server locally (Linux/macOS/Bash)
./Server/run-local.sh

# Run dedicated server via Docker Compose (repo root build context)
docker compose up --build

# Build and run all unit, integration, and 64/100-bot live load tests (0 warnings allowed)
dotnet test Server/DyingHorizon.Server.sln -c Release /p:TreatWarningsAsErrors=true

# Deploy dedicated server to GCP Cloud Run (Windows PowerShell)
.\Deploy\gcp\deploy-cloudrun.ps1 -ProjectId <GCP_PROJECT_ID>

# Deploy dedicated server to GCP Cloud Run (Linux/macOS/Bash)
./Deploy/gcp/deploy-cloudrun.sh --project <GCP_PROJECT_ID>

# Optional: Deploy to GCE Container-Optimized OS (for >60-minute sessions / future UDP)
./Deploy/gcp/deploy-gce.sh --project <GCP_PROJECT_ID>
```
- Cloud Run deployments use `Deploy/gcp/cloudbuild.yaml` (`--min-instances=1 --max-instances=1 --no-cpu-throttling --timeout=3600 --cpu=2 --memory=1Gi --port=8080`) so the single persistent ECS world stays warm for WebSocket connections (`wss://<service-url>/ws`). See [Deploy/gcp/README.md](Deploy/gcp/README.md) for IAM prerequisites, cost tips, and Unity `ClientConfig` wiring.

### 5.6. PWA-First WebGL Client, Aggressive Bundle Optimization & Multi-Tier Caching
- **Thin-Client Stripping & Aggressive WebGL Optimization:**
  - `DH_WEBGL_THIN_CLIENT` gates 5 server-only ECS systems (`WeaponCombatSystem`, `ProjectileSystem`, `MutantAISystem`, `SurvivalVitalsSystem`, `LootAndPickupSystem`) out of WebGL builds while preserving `PlayerMovementSystem` and `SpatialIndexSystem` for local prediction.
  - `Assets/Editor/WebShaderStripper.cs` (`IPreprocessShaders`) strips unused 3D, XR, lightmap, fog, shadow, HDR, instancing, and deferred shader variants on WebGL while keeping URP 2D, Sprites, UI, and TextMeshPro shaders intact.
  - 26 unused Unity packages and built-in modules were pruned from `Packages/manifest.json`, paired with minimal IL2CPP preservation in `Assets/link.xml`.
  - `Assets/Editor/WebOptimizer.cs` enforces `Brotli` compression (`decompressionFallback = false`), `DiskSizeLTO`, `ManagedStrippingLevel.High`, `Il2CppCodeGeneration.OptimizeSize`, `wasm2023 = true`, `nameFilesAsHashes = true`, `dataCaching = false`, WebGL `Quality = Very Low` (`vSync = 0`, `shadows = 0`, `AA = 0`), `maximumMemorySize = 512 MB` (iOS Safari safe), and `Application.targetFrameRate = -1`.
  - Verified **9.14 MB** total cold mobile download (`6.22 MB` `.wasm.br`, `2.82 MB` `.data.br`, `68.8 KB` `.framework.js.br`, `6.3 KB` `.loader.js.br`, plus app shell and 8-bit icons — well below the 15 MB mobile budget).
- **Adaptive Mobile & Desktop PWA (`Assets/WebGLTemplates/DyingHorizonPWA/`):**
  - `Assets/Plugins/WebGL/DyingHorizonWebSocket.jslib` + `WebGlPwaBridge.cs` provide a browser-native binary WebSocket transport (`arraybuffer`, bounded 256-frame drop-oldest queue, zero JSON/base64/`SendMessage` allocations) and a zero-alloc 8-float mobile touch input bridge.
  - Automatic server discovery on WebGL resolves `?server=` query overrides, then `window.DH_CONFIG.serverUrl` (`config.js`), then same-origin `wss://<host>/ws` (or `ws://<host>/ws` locally).
  - Responsive HTML/CSS dual-stick touch controls (`pwa.css` + `pwa.js`, `~13.3 KB` raw combined, zero external CDNs) appear automatically on coarse-pointer/mobile devices (left movement stick with `>= 85%` outer-ring auto-sprint + `RUN` toggle, right 360° aim stick with auto-fire ring, `FIRE`/`RLD`/`USE`/`RESPAWN` buttons, bleeding-pulsing `BND` quick-heal button, and `AXE`/`1`/`2`/`3`/`4` weapon pills), alongside an installable `manifest.webmanifest`, crisp 8-bit `icons/`, and `sw.js` Service Worker (cache-first for content-hashed `Build/*`, strict network-only bypass for `/ws`, `/healthz`, `/readyz`, `/status`, `/metrics`).
- **Production Multi-Tier HTTP Caching (`Server/DyingHorizon.Server/Network/PwaStaticFileMiddleware.cs`):**
  - Serves pre-compressed `.br` and `.gz` artifacts with `Content-Encoding`, `Vary: Accept-Encoding`, and exact inner MIME types (`application/wasm`, `application/javascript; charset=utf-8`, `application/octet-stream`, `application/json; charset=utf-8`), plus transparent `Accept-Encoding` negotiation (`.br` preferred over `.gz`).
  - Applies strict per-tier `Cache-Control` and `ETag`/`304 Not Modified` validation: `public, max-age=31536000, immutable` for content-hashed `Build/*`, `no-cache, no-store, must-revalidate` for `sw.js`, `no-cache, must-revalidate` for app-shell entrypoints (`index.html`, `manifest.webmanifest`, `config.js`), and `public, max-age=86400, stale-while-revalidate=604800` for unhashed shell assets (`pwa.css`, `pwa.js`, `icons/*`).
  - Enforces path-traversal and dotfile protection, security/PWA headers (`X-Content-Type-Options: nosniff`, `Referrer-Policy`, `Service-Worker-Allowed: /`), and configurable CORS (`DH_ALLOWED_ORIGINS`).
- **PWA Build, Staging, Local Run & GCP Deploy Workflow:**
  1. **Build in Unity 6 Editor:** Run menu **`DyingHorizon/WebGL/Build Optimized PWA`** (`Assets/Editor/WebOptimizer.cs` -> outputs to `Build/WebGL/`).
  2. **Stage Release, Run Locally & Deploy to GCP:**
     ```powershell
     # Stage release bundle (SHA-256 sw.js hash, .br/.gz pre-compression, size report) & copy to server wwwroot/
     .\Deploy\gcp\prepare-pwa-release.ps1 -CopyToServerWwwroot

     # Run dedicated server + PWA locally (open http://127.0.0.1:8080/ in browser)
     .\Server\run-local.ps1

     # Tier-1 Single-Origin GCP Cloud Run deploy (PWA + /ws on one HTTPS/WSS origin)
     .\Deploy\gcp\deploy-pwa-cloudrun.ps1 -ProjectId <GCP_PROJECT_ID>

     # Tier-2 Global Edge CDN deploy (Static PWA on GCS + Cloud CDN, /ws on Cloud Run)
     .\Deploy\gcp\deploy-pwa-cdn-split.ps1 -ProjectId <GCP_PROJECT_ID> -BucketName <GCS_BUCKET>
     ```
     *(Equivalent Bash scripts `prepare-pwa-release.sh`, `deploy-pwa-cloudrun.sh`, and `deploy-pwa-cdn-split.sh` are available under `Deploy/gcp/`; see [Deploy/gcp/README.md](Deploy/gcp/README.md) for full instructions.)*

---

## 6. Core Gameplay Systems (Baseline Specification)
The gameplay rules below define the baseline mechanics implemented in the shared ECS simulation and Unity 2D presentation layer (preserving parity with the original single-player prototype scripts under `Assets/Scripts/`).

### 6.1. Controls, Movement & Survival (`PlayerMovementSystem`, `SurvivalVitalsSystem`, `PlayerController2D.cs`)
- **Movement & Sprint:** `[W]`, `[A]`, `[S]`, `[D]` (or arrow keys) with diagonal vector normalization (`moveSpeed = 4.5f`), plus `[Shift]` DayZ Sprint (`6.6f` tiles/s while `Stamina > 5`, draining `22/s`, regenerating `16/s`, penalized when starving or dehydrated `< 25`).
- **Bleeding, Bandaging & Backpack Quick-Use:** Zombie melee hits can inflict `Bleeding` (`-2.5 HP/s` + pulsing vignette + HUD alert). Quick-use slots `[5]`/`[B]`/`[H]` Bandage, `[6]` Medkit, `[7]` Ration, `[8]` Water Bottle, and `[9]` Anti-Rad consume carried supplies (cap `5` per item; starter kit granted on spawn/respawn).
- **Atmosphere & Navigation:** Synchronized Day/Night cycle (`WorldTimeOfDay`, 6-minute cycle) with procedural player Flashlight Cone (`ClientAtmosphereController.cs`) and toggleable live procedural Terrain Minimap (`[M]`).
- **8-Bit Animation Cycle:** 4-frame foot-locked walk cycle for the unmasked human-faced survivor (`spr_survivor_unmasked_walk.png`, `64f` PPU) with automatic horizontal mirroring (`spriteRenderer.flipX`) driven by movement/aim.

### 6.2. Weapons & Combat (`WeaponCombatSystem`, `ProjectileSystem`, `WeaponController2D.cs`, `Projectile2D.cs`)
- **Keyboard Selection (or Mouse Wheel):**
  - `[0]` / `[Q]`: Silent Melee Hatchet (`ActiveSlot = -1`, `wpn_hatchet.png`, zero ammo, melee cleave that does not alert distant zombies).
  - `[1]`: Pistol M1911 (`ActiveSlot = 0`, fast fire rate, pinpoint accuracy).
  - `[2]`: Pump Shotgun (`ActiveSlot = 1`, 5-pellet cone spread, high close-range impact).
  - `[3]`: AK Assault Rifle (`ActiveSlot = 2`, high-velocity continuous fire).
  - `[4]`: Hunting Rifle (`ActiveSlot = 3`, `wpn_sniper_rifle.png`, high-damage long-range precision shot).
- **Aim & Trigger:** Free 360° aiming toward the mouse cursor world position. Left-click performs a silent melee cleave (Hatchet) or fires authoritative ballistic projectiles with recoil, muzzle flash, tracers, and gunshot sound alerts (`16`-tile zombie aggro radius).
- **Combat Feedback:** Red damage flash (`hitFlashTimer`), directional knockback, pixel blood bursts, floating world popups, and server-authoritative hit confirmation against zombies/mutants (and optional PvP when `DH_PVP_ENABLED=true`).

### 6.3. Procedural World & Coastal Topography (`WorldGenerator`, `ClientChunkRenderer`, `CoastalProceduralGenerator.cs`)
- **Deterministic Seed:** Reproducible generation configured via `seed: 2026` (scaled to bounded multi-chunk generation across all 7 biomes in `DyingHorizon.Shared.World`).
- **Layered Topography & DayZ POIs:**
  - Deep ocean world boundary with impassable tile collision (`DeepOcean` border; `CompositeCollider2D` in legacy scene).
  - High-detail `32x32` DayZ terrain tiles (`32f` PPU) and `128x128` (`4x4`) `wang-corner16` transition sheets (`ts_ocean_sand_hq`, `ts_sand_grass_hq`, `ts_grass_dirt_hq`, `ts_grass_asphalt_hq`, `ts_urban_radiation_hq`), alongside legacy `RuleTile_PraiaAreia`, `RuleTile_VegetacaoCosteira`, and `ts_ruins_radiation` assets.
  - Organic Asphalt Highway ring loop (`TileType.AsphaltRoad`), 4 cross-island arterials, 4 dirt trails, 4 Military Checkpoints/Roadblocks, 4 Coastal Villages, and 2 Inland Towns populated with military tents, abandoned houses, sandbag barricades, wrecked cars, shipping containers, military crates, and radiation barrels.
- **Depth Sorting & Tree Canopy Coverage:**
  - Dynamic vertical-coordinate depth sorting (`ClientYSort2D` clamped to `[100..30000]` above Tilemaps; legacy `YSort2D`).
  - Smooth canopy transparency (`ClientCanopyFader2D` / `TreeCanopyFader2D`): survivors walk freely beneath tree canopies, which fade to 40% opacity when a player passes behind them.

### 6.4. Pure Zombie & Mutant Enemy AI (`MutantAISystem`, `MutantEnemy2D.cs`)
Active multiplayer world generation spawns **pure infected zombies and irradiated mutants only (zero animals)** — legacy `Kraby`/`Birdie` assets remain isolated to the preserved `SampleScene.unity` prototype:
- **Walker (`MutantKind.Walker`, `spr_zombie_walker_walk.png`):** Baseline shambling infected (`65 HP`, `2.3` speed, `10`-tile aggro, `12` dmg, `20%` bleed chance).
- **Runner (`MutantKind.Runner`, `spr_zombie_runner_walk.png`):** Fast fragile infected (`45 HP`, `4.6` burst chase speed at 11 FPS, `13`-tile aggro, `10` dmg, `35%` bleed chance) that surges toward gunshots (`16`-tile alert radius).
- **Military Zombie (`MutantKind.MilitaryZombie`, `spr_zombie_military_walk.png`):** Armored infected guarding military checkpoints (`135 HP`, `2.8` speed, `12`-tile aggro, `18` dmg, `25%` bleed chance).
- **Irradiated Brute (`MutantKind.IrradiatedBrute`, `spr_irradiated_brute_walk.png`):** Heavy mutant inhabiting `RadiationZone` hotspots (`240 HP`, `2.4` speed, `13`-tile aggro, `28` dmg + `22` radiation, `40%` bleed chance) with a pulsing green radiation glow.

---

## 7. Security & Secrets Management Policies
- **Never Commit Secrets:** No API keys (Gemini, PixelLab, GCP credentials/service accounts), Trello tokens, or passwords may ever be committed in plain text or embedded in source code.
- **`.gitignore` Enforcement:**
  - All `.env`, `.env.*` (except `.env.example`), `*token*`, `*secret*`, `*key*`, and `*credentials*` files are strictly excluded from version control.
  - Local MCP configuration files containing third-party keys must remain outside version control.
  - Root Unity-generated `/*.csproj` and `/*.sln` files, `Build/` outputs, staged `Server/DyingHorizon.Server/wwwroot/*` WebGL bundles, and `Server/**/bin/` + `Server/**/obj/` build artifacts remain ignored, while tracked `.NET` project files (`Server/**/*.csproj`, `Server/**/*.sln`) and `Server/DyingHorizon.Server/wwwroot/.gitkeep` are explicitly unignored.

---

## 8. Team Roles & Trello Task Tracking
All tasks, issues, and feature implementations must be labeled on Trello according to the responsible discipline. The exact Portuguese label names from the Trello board are preserved in backticks below so cards match board filters accurately:

- **Alexandre Kauan (Programming / C# Unity & Multiplayer ECS):**
  - Gameplay mechanics, 2D physics, ECS architecture, dedicated server, enemy AI, controls, and game loops.
  - **Trello Label:** `Programação: Alexandre Kauan` *(Blue)*.
- **Ian Coelho (Game Design / Systems):**
  - GDD, stat balancing, economy, progression, and level/trap design.
  - **Trello Label:** `Game Design: Ian Coelho` *(Green)*.
- **Vinicius Figueiredo (Art / 8-Bit Pixel Art):**
  - Creation and approval of sprites, animations, and tilesets (strict enforcement of the 8-bit pixel art rule).
  - **Trello Label:** `Arte: Vinicius Figueiredo` *(Purple)*.
- **João Vitor Fidelix (QA / Testing):**
  - Gameplay testing, build sign-off, collision and multiplayer validation, and bug reporting.
  - **Trello Label:** `QA / Testes: João Vitor Fidelix` *(Orange)*.
- **THILAPIA (Audio / Soundtrack & SFX):**
  - Retro/chiptune soundtrack composition, sound effects (SFX), and ambient audio.
  - **Trello Label:** `Áudio / Música: THILAPIA` *(Yellow)*.

**Official Trello Board:** [Dying Horizon](https://trello.com/b/Xo5jwWOj/dying-horizon)
