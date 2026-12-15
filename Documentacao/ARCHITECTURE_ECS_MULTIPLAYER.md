# Dying Horizon — Multiplayer-First Authoritative ECS Architecture Specification

**Document ID:** `ARCH-ECS-MP-001`  
**Status:** Approved Design Specification (Implementation Blueprint)  
**Target Engine:** Unity 6 (`6000.6.10f1`, URP 2D `17.6.0`, C# 9.0 / `.NET Standard 2.1`)  
**Target Server Runtime:** .NET 8 (`net8.0`, ASP.NET Core Kestrel, Linux & Windows x64)  
**Target Cloud Platform:** Google Cloud Platform (Primary: Cloud Run; Scale-Out Option: Compute Engine COS / GKE)  
**Game Genre:** Top-Down 2D Post-Apocalyptic Survival Horror / Roguelike (Massive-Multiplayer-in-One-Server Mini-DayZ Prototype)

---

## 1. Executive Summary & Architectural Decision Record (ADR-001)

### 1.1 Environment Verification (Audited Local Machine)

The following workstation state was directly verified before finalizing this architecture:

| Capability | Verified Status | Architectural Impact |
| :--- | :--- | :--- |
| **Unity Editor** | `6000.6.10f1` installed at `C:\Program Files\Unity\Hub\Editor\6000.6.10f1` (currently open on `Dying-Horizon`) | Compiles C# with `LangVersion 9.0`, `NETSTANDARD2_1`, `AllowUnsafeBlocks = false`. |
| **Unity Build Modules** | `windowsstandalonesupport`, `WebGLSupport` ONLY | **No Linux Dedicated Server (`LinuxStandaloneSupport` / `DedicatedServer`) module installed.** Building a Linux Unity server binary for GCP is blocked out-of-the-box. |
| **Unity Packages (`Packages/manifest.json`)** | URP 2D `17.6.0`, InputSystem `1.20.1`, Tilemap Extras `9.0.1`, Pipeline `1.0.1`, Test Framework `1.8.0` | No `com.unity.entities`, `com.unity.netcode`, or `com.unity.physics` installed. |
| **.NET Runtimes & SDKs** | Runtimes `8.0.29`, `10.0.11`, and VS2022 `AspNetCore.App 8.0.34` installed; **`dotnet --list-sdks` is currently empty** | **Prerequisite for implementation workers:** Install `.NET 8 SDK` (`winget install Microsoft.DotNet.SDK.8` or user-space `dotnet-install.ps1 -Channel 8.0`) before executing `dotnet build`/`dotnet test`/`dotnet run`. |
| **Docker CLI** | Docker `29.10.1` installed (daemon currently stopped) | Supports local container verification once Docker Desktop is started, and GCP Cloud Build natively builds `Server/Dockerfile` remotely without local Docker daemon. |
| **GCP CLI (`gcloud`)** | Not currently on PATH | Deployment scripts are provided for both PowerShell and Bash once `gcloud` is installed/authenticated, plus `cloudbuild.yaml` for Git-triggered CI/CD. |
| **Git Ignore Hygiene (`.gitignore`)** | Lines 14 & 16 ignore `*.csproj` and `*.sln` globally | Must be anchored to root (`/*.csproj`, `/*.sln`) or add `!Server/**/*.csproj` and `!Server/**/*.sln` so server & test projects are tracked by Git. |

### 1.2 Architecture Decision: Unity DOTS vs. Shared Pure-C# Data-Oriented ECS

| Criterion | Option A: Unity DOTS (`com.unity.entities` + `com.unity.netcode`) | Option B: Shared Pure-C# Sparse-Set ECS (`DyingHorizon.Shared` + `.NET 8` Server + Unity 6 Client) |
| :--- | :--- | :--- |
| **ECS on Both Client & Server** | Yes (Burst/Entities) | **Yes** — exact same pure-C# Sparse-Set ECS library runs on both `.NET 8` Server and Unity 6 Client with zero code duplication. |
| **2D Physics & Top-Down Survival Fit** | `com.unity.physics` is 3D-only; requires 2D workarounds and full rewrite of existing 2D tilemaps/colliders. | Native 2D tile + circle/AABB collision solver directly integrated into ECS systems; zero physics engine mismatch between server and client. |
| **Local Run & Automated Testing** | Requires launching heavy Unity headless processes; slow iteration; cannot run 100-player load tests via `dotnet test`. | Sub-second `dotnet build`, `dotnet run`, and xUnit `dotnet test` including a live 50–100 concurrent simulated player load test. |
| **GCP Deployment Viability** | Blocked locally (no Linux Server module); requires large >300 MB headless Unity containers + UDP-capable GKE/VMs (incompatible with Cloud Run). | Tiny ~45 MB Alpine/Debian `.NET 8` container; cold-starts in <1 s; deploys directly to **GCP Cloud Run** (native `wss://` TLS) AND **Compute Engine / GKE**. |
| **Zero Duplication Guarantee** | Unity-coupled only. | Single source of truth in embedded UPM package `Packages/com.dyinghorizon.shared/Runtime/`, enforced engine-free via `"noEngineReferences": true`. |

**Decision (ADR-001):** Adopt **Option B — Shared Pure-C# Data-Oriented Sparse-Set ECS (`DyingHorizon.Shared`)** powering a standalone **.NET 8 Authoritative Dedicated Server (`DyingHorizon.Server`)** and a **Unity 6 URP 2D ECS Client (`DyingHorizon.Client`)**.

### 1.3 Performance & Networking Budgets

Every implementation and test MUST validate against these four concrete budgets:

| Budget Dimension | Target Specification | Rationale |
| :--- | :--- | :--- |
| **Max Concurrent Players (Single Server)** | **100 players** (load-tested at 50–100 live bots; scales to 250+ on 2 vCPU) | Massive-multiplayer-in-one-server Mini-DayZ prototype on a single authoritative world instance. |
| **Max Relevant Entities in Scope (AOI)** | **80–150 entities/client** (within `28`-tile radius) out of **3,000–6,000+ total world entities** | Spatial Hash Grid interest management prevents `O(N²)` broadcast blowup. |
| **Simulation Tick / Snapshot Send Rate** | **20 Hz fixed simulation tick** (`dt = 0.05s`) / **20 Hz delta-compressed snapshots** | Ideal balance for top-down 2D survival action; keeps server tick budget under `50 ms` (target p95 `< 15 ms` at 100 players). |
| **Per-Client Bandwidth Ceiling** | **Downstream ≤ 25 KB/s** (typical 4–12 KB/s); **Upstream ≤ 1 KB/s** (~540 B/s) | Well within desktop broadband & university Wi-Fi limits; terrain is zero-bandwidth (generated deterministically from seed). |
| **Client-Predicted Entities** | **1 entity** (local player movement + local weapon VFX/recoil) | Minimal client rollback cost; remote players, mutants, and projectiles use smooth `100 ms` snapshot interpolation. |

---

## 2. Repository, Assembly & Project Structure

### 2.1 Canonical Directory Layout

Zero source duplication is achieved by placing all shared pure-C# code inside an **embedded Unity Package** (`Packages/com.dyinghorizon.shared/`). Unity 6 automatically discovers embedded packages in `Packages/` (with `"noEngineReferences": true` in its `.asmdef` to enforce strict engine independence), while `Server/DyingHorizon.Shared/DyingHorizon.Shared.csproj` compiles those exact `.cs` files via wildcard `<Compile Include>` — avoiding Windows symlink permissions issues completely.

```text
Dying-Horizon/
├── Packages/
│   ├── manifest.json                                  # Existing Unity packages (untouched)
│   └── com.dyinghorizon.shared/                       # [OWNER: ecs-core] Embedded UPM package (Single Source of Truth)
│       ├── package.json
│       └── Runtime/
│           ├── DyingHorizon.Shared.asmdef             # "noEngineReferences": true
│           ├── Math/
│           │   ├── Vec2.cs                            # Pure C# 2D vector math (float, zero UnityEngine refs)
│           │   ├── DeterministicRng.cs                # SplitMix64 + Xoshiro128** deterministic PRNG
│           │   └── FastNoise2D.cs                     # Pure C# deterministic 2D Perlin/Value FBM noise
│           ├── Ecs/
│           │   ├── Entity.cs                          # Generation-safe Entity handle (Id + Generation)
│           │   ├── IComponentStore.cs
│           │   ├── ComponentStore.cs                  # Cache-friendly Sparse-Set dense storage (O(1) ops)
│           │   ├── IEcsSystem.cs
│           │   ├── EcsWorld.cs                        # Entity registry, stores, tick clock, deferred destroy
│           │   └── SpatialHashGrid.cs                 # O(1) cell spatial index for AOI & collision queries
│           ├── Components/
│           │   ├── CoreComponents.cs                  # NetworkIdentity, Transform2D, Velocity2D, Collider2DData, FacingState
│           │   ├── PlayerComponents.cs                # PlayerTag, PlayerInputState, SurvivorVitals, SurvivorInventory
│           │   ├── CombatComponents.cs                # WeaponDef, WeaponCatalog, WeaponInventory, ProjectileData, HealthData
│           │   ├── EnemyComponents.cs                 # MutantAI, MutantKind
│           │   ├── LootComponents.cs                  # LootItem, LootKind
│           │   └── CombatEvent.cs                     # Transient per-tick combat/interaction event struct
│           ├── World/
│           │   ├── WorldConfig.cs                     # Seed, ChunksX, ChunksY, ChunkSize (default 16x16 chunks of 16x16)
│           │   ├── BiomeAndTileTypes.cs               # BiomeType, TileType, TileFlags, TileData, PropKind
│           │   ├── WorldChunk.cs                      # TileData[256], StaticPropPlacement[], ChunkSpawnAnchor[], Wang helpers
│           │   ├── WorldGenerator.cs                  # Pure deterministic chunk generator + coastal safe spawn ring
│           │   └── WorldCollision.cs                  # Shared tile + static prop circle-vs-AABB/tile collision solver
│           ├── Systems/
│           │   ├── PlayerMovementSystem.cs            # Shared: Server authoritative + Client local prediction
│           │   ├── WeaponCombatSystem.cs              # Weapon switch, fire cooldown, ammo/reload, projectile spawn
│           │   ├── ProjectileSystem.cs                # Swept movement, wall/prop hit, mutant/PvP damage & knockback
│           │   ├── MutantAISystem.cs                  # Server-authoritative chase, patrol, obstacle avoid, melee+rad
│           │   ├── SurvivalVitalsSystem.cs            # Hunger, thirst, radiation zone exposure, death & respawn
│           │   ├── LootAndPickupSystem.cs             # Supply crates & weapon pickups + respawn timers
│           │   └── SpatialIndexSystem.cs              # Rebuilds/updates SpatialHashGrid each tick
│           └── Protocol/
│               ├── PacketType.cs                      # C2S (0x01..0x04) & S2C (0x81..0x85) opcodes + constants
│               ├── PacketWriter.cs                    # Zero-reflection little-endian binary writer
│               ├── PacketReader.cs                    # Bounds-checked little-endian binary reader
│               ├── ProtocolMessages.cs                # Strongly-typed packet structs & codecs
│               └── INetworkTransport.cs               # Transport abstraction (WebSocket primary; UDP-extensible)
│
├── Server/                                            # Invisible to Unity Editor; pure .NET 8 solution
│   ├── DyingHorizon.Server.sln                        # [OWNER: server-runtime]
│   ├── Dockerfile                                     # [OWNER: gcp-deploy] Multi-stage .NET 8 Alpine/Debian build
│   ├── .dockerignore                                  # [OWNER: gcp-deploy]
│   ├── run-local.ps1                                  # [OWNER: server-runtime] One-command local start (Windows)
│   ├── run-local.sh                                   # [OWNER: server-runtime] One-command local start (Linux/macOS)
│   ├── DyingHorizon.Shared/
│   │   └── DyingHorizon.Shared.csproj                 # [OWNER: ecs-core] Compiles Packages/com.dyinghorizon.shared/Runtime/**/*.cs
│   ├── DyingHorizon.Server/                           # [OWNER: server-runtime]
│   │   ├── DyingHorizon.Server.csproj                 # net8.0, Microsoft.NET.Sdk.Web
│   │   ├── Program.cs                                 # Kestrel host, /ws, /healthz, /readyz, /status, /metrics
│   │   ├── appsettings.json                           # Default local config (env-overridable)
│   │   ├── Config/ServerOptions.cs                    # Port, WorldSeed, ChunksX/Y, MaxPlayers, TickRateHz, AoiRadius
│   │   ├── Network/
│   │   │   ├── WebSocketConnection.cs                 # Per-client send queue (bounded channel) & binary receive loop
│   │   │   ├── ClientSession.cs                       # Player connection state, input queue, lastProcessedInputSeq, AOI set
│   │   │   └── InterestManager.cs                     # SpatialHashGrid AOI enter(28)/exit(32) delta snapshot builder
│   │   ├── Simulation/
│   │   │   ├── ServerWorldRunner.cs                   # Authoritative EcsWorld + chunk entity populator + player spawn/despawn
│   │   │   └── GameServerHost.cs                      # BackgroundService fixed 20 Hz tick loop + metrics sampler
│   │   └── Observability/
│   │       └── ServerMetrics.cs                       # Lock-free counters + rolling p50/p95/max tick duration ms
│   ├── DyingHorizon.Shared.Tests/                     # [OWNER: ecs-core]
│   │   ├── DyingHorizon.Shared.Tests.csproj           # net8.0 xUnit test project
│   │   ├── EcsCoreTests.cs                            # SparseSet, generations, deferred destroy, SpatialHashGrid
│   │   ├── WorldGeneratorTests.cs                     # Determinism, chunk-order invariance, ocean border, biomes, radiation
│   │   ├── GameplaySystemsTests.cs                    # Movement, combat, projectiles, mutant AI, vitals, pickups
│   │   └── ProtocolCodecTests.cs                      # Round-trip binary serialization & bounds safety
│   └── DyingHorizon.Server.Tests/                     # [OWNER: server-runtime]
│       ├── DyingHorizon.Server.Tests.csproj           # net8.0 xUnit + WebApplicationFactory / live Kestrel tests
│       ├── ServerIntegrationTests.cs                  # Real WS connect, handshake, movement, combat, loot, AOI isolation
│       └── MassiveLoadTests.cs                        # 50-100 concurrent simulated bot players benchmark & budget assertions
│
├── Assets/
│   ├── Scripts/
│   │   ├── (existing scripts preserved for compatibility)
│   │   └── Networking/                                # [OWNER: unity-client]
│   │       ├── DyingHorizon.Client.asmdef             # References DyingHorizon.Shared, Unity.InputSystem, Unity.TextMeshPro
│   │       ├── ClientConfig.cs                        # ServerUrl (default ws://127.0.0.1:8080/ws), PlayerName, InterpDelay
│   │       ├── WebSocketClientTransport.cs            # System.Net.WebSockets.ClientWebSocket async wrapper -> main-thread queue
│   │       ├── ClientEcsSession.cs                    # Local EcsWorld, snapshot ingest, prediction reconciliation, events
│   │       ├── ClientInputCollector.cs                # Reads InputSystem (WASD, Mouse aim, Click, 0-3, R, E) -> C2S_Input
│   │       ├── ClientPredictionController.cs          # 64-entry input ring buffer + replay on server ack
│   │       ├── ClientChunkRenderer.cs                 # Streams 5x5 deterministic chunks into Unity Tilemaps & pooled props
│   │       ├── EntityViewManager.cs                   # Pools & interpolates Players, Mutants, Projectiles, Loot (8-bit sprites)
│   │       ├── ClientHudBridge.cs                     # Binds LocalPlayerVitals + ping/players/biome/chunk to GameHUD
│   │       └── MultiplayerBootstrap.cs                # Entrypoint MonoBehaviour wiring transport, session, renderer & views
│   └── Editor/
│       └── SetupMultiplayerScene.cs                   # [OWNER: unity-client] Menu item "DyingHorizon/Setup Multiplayer Scene"
│
├── Deploy/
│   └── gcp/                                           # [OWNER: gcp-deploy]
│       ├── cloudbuild.yaml                            # Build -> Artifact Registry -> Cloud Run deploy
│       ├── deploy-cloudrun.ps1                        # Windows PowerShell GCP Cloud Run deployment script
│       ├── deploy-cloudrun.sh                         # Bash GCP Cloud Run deployment script
│       ├── deploy-gce.sh                              # Optional GCE Container-Optimized OS deployment (for future UDP)
│       └── README.md                                  # Step-by-step GCP setup, IAM, URL wiring to Unity Client
├── docker-compose.yml                                 # [OWNER: gcp-deploy] Local containerized server run
├── .env.example                                       # [OWNER: gcp-deploy] Documented env vars (zero secrets)
└── Documentacao/
    └── ARCHITECTURE_ECS_MULTIPLAYER.md                # [OWNER: architect] This specification
```

### 2.2 Exact Assembly & Project Manifests

#### `Packages/com.dyinghorizon.shared/package.json`
```json
{
  "name": "com.dyinghorizon.shared",
  "version": "1.0.0",
  "displayName": "Dying Horizon Shared ECS & WorldGen",
  "description": "Engine-independent pure-C# sparse-set ECS, deterministic procedural world generator, gameplay systems, and binary network protocol shared between the .NET 8 Dedicated Server and Unity 6 Client.",
  "unity": "6000.0"
}
```

#### `Packages/com.dyinghorizon.shared/Runtime/DyingHorizon.Shared.asmdef`
```json
{
  "name": "DyingHorizon.Shared",
  "rootNamespace": "DyingHorizon.Shared",
  "references": [],
  "includePlatforms": [],
  "excludePlatforms": [],
  "allowUnsafeCode": false,
  "overrideReferences": false,
  "precompiledReferences": [],
  "autoReferenced": true,
  "defineConstraints": [],
  "versionDefines": [],
  "noEngineReferences": true
}
```

> **Invariant:** `"noEngineReferences": true` makes Unity enforce at compile time that ZERO `UnityEngine.*` or `UnityEditor.*` types can ever enter `DyingHorizon.Shared`. Furthermore, all code in `Packages/com.dyinghorizon.shared/Runtime/` MUST stay strictly **C# 9.0 / `.NET Standard 2.1`** compliant (no file-scoped namespaces `namespace Foo;`, no `required` properties, no `MathF.SinCos`, no collection expressions `[1, 2]`) so both Unity 6 (`LangVersion 9.0`) and `.NET 8` compile it identically without warnings.

#### `Server/DyingHorizon.Shared/DyingHorizon.Shared.csproj`
```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>netstandard2.1</TargetFramework>
    <LangVersion>9.0</LangVersion>
    <Nullable>disable</Nullable>
    <EnableDefaultCompileItems>false</EnableDefaultCompileItems>
    <RootNamespace>DyingHorizon.Shared</RootNamespace>
    <AssemblyName>DyingHorizon.Shared</AssemblyName>
  </PropertyGroup>
  <ItemGroup>
    <Compile Include="..\..\Packages\com.dyinghorizon.shared\Runtime\**\*.cs"
             Link="%(RecursiveDir)%(Filename)%(Extension)" />
  </ItemGroup>
</Project>
```

#### `.gitignore` Update Required (`gcp-deploy` worker)
Replace global `*.csproj` / `*.sln` rules with root-anchored Unity-generated ignores (or append explicit exceptions):
```gitignore
/*.csproj
/*.sln
!Server/**/*.csproj
!Server/**/*.sln
Server/**/bin/
Server/**/obj/
```

---

## 3. Pure-C# Data-Oriented ECS Core Specification

### 3.1 Math & Determinism (`DyingHorizon.Shared.Math`)

- **`Vec2`** (`readonly struct`, `float X, float Y`):
  - `Zero`, `Right`, `Up`, `SqrMagnitude`, `Magnitude`, `Normalized`, `Dot(Vec2, Vec2)`, `Distance(Vec2, Vec2)`, `DistanceSquared(Vec2, Vec2)`, `Perpendicular()`, `FromAngle(float radians)`, `ToAngle()`, `Lerp(Vec2, Vec2, float)`, `Rotate(float radians)`, operators `+`, `-`, `*`, `/`.
- **`DeterministicRng`** (`struct` or `class`, SplitMix64 seeding -> Xoshiro128** state):
  - `NextUInt()`, `NextInt(int minInclusive, int maxExclusive)`, `NextFloat()` (`[0, 1)`), `NextRange(float min, float max)`, `NextUnitCircle()` (`Vec2`).
  - Static hash helper: `DeterministicRng.CreateForChunk(int worldSeed, int chunkX, int chunkY, uint salt = 0)`.
- **`FastNoise2D`**:
  - Deterministic 2D Perlin/gradient noise + multi-octave `Fbm(float x, float y, int octaves, float lacunarity = 2f, float gain = 0.5f)` returning `[-1, 1]` and `Perlin01(float x, float y)` returning `[0, 1]`. Seeded strictly from `int seed` via SplitMix64 permutation table (256 entries, doubled to 512).

### 3.2 ECS Kernel (`DyingHorizon.Shared.Ecs`)

- **`Entity`** (`readonly struct : IEquatable<Entity>`):
  - `public readonly int Id;` (`0` is reserved for `Entity.None`; live IDs start at `1`).
  - `public readonly int Generation;`
  - `public bool IsValid => Id > 0;`
- **`ComponentStore<T> : IComponentStore where T : struct`**:
  - Sparse-Set storage:
    - `private T[] _dense;` (component values, tightly packed)
    - `private int[] _denseToEntityId;` (maps dense index -> `Entity.Id`)
    - `private int[] _sparse;` (maps `Entity.Id` -> dense index, `-1` if absent)
    - `public int Count { get; private set; }`
  - Operations (all `O(1)` amortized, zero allocations during steady-state ticks):
    - `public void Set(Entity entity, in T value)` (inserts or overwrites)
    - `public bool Has(Entity entity)`
    - `public ref T Get(Entity entity)` (throws if missing)
    - `public bool TryGet(Entity entity, out T value)`
    - `public bool Remove(Entity entity)` (swap-and-pop last dense element into removed slot)
    - `public Span<T> DenseValues => _dense.AsSpan(0, Count);`
    - `public ReadOnlySpan<int> DenseEntityIds => _denseToEntityId.AsSpan(0, Count);`
- **`EcsWorld`**:
  - `public uint CurrentTick { get; set; }`
  - `public float SimulationTime { get; set; }`
  - `public float FixedDeltaTime { get; }` (default `0.05f` = 20 Hz)
  - `public bool IsServer { get; }`
  - `public SpatialHashGrid SpatialGrid { get; }`
  - `public List<CombatEvent> FrameEvents { get; }` (cleared at start of each tick)
  - Entity lifecycle:
    - `Entity CreateEntity()` (reuses free-list slots and increments generation)
    - `bool IsAlive(Entity entity)`
    - `Entity GetEntityById(int entityId)` (reconstructs current generation handle)
    - `void DestroyDeferred(Entity entity)` (enqueued; flushed via `FlushDestroyed()`)
    - `void FlushDestroyed()` (removes entity from every registered `IComponentStore`, `SpatialGrid`, and network ID index)
  - Network ID index:
    - `uint AllocateNetworkId()` (monotonically increasing `uint`, `>= 1`)
    - `void RegisterNetworkEntity(uint netId, Entity entity)`
    - `bool TryGetByNetworkId(uint netId, out Entity entity)`
  - Component access:
    - `ComponentStore<T> GetStore<T>() where T : struct`
    - `void Set<T>(Entity e, in T component) where T : struct`
    - `ref T Get<T>(Entity e) where T : struct`
    - `bool Has<T>(Entity e) where T : struct`
    - `bool TryGet<T>(Entity e, out T component) where T : struct`
    - `void Remove<T>(Entity e) where T : struct`
- **`SpatialHashGrid`**:
  - Configurable `float CellSize` (default `8.0f` tiles — gives `4x4` to `8x8` cell lookups for `28`-tile AOI radius).
  - Backed by `Dictionary<long, List<int>>` (pooled cell lists, cell key `((long)cx << 32) | (uint)cy`) + entity-to-cell tracking for `O(1)` updates.
  - Methods:
    - `void Clear()`
    - `void Insert(int entityId, Vec2 position)`
    - `void QueryRadius(Vec2 center, float radius, List<int> results)` (writes into caller-supplied reusable list — zero GC allocations!)
    - `void QueryAabb(float minX, float minY, float maxX, float maxY, List<int> results)`

### 3.3 Gameplay Components (`DyingHorizon.Shared.Components`)

All components are blittable/value `struct`s (except player display name stored in an auxiliary `Dictionary<uint, string>` on session/world metadata so component arrays stay pure unmanaged structs):

| Component Struct | Fields | Purpose |
| :--- | :--- | :--- |
| `NetworkIdentity` | `uint NetId`, `EntityKind Kind` (`Player=1, Mutant=2, Projectile=3, Loot=4`), `byte SubType`, `bool IsDirty` | Stable network identifier and archetype tag. |
| `Transform2D` | `Vec2 Position`, `float RotationRad` | Authoritative 2D world coordinates (in tile units, matching Unity `1 unit = 1 tile`). |
| `Velocity2D` | `Vec2 Value` | Linear velocity (tiles/second). |
| `Collider2DData` | `float Radius`, `bool IsSolid`, `bool IsTrigger` | Unified circular collision footprint (Player `0.32f`, Kraby `0.50f`, Zombie `0.45f`, Birdie `0.40f`, Projectile `0.14f`, Pickup `0.55f`). |
| `FacingState` | `Vec2 AimDirection`, `bool FlipX`, `bool IsMoving` | Derived visual state used for weapon aim & sprite facing. |
| `PlayerTag` | `uint SessionId`, `byte FactionId` | Marks player-controlled survivor entities. |
| `PlayerInputState` | `uint LastInputSeq`, `Vec2 MoveInput`, `Vec2 AimDirection`, `byte ActionFlags`, `sbyte RequestedWeaponSlot` | Latest validated player command applied during tick. |
| `SurvivorVitals` | `float Health`, `float MaxHealth`, `float Hunger`, `float Thirst`, `float Radiation`, `byte RunState` (`1=Alive, 2=Dead`), `float RespawnTimer`, `float HitFlashTimer` | Survival stats & continuous sandbox death/respawn timer (`5.0s`). |
| `SurvivorInventory` | `int ResourcesCollected`, `int TargetResources` (`5`), `int Kills`, `ushort UnlockedWeaponsMask` (bits 0..2) | Progression, score, unlocked weapon slots. |
| `WeaponInventory` | `sbyte ActiveSlot` (`-1` unarmed, `0` Pistol, `1` Shotgun, `2` Rifle), `ushort Ammo0, Ammo1, Ammo2`, `ushort Reserve0, Reserve1, Reserve2`, `float FireCooldown`, `bool TriggerWasHeld` | Fixed-size inline value struct (zero heap arrays!) for all 3 weapons. |
| `ProjectileData` | `uint OwnerNetId`, `float Damage`, `float Speed`, `float RemainingLife`, `byte WeaponSlot` | Active ballistic projectile state. |
| `HealthData` | `float Current`, `float Max`, `float HitFlashTimer` | Shared health pool for mutants (and future destructible structures). |
| `MutantAI` | `MutantKind Kind` (`Kraby=0, Zombie=1, Birdie=2, IrradiatedBrute=3`), `Vec2 OriginPos`, `Vec2 PatrolTarget`, `Vec2 LastPos`, `Vec2 AvoidTangent`, `float MoveSpeed`, `float DetectionRadius`, `float AttackDamage`, `float RadiationDamage`, `float AttackCooldown`, `float PatrolWaitTimer`, `float AvoidTimer`, `float StuckTimer`, `float RespawnTimer`, `bool IsDead` | Complete state machine ported from `MutantEnemy2D.cs`, multiplayer-aware (targets nearest alive player in `SpatialHashGrid`). |
| `LootItem` | `LootKind Kind` (`ResourceCrate=0, WeaponPickup=1, Medkit=2, Ration=3, AntiRad=4`), `byte SubType` (e.g. weapon slot `0..2`), `int Amount`, `bool IsAvailable`, `float RespawnTimer`, `float RespawnDuration` (`6f` weapons, `30f` crates/consumables) | Ground collectible & automatic respawn state. |
| `CombatEvent` | `CombatEventType Type`, `uint SourceNetId`, `uint TargetNetId`, `Vec2 Position`, `Vec2 Direction`, `byte SubType`, `short Value` | Emitted per tick into `EcsWorld.FrameEvents` and broadcast to nearby clients via `S2C_CombatEvents`. |

#### `WeaponCatalog` (Immutable Static Definitions — Parity with `CoastalProceduralGenerator.cs`)

| Slot | Name | Damage | FireRate (rps) | ProjectileSpeed | Pellets | SpreadDeg | MagSize | InitialReserve | Automatic |
| :--- | :--- | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: |
| `0` | Pistol M1911 | `25` | `4.0` | `16` | `1` | `2.0°` | `12` | `48` | `false` |
| `1` | Coastal Shotgun | `18` | `1.3` | `15` | `4` | `20.0°` | `6` | `24` | `false` |
| `2` | Assault Rifle | `30` | `8.0` | `20` | `1` | `3.5°` | `24` | `96` | `true` |

### 3.4 Deterministic System Pipeline Order

On the **Dedicated Server**, `ServerWorldRunner.StepTick()` executes systems in this exact order every `50 ms` (`dt = 0.05f`):

1. **`SpatialIndexSystem`** — Refresh `SpatialHashGrid` with all active entities (`Transform2D` + `NetworkIdentity`).
2. **`PlayerMovementSystem`** — Normalize `MoveInput` (clamped magnitude `<= 1.0f`, speed `4.5f`), integrate position, resolve against `WorldCollision` (impassable ocean tiles + static prop AABBs), update `FacingState`.
3. **`WeaponCombatSystem`** — Handle weapon slot switches (`0..2`, `-1`), tick `FireCooldown`, enforce semi-auto vs. auto trigger, deduct ammo / auto-reload from reserve, spawn authoritative `ProjectileData` entities (with deterministic per-shot spread via `DeterministicRng`), emit `CombatEventType.ShotFired`.
4. **`ProjectileSystem`** — Advance projectiles via substepped/swept segment checks against `WorldCollision` and `SpatialHashGrid` candidates (`MutantAI`, optionally PvP players if `PvpEnabled = true`), apply damage + `0.18f` knockback + emit `HitConfirm` / `EntityDied`, expire when `RemainingLife <= 0`.
5. **`MutantAISystem`** — For each alive mutant, query `SpatialHashGrid` for nearest alive `PlayerTag` within `DetectionRadius`. Chase with tangential obstacle avoidance (using `WorldCollision.CircleCast`) or wander organically around `OriginPos` at `0.55 * MoveSpeed`. On contact within `mutant.Radius + player.Radius + 0.15f` and `AttackCooldown <= 0`, deal `AttackDamage` + `RadiationDamage` (`10f` coast, `20f` irradiated) to that player. Dead mutants respawn `6f` tiles from `OriginPos` after `RespawnTimer` (`12s`).
6. **`SurvivalVitalsSystem`** — For each alive player: `Hunger -= 0.5f * dt`, `Thirst -= 0.8f * dt`; if `Hunger <= 0 || Thirst <= 0`, `Health -= 2.0f * dt`; query `WorldGenerator.GetRadiationRateAt(pos.X, pos.Y)` and add `radRate * dt` (or passive decay `-1.0f * dt` in safe coastal air when `radRate == 0`); if `Health <= 0 || Radiation >= 100f`, mark `RunState = Dead`, emit `EntityDied`, start `RespawnTimer = 5.0f`; upon expiry or `RespawnRequest`, reset vitals and teleport to a safe coastal spawn point, emitting `PlayerRespawned`.
7. **`LootAndPickupSystem`** — Tick `RespawnTimer` on unavailable `LootItem`s; for available items, query `SpatialHashGrid` for overlapping alive players within pickup radius (`0.85f`):
   - `ResourceCrate`: increment `SurvivorInventory.ResourcesCollected += Amount` + emit `PickupCollected`.
   - `WeaponPickup`: unlock & equip `SubType`, refill magazine/reserve + emit `PickupCollected`.
   - `Medkit` / `Ration` / `AntiRad`: restore health (`+35`), hunger/thirst (`+40`), or reduce radiation (`-35`).
8. **`SpatialIndexSystem`** — Final post-step refresh so `InterestManager` sees exact end-of-tick positions.
9. **`EcsWorld.FlushDestroyed()`** — Execute deferred entity removals cleanly.

On the **Unity 6 Client**, `ClientEcsSession` instantiates the **exact same `EcsWorld`**, runs `PlayerMovementSystem` locally for client-side prediction of the local player entity against the exact same `WorldCollision`, and reconciles against server snapshots.

---

## 4. Legacy Gameplay-to-ECS Migration Mapping

Every existing MonoBehaviour in `Assets/Scripts/` is accounted for cleanly:

| Legacy Script (`Assets/Scripts/`) | Target Layer | Exact Responsibility in Multiplayer-First ECS |
| :--- | :--- | :--- |
| `PlayerController2D.cs` | Shared ECS + Client Bridge | Movement physics & diagonal normalization -> `PlayerMovementSystem`; Input reading -> `ClientInputCollector`; 8 FPS walk cycle (`0->1->0->2`) & `flipX` -> `EntityViewManager` (`PlayerView`). |
| `WeaponController2D.cs` | Shared ECS + Client Bridge | Weapon specs -> `WeaponCatalog`; cooldown/ammo/spread/spawning -> `WeaponCombatSystem`; 360° aim sprite rotation, `flipY`, `MuzzleFlash` (0.05s), recoil offset -> `EntityViewManager` (`WeaponView`). |
| `Projectile2D.cs` | Shared ECS + Client Bridge | Ballistics, lifetime `1.8s`, hit detection -> `ProjectileSystem`; 8-bit `spr_bullet_8bit` sprite -> pooled `ProjectileView`. |
| `MutantEnemy2D.cs` | Server ECS + Client Bridge | Chase, patrol, obstacle avoidance, melee + radiation, knockback, respawn -> `MutantAISystem`; 10-frame Zombie walk, Kraby/Birdie sprites, 0.12s red hit flash -> `EntityViewManager` (`MutantView`). |
| `ResourceItem2D.cs` | Server ECS + Client Bridge | Collection & respawn -> `LootAndPickupSystem`; sinusoidal bobbing animation -> `LootView` (100% local cosmetic). |
| `WeaponPickup2D.cs` | Server ECS + Client Bridge | Unlock/equip & 6s respawn -> `LootAndPickupSystem`; ground sprite & bobbing -> `LootView`. |
| `GameLoop.cs` | Server ECS + Client HUD | Per-player vitals (`Health`, `Hunger`, `Thirst`, `Radiation`), resource goal, death/respawn -> `SurvivalVitalsSystem` (no single-player global `GameLoop` singleton controlling other players!). |
| `CoastalProceduralGenerator.cs` | Shared WorldGen + Client Renderer | Deterministic island/biome/prop/spawn logic -> `DyingHorizon.Shared.World.WorldGenerator`; Tilemap painting (Wang tiles + animated ocean waves & surf foam) -> `ClientChunkRenderer`. |
| `YSort2D.cs` | Client Rendering Only | **Preserved as-is** on Unity visual prefabs/views (`1000 - round(baseY * 32)` + shadow offset `-2`). |
| `TreeCanopyFader2D.cs` | Client Rendering Only | **Preserved as-is** on Unity client tree prop views (triggers against local player visual collider). |
| `CameraFollow2D.cs` | Client Camera Only | **Preserved**; `MultiplayerBootstrap` binds `target` to the local player's `Transform` upon `S2C_Welcome`. |
| `GameHUD.cs` | Client UI Bridge | Extended/driven via `ClientHudBridge` to display local player vitals, weapon/ammo, shelter resources, current biome/chunk coords, online player count, and RTT ping (ms). |

---

## 5. Bounded Deterministic Procedural World Generation (`DyingHorizon.Shared.World`)

### 5.1 World Configuration & Bounded Geometry

```csharp
public readonly struct WorldConfig
{
    public readonly int Seed;         // Default: 2026
    public readonly int ChunksX;      // Default: 16 (range: 4..32)
    public readonly int ChunksY;      // Default: 16 (range: 4..32)
    public readonly int ChunkSize;    // Fixed: 16 tiles per chunk side

    public int WidthTiles => ChunksX * ChunkSize;    // Default: 256
    public int HeightTiles => ChunksY * ChunkSize;   // Default: 256
    public int MinTileX => -(WidthTiles / 2);        // Default: -128
    public int MinTileY => -(HeightTiles / 2);       // Default: -128
    public int MaxTileX => MinTileX + WidthTiles;    // Default: +128 (exclusive)
    public int MaxTileY => MinTileY + HeightTiles;   // Default: +128 (exclusive)
}
```

- **Strict Ocean Boundary Invariant:** Any tile outside `[MinTileX, MaxTileX) x [MinTileY, MaxTileY)` OR within the outer ocean margin (normalized superellipse radius `r >= 0.92`) is guaranteed `BiomeType.DeepOcean` (`TileFlags.Solid`). No player or mutant can ever leave the bounded island.
- **Chunk Independence Invariant:** `WorldGenerator.GenerateChunk(int chunkX, int chunkY)` takes ONLY `(WorldConfig, chunkX, chunkY)` and produces a bit-for-bit identical `WorldChunk` on Server and Client regardless of generation order or machine OS.

### 5.2 Biome Distribution & GDD 4-Zone Progression

Using the GDD's bounded-island biome design (Section 5 of `GDD_Dying_Horizon.md`), radial distance from the island center `(0, 0)` perturbed by multi-octave `FastNoise2D` carves concentric + organic post-apocalyptic zones:

| Biome (`BiomeType`) | Radial Band (Noise-Perturbed) | TileType | Walkable? | Radiation (`rad/s`) | Props & Structures | Dynamic Entity Spawns |
| :--- | :--- | :--- | :---: | :---: | :--- | :--- |
| `DeepOcean (0)` | Outer border (`r > 0.90`) | `Ocean` | No (`Solid`) | `0` | Sea rocks | None |
| `ShallowCoast (1)` | `0.85 < r <= 0.90` | `ShallowWater` | No (`Solid` + `HasFoam`) | `0` | Sea rocks | None |
| `CoastalBeach (2)` | `0.73 < r <= 0.85` | `Sand` | Yes | `0` | Driftwood, wrecked boats, coastal rocks, shelter campfires | **Safe Player Spawn Ring**, Kraby, Birdie, Pistol/Shotgun pickups, Supply Crates |
| `CoastalGrass (3)` | `0.50 < r <= 0.73` | `CoastalGrass` / `DirtRoad` | Yes | `0` | Coastal palms, pines, dead trees (trunk collider + canopy fader), abandoned shacks, spike traps | Zombie, Birdie, Supply Crates, Rations, Shotgun pickups |
| `UrbanRuins (4)` | `0.28 < r <= 0.50` (sector-weighted) | `RuinsFloor` / `DirtRoad` | Yes | `0..1.5` (localized) | Abandoned shacks/ruins, rusted cars, barrels | Dense Zombies, Assault Rifle pickups, Medkits, Supply Crates |
| `IndustrialWasteland (5)` | `0.22 < r <= 0.50` (sector-weighted) | `IndustrialFloor` | Yes | `1.0..3.0` | Rusted cars, barrels, scrap structures | Tough Zombies, Kraby variants, Assault Rifle, Medkits |
| `RadiationZone (6)` | Central crater (`r <= 0.22`) + 2–4 noise hotspots | `RadiationGround` | Yes | `5.0..12.0` | Dead trees, barrels, crater debris | `IrradiatedBrute`, Zombies, AntiRad, high-value Supply Crates |

### 5.3 Chunk Data, Collision & Server Population

- **`WorldChunk`:**
  - `int ChunkX, ChunkY` (range `0..ChunksX-1`, `0..ChunksY-1`)
  - `TileData[256] Tiles` (`BiomeType`, `TileType`, `byte Flags`, `byte RadiationByte` where `rad/s = RadiationByte * 0.1f`)
  - `StaticPropPlacement[] StaticProps` (`PropKind`, `Vec2 Position`, `Vec2 ColliderHalfExtents`, `Vec2 ColliderOffset`, `bool IsSolid`, `bool HasCanopy`)
  - `ChunkSpawnAnchor[] SpawnAnchors` (`EntityKind`, `byte SubType`, `Vec2 Position`)
- **`WorldCollision`:**
  - `bool IsTileSolid(int tileX, int tileY)` — O(1) lookup from cached/generated chunk.
  - `Vec2 ResolveCircleMovement(Vec2 currentPos, Vec2 desiredPos, float radius)` — resolves circle against solid tiles and nearby chunk `StaticProps` AABBs with clean wall-sliding (X then Y fallback + push-out), preventing corner snagging and tunneling.
  - `bool CircleCastSolid(Vec2 origin, Vec2 direction, float radius, float maxDistance, out Vec2 hitNormal)` — pure-C# equivalent of `Physics2D.CircleCast` used by `MutantAISystem` for tangential obstacle avoidance!
- **Coastal Safe Spawn Ring (`WorldGenerator.GetPlayerSpawnPoints(int count = 32)`):**
  - Samples 32 evenly spaced angles around the island coastline, walks radially inward to the first dry `CoastalBeach` tile at least 2 tiles away from `ShallowCoast` and clear of static props.
  - The Server assigns incoming/respawning players round-robin (or least-crowded) across these spawn points so 100 players disperse smoothly along the shoreline.

---

## 6. Network Protocol, Interest Management & Prediction

### 6.1 Transport Layer (`INetworkTransport`)

- **Primary Implementation:** **Binary WebSockets (`ws://` local, `wss://` on GCP Cloud Run)** using ASP.NET Core `WebSocket` on the Server and `System.Net.WebSockets.ClientWebSocket` on Unity 6.
  - Zero third-party native DLLs; works identically on Windows, Linux, macOS, and Unity 6 (`netstandard2.1`).
  - Single TCP port (`8080` container / `443` Cloud Run HTTPS) carries game traffic (`/ws`) and HTTP health/metrics endpoints (`/healthz`, `/status`, `/metrics`).
- **Extensibility:** Core server/client networking depends only on `IConnection` (`Task SendAsync(ReadOnlyMemory<byte> payload)`, `bool TryDequeueReceived(out byte[] payload)`, `bool IsOpen`, `void Close()`), enabling an optional UDP/LiteNetLib transport on GCE/GKE in the future without altering the protocol or ECS.

### 6.2 Binary Wire Protocol (`DyingHorizon.Shared.Protocol`)

All multi-byte values are **little-endian**. `ProtocolVersion = 1`. Every WebSocket binary frame starts with a 1-byte `PacketType`:

#### Client -> Server (`C2S`)
| Opcode | Name | Payload Layout |
| :---: | :--- | :--- |
| `0x01` | `C2S_Hello` | `ushort ProtocolVersion`, `byte NameLen` (max 24), `byte[NameLen] Utf8Name` |
| `0x02` | `C2S_Input` | `uint InputSeq`, `uint ClientTick`, `float MoveX`, `float MoveY`, `float AimX`, `float AimY`, `byte ActionFlags` (`bit0=Fire, bit1=Reload, bit2=Interact, bit3=Respawn`), `sbyte WeaponSlot` (`-2=no change, -1=unarmed, 0..2=slot`) |
| `0x03` | `C2S_Ping` | `long ClientTimestampMs` |
| `0x04` | `C2S_Disconnect` | `byte Reason` |

#### Server -> Client (`S2C`)
| Opcode | Name | Payload Layout |
| :---: | :--- | :--- |
| `0x81` | `S2C_Welcome` | `ushort ProtocolVersion`, `uint PlayerNetId`, `int WorldSeed`, `ushort ChunksX`, `ushort ChunksY`, `byte ChunkSize`, `byte TickRateHz`, `uint ServerTick`, `float SpawnX`, `float SpawnY` |
| `0x82` | `S2C_WorldSnapshot` | `uint ServerTick`, `uint LastProcessedInputSeq`, `ushort OnlinePlayerCount`, `LocalPlayerVitals` (`float Health, MaxHealth, Hunger, Thirst, Radiation; int Resources, TargetResources; byte RunState; sbyte ActiveWeaponSlot; ushort CurrentAmmo, ReserveAmmo; float FireCooldown; ushort UnlockedWeaponsMask`), `ushort EnteredCount` + `EntitySpawnRecord[]` (`uint NetId, byte Kind, byte SubType, float X, float Y, float Vx, float Vy, float AimRad, float Hp, float MaxHp, byte Flags, sbyte WeaponSlot, byte LabelLen, utf8 Label`), `ushort UpdatedCount` + `EntityStateRecord[]` (`uint NetId, float X, float Y, float Vx, float Vy, float AimRad, float Hp, byte Flags, sbyte WeaponSlot`), `ushort ExitedCount` + `uint[] ExitedNetIds` |
| `0x83` | `S2C_CombatEvents` | `uint ServerTick`, `byte Count`, `CombatEvent[]` (`byte Type, uint SourceNetId, uint TargetNetId, float X, float Y, float DirX, float DirY, byte SubType, short Value`) |
| `0x84` | `S2C_Pong` | `long ClientTimestampMs`, `long ServerTimestampMs`, `uint ServerTick` |
| `0x85` | `S2C_ServerNotice` | `byte Severity`, `ushort MsgLen`, `utf8 Message` |

### 6.3 Spatial Interest Management (`InterestManager`)

To support 100+ players in a single world without bandwidth saturation:
- Each `ClientSession` maintains `HashSet<uint> VisibleEntities` + a per-entity last-sent snapshot cache for dirty filtering.
- Every tick, `InterestManager` queries `SpatialHashGrid.QueryRadius(playerPos, enterRadius: 28f)`:
  - Entities in query not in `VisibleEntities` -> added to `Entered` (`EntitySpawnRecord`) and inserted into `VisibleEntities`.
  - Entities already in `VisibleEntities` that moved `> 0.01f`, changed HP/flags/weapon, or are the local player -> added to `Updated` (`EntityStateRecord`). Static unavailable/unchanged loot crates are skipped (zero redundant bytes!).
  - Entities in `VisibleEntities` whose distance exceeds `exitRadius: 32f` (4-tile hysteresis prevents boundary flickering) or that were destroyed -> added to `Exited` (`uint NetId`) and removed from `VisibleEntities`.
- `S2C_CombatEvents` are filtered by `DistanceSquared(event.Position, playerPos) <= 32f * 32f`.

### 6.4 Client-Side Prediction & Interpolation

- **Local Player (Predicted):**
  1. `ClientPredictionController` records each outgoing `C2S_Input` into a 64-slot ring buffer with its `InputSeq`.
  2. Immediately runs `PlayerMovementSystem.StepSinglePlayer(...)` on the local `EcsWorld` so movement feels instantaneous at 0 ms perceived latency.
  3. On `S2C_WorldSnapshot`, discards buffered inputs with `InputSeq <= LastProcessedInputSeq`, snaps local player state to the authoritative server position, and replays remaining unacknowledged inputs. Any residual error `< 0.08f` is absorbed smoothly; error `>= 2.0f` snaps immediately.
- **Remote Players, Mutants & Projectiles (Interpolated):**
  - Stored in a small 2-snapshot interpolation buffer (`InterpolationDelay = 0.10f` = 2 ticks). Positions and aim angles are linearly interpolated between `[prevTick, currTick]`, preventing jitter under variable WAN latency.

### 6.5 Authoritative Security & Anti-Cheat Invariants

1. **One Writer Per Value:** Clients send inputs (`C2S_Input`), never positions, damage, or inventory mutations.
2. **Input Clamping & Rate Limiting:** Server clamps `MoveInput` length to `1.0f`, normalizes `AimDirection`, caps max inbound packets per client (`<= 60 packets/sec`), caps max WebSocket frame size (`4,096 bytes`), and enforces `MaxPlayers` admission control.
3. **Server-Validated Cooldowns & Ranges:** Fire rate, ammo, reload, weapon unlock mask, and pickup proximity are strictly validated on the server.
4. **No Secret Leakage:** Server config uses environment variables only; `.env` files are git-ignored.

---

## 7. Dedicated Server Runtime, Local Execution & GCP Deployment

### 7.1 Threading & Concurrency Model

- **Network I/O Threads (ASP.NET Core Thread Pool):** Each connected WebSocket reads binary frames into a bounded `Channel<IncomingPacket>` (capacity 128 per client; drop-oldest on overflow) and drains an outbound bounded `Channel<byte[]>` (capacity 32; drop-oldest snapshot on slow client so one lagging client NEVER stalls the server!).
- **Single-Threaded Simulation Loop (`GameServerHost`):** A dedicated `BackgroundService` loop runs at `20 Hz` (`Stopwatch` accumulator with max catch-up cap of 3 ticks):
  1. Drains inbound connect/disconnect/input queues.
  2. Runs `ServerWorldRunner.StepTick()` (pure single-threaded ECS — zero locks, zero race conditions, deterministic order).
  3. Runs `InterestManager.BuildAndEnqueueSnapshots()`.
  4. Records tick duration into `ServerMetrics`.

### 7.2 HTTP & Observability Endpoints

| Endpoint | Method | Purpose |
| :--- | :---: | :--- |
| `/ws` | `GET` (Upgrade) | Binary WebSocket gameplay endpoint |
| `/healthz` | `GET` | Liveness probe (`200 OK` JSON `{ "status": "ok", "tick": 1234 }`) |
| `/readyz` | `GET` | Readiness probe (`200 OK` once initial world & spawn ring are initialized) |
| `/status` | `GET` | World & live player summary (`seed`, `chunksX`, `chunksY`, `activePlayers`, `maxPlayers`, `totalEntities`, `loadedChunks`, `uptimeSeconds`, `version`) |
| `/metrics` | `GET` | Prometheus text exposition format (`dh_active_players`, `dh_total_entities`, `dh_tick_duration_ms_p50`, `dh_tick_duration_ms_p95`, `dh_tick_duration_ms_max`, `dh_bytes_sent_total`, `dh_bytes_received_total`) |

### 7.3 Environment Variables (`ServerOptions`)

| Variable | Default | Description |
| :--- | :--- | :--- |
| `PORT` / `DH_PORT` | `8080` | Listening HTTP/WS port (`PORT` is automatically injected by GCP Cloud Run) |
| `DH_WORLD_SEED` | `2026` | Deterministic procedural world seed |
| `DH_CHUNKS_X` | `16` | World width in chunks (`16` = 256 tiles; max `32` = 512 tiles) |
| `DH_CHUNKS_Y` | `16` | World height in chunks |
| `DH_MAX_PLAYERS` | `100` | Maximum simultaneous players on this server |
| `DH_TICK_RATE` | `20` | Authoritative simulation & snapshot rate (Hz) |
| `DH_AOI_RADIUS` | `28` | Spatial interest enter radius in tiles (exit = enter + 4) |
| `DH_PVP_ENABLED` | `false` | Optional friendly-fire / faction PvP toggle |

### 7.4 Running Locally

- **Direct .NET CLI (fastest dev loop):**
  - Windows: `.\Server\run-local.ps1` (wraps `dotnet run --project Server/DyingHorizon.Server/DyingHorizon.Server.csproj`)
  - Linux/macOS: `./Server/run-local.sh`
  - Connect Unity Client to `ws://127.0.0.1:8080/ws`; inspect `http://127.0.0.1:8080/status`.
- **Docker Compose:**
  - `docker compose up --build` (builds `Server/Dockerfile` and exposes port `8080`).

### 7.5 Deploying to Google Cloud Platform (GCP)

- **Primary Path — GCP Cloud Run (Zero-Ops, Instant HTTPS/WSS, Free-Tier Friendly):**
  - Uses multi-stage `Server/Dockerfile` (`mcr.microsoft.com/dotnet/sdk:8.0` -> `mcr.microsoft.com/dotnet/aspnet:8.0`, non-root user, `EXPOSE 8080`).
  - Critical Cloud Run flags for a **single-world stateful massive-multiplayer server**:
    - `--min-instances=1` (keeps the persistent world alive with zero cold starts)
    - `--max-instances=1` (ensures ALL players land in the SAME authoritative world instance!)
    - `--no-cpu-throttling` (allocates CPU continuously so the 20 Hz simulation loop ticks even between HTTP requests)
    - `--timeout=3600` (allows 1-hour WebSocket gameplay sessions)
    - `--cpu=2 --memory=1Gi` (headroom for 100–250 concurrent players)
    - `--allow-unauthenticated` (game clients connect directly via `wss://<service-url>/ws`)
  - Provided scripts: `Deploy/gcp/cloudbuild.yaml`, `Deploy/gcp/deploy-cloudrun.ps1`, `Deploy/gcp/deploy-cloudrun.sh`.
- **Scale-Up Path — GCP Compute Engine (Container-Optimized OS):**
  - Provided script: `Deploy/gcp/deploy-gce.sh` deploys the exact same Docker image onto an `e2-standard-2` COS VM with firewall rules for port `8080` (and future UDP port `7777` if LiteNetLib transport is added later), supporting unbounded session durations (>60 min).

---

## 8. Unity 6 Client Architecture & 8-Bit Art Compliance

### 8.1 Client Bridge Responsibilities (`Assets/Scripts/Networking/`)

- **`DyingHorizon.Client.asmdef`** references `DyingHorizon.Shared`, `Unity.InputSystem`, and `Unity.TextMeshPro`.
- **`WebSocketClientTransport.cs`**:
  - Connects asynchronously via `ClientWebSocket` to `ClientConfig.ServerUrl` (defaults to `ws://127.0.0.1:8080/ws`, supports `wss://...` for GCP Cloud Run, overridable via Inspector or CLI arg `-serverUrl=...`).
  - Marshals received binary frames onto Unity's main thread via `ConcurrentQueue<byte[]>`.
- **`ClientEcsSession.cs`**:
  - Holds the client's `EcsWorld`, `WorldGenerator`, `WorldCollision`, `ClientPredictionController`, and remote interpolation table.
  - Processes `S2C_Welcome` (initializes deterministic `WorldGenerator` from server's `WorldSeed`, `ChunksX`, `ChunksY`), `S2C_WorldSnapshot`, `S2C_CombatEvents`, and `S2C_Pong` (computes rolling RTT ms).
- **`ClientChunkRenderer.cs`**:
  - Tracks the local player's current chunk `(pcx, pcy)` and maintains a loaded **`5 x 5` chunk window** (80 x 80 tiles — exceeds camera viewport + AOI radius cleanly).
  - Paints terrain onto the existing 4 Tilemaps (`groundTilemap`, `oceanTilemap`, `waveFoamTilemap`, `decoTilemap`) using the exact existing Wang tilesets (`ts_litoral_ocean_beach`, `ts_litoral_beach_grass`, `ts_litoral_dirt_grass`), `AnimatedTile_OceanoOndas`, and `AnimatedTile_OndasEspuma`. For inland biomes (`UrbanRuins`, `IndustrialWasteland`, `RadiationZone`), tints/maps tiles cleanly until dedicated pixel tilesets are generated via `.agents/skills/pixel-tileset/`.
  - Spawns pooled static prop views (`Coastal_Palm`, `Coastal_Pine`, `Dead_Tree`, `Abandoned_Shack`, `Wrecked_Boat`, `Rusted_Car`, `Rusted_Barrel`, `Coastal_Rock`, `Shelter_Campfire`) with `YSort2D` and `TreeCanopyFader2D` attached, strictly respecting `AGENTS.md` PPU rules (`64f` chars/enemies, `32f` weapons/campfires, `24f` trees, `16f` tiles/items/projectiles/shadows).
- **`EntityViewManager.cs`**:
  - Object-pools Unity visual GameObjects keyed by `uint NetId`:
    - **Players** (local + remote): `Survivor_Walk_0..2` (8 FPS cycle `0->1->0->2`), shadow, `YSort2D`, weapon holder (`wpn_pistol_1911`, `wpn_shotgun_rusty`, `wpn_rifle_assault`), `spr_muzzle_flash_8bit`, optional floating player name label.
    - **Mutants:** `spr_kraby_single`, `spr_zombie_walk_0..9`, `spr_birdie_single`, `YSort2D`, red damage flash on `HitConfirm`.
    - **Projectiles:** `spr_bullet_8bit`.
    - **Loot:** `item_supply_crate` and weapon pickup sprites with local sinusoidal bobbing.
- **`SetupMultiplayerScene.cs` (`Assets/Editor/`):**
  - Adds menu item **`DyingHorizon/Setup Multiplayer Client Scene`** to wire `MultiplayerBootstrap`, `ClientChunkRenderer`, `EntityViewManager`, and `ClientHudBridge` cleanly using existing sprites/tilesets in `Assets/` without breaking existing `SampleScene.unity`.

---

## 9. Verification, Testing & Load Benchmark Plan

| Test Suite | Command | Required Assertions |
| :--- | :--- | :--- |
| **Shared ECS & WorldGen Unit Tests** (`Server/DyingHorizon.Shared.Tests`) | `dotnet test Server/DyingHorizon.Shared.Tests` | 1. Entity creation, destruction, generation invalidation, swap-and-pop sparse-set integrity.<br>2. `SpatialHashGrid` radius & AABB queries match brute-force ground truth.<br>3. `WorldGenerator` produces bit-for-bit identical chunks across runs and regardless of chunk generation order; all 4 borders are `DeepOcean` solid; all 7 biomes & radiation hotspots exist in `16x16` default map; coastal spawn ring points are walkable sand.<br>4. `PlayerMovementSystem` diagonal normalization & solid wall slide.<br>5. `WeaponCombatSystem` + `ProjectileSystem` fire rate, ammo/reload, pellet spread, hit damage & kill.<br>6. `MutantAISystem` chase, patrol, obstacle avoidance, melee damage + radiation.<br>7. `SurvivalVitalsSystem` hunger/thirst drain, radiation exposure, death & respawn.<br>8. `LootAndPickupSystem` pickup + respawn.<br>9. Binary `PacketWriter`/`PacketReader` round-trip for every `C2S` and `S2C` message + malformed packet bounds safety. |
| **Server Integration Tests** (`Server/DyingHorizon.Server.Tests`) | `dotnet test Server/DyingHorizon.Server.Tests` | 1. Live ASP.NET Core Kestrel server starts cleanly; `/healthz`, `/readyz`, `/status`, `/metrics` return `200 OK` with valid JSON/Prometheus payloads.<br>2. Two real WebSocket clients connect, receive `S2C_Welcome` with identical `WorldSeed`, see each other in `S2C_WorldSnapshot`, move, shoot, collect loot, and verify AOI exclusion when placed `> 35` tiles apart.<br>3. Clean disconnect removes player entity from remote clients' AOI. |
| **Massive-Multiplayer Load Test** (`MassiveLoadTests.cs`) | `dotnet test Server/DyingHorizon.Server.Tests --filter Category=Load` | 1. Spawns **64+ concurrent simulated WebSocket bot clients** (configurable up to 100) connected to the real Kestrel server.<br>2. All bots send `C2S_Input` at 20 Hz (moving + firing) for >= 5 seconds (100+ server ticks).<br>3. Asserts: 100% connect & receive snapshots, **p95 tick duration < 25 ms** (budget 50 ms), average downstream bandwidth per client **< 25 KB/s**, zero server exceptions, clean disconnect back to `0` active players. |
| **Unity 6 Client Compilation Check** | Unity Editor / `Assembly-CSharp` & `DyingHorizon.Shared` & `DyingHorizon.Client` | Zero C# compiler errors or missing references in Unity 6000.6.10f1 (`noEngineReferences: true` passes on `DyingHorizon.Shared`). |

---

## 10. Parallel Implementation Plan & Worker File Ownership

To maximize parallelism with zero merge conflicts, implementation splits cleanly into 4 non-overlapping workers:

### Execution Order
1. **Prerequisite Check (Coordinator / `ecs-core`):** Confirm `.NET 8 SDK` is installed (`dotnet --list-sdks` shows `8.0.x`).
2. **Wave 1 (`ecs-core`):** Implement `Packages/com.dyinghorizon.shared/**`, `Server/DyingHorizon.Shared/DyingHorizon.Shared.csproj`, and `Server/DyingHorizon.Shared.Tests/**`. Run `dotnet test` until 100% green.
3. **Wave 2 (Parallel: `server-runtime`, `unity-client`, `gcp-deploy`):**
   - **`server-runtime`** builds `Server/DyingHorizon.Server.sln`, `Server/DyingHorizon.Server/**`, `Server/run-local.ps1`, `Server/run-local.sh`, and `Server/DyingHorizon.Server.Tests/**` (including 64–100 bot load test).
   - **`unity-client`** builds `Assets/Scripts/Networking/**` and `Assets/Editor/SetupMultiplayerScene.cs` against `Packages/com.dyinghorizon.shared`.
   - **`gcp-deploy`** builds `Server/Dockerfile`, `Server/.dockerignore`, `docker-compose.yml`, `Deploy/gcp/**`, `.env.example`, and updates `.gitignore` so `Server/**/*.csproj` and `Server/**/*.sln` are tracked.
4. **Wave 3 (Verification):** Run full `dotnet test Server/DyingHorizon.Server.sln`, smoke-test local server HTTP & WS endpoints, verify Unity 6 compilation, and hand off final paths/commands to `@docs-translator` for the `AGENTS.md` final sync pass.

### Strict File Ownership Table

| Worker | Exclusively Owned Paths | Must NOT Touch |
| :--- | :--- | :--- |
| **`ecs-core`** | `Packages/com.dyinghorizon.shared/**`, `Server/DyingHorizon.Shared/**`, `Server/DyingHorizon.Shared.Tests/**` | `Server/DyingHorizon.Server/**`, `Assets/**`, `Deploy/**`, `.gitignore`, `AGENTS.md` |
| **`server-runtime`** | `Server/DyingHorizon.Server.sln`, `Server/DyingHorizon.Server/**`, `Server/DyingHorizon.Server.Tests/**`, `Server/run-local.ps1`, `Server/run-local.sh` | `Packages/com.dyinghorizon.shared/**`, `Assets/**`, `Deploy/**`, `Server/Dockerfile`, `.gitignore`, `AGENTS.md` |
| **`unity-client`** | `Assets/Scripts/Networking/**`, `Assets/Editor/SetupMultiplayerScene.cs` | `Packages/com.dyinghorizon.shared/**`, `Server/**`, `Deploy/**`, `.gitignore`, `AGENTS.md` |
| **`gcp-deploy`** | `Server/Dockerfile`, `Server/.dockerignore`, `docker-compose.yml`, `Deploy/gcp/**`, `.env.example`, `.gitignore` (csproj/sln anchoring only) | `Packages/com.dyinghorizon.shared/**`, `Server/DyingHorizon.Server/**`, `Assets/**`, `AGENTS.md` |
