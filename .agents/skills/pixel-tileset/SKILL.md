---
name: pixel-tileset
description: >-
  Generate and process 8-bit top-down terrain tiles, animated water frames,
  and 16-tile transition tilesets (4-bit cardinal RuleTile bitmask or 2-corner
  Wang tilesets) for Dying Horizon using Nano Banana (image-generator) and a
  uv-runnable Python script with 3x3 seam verification and Unity Tilemap
  metadata. Use when building coastal ground tiles, roads, ruins, radiation
  pools, or RuleTile terrain transitions.
---

# Pixel Tileset Pipeline (Dying Horizon)

Produces crisp `16x16` seamless ground tiles, animated tile strips (ocean waves/foam/radiation), and `64x64` (`4x4` of `16x16`) transition tilesets aligned with Dying Horizon's `ZonaLitoral` tilemaps and Unity 6 `RuleTile` workflows.

## Dying Horizon Tile Specs

- **Native Tile Size:** `16x16` pixels (`PPU = 16`).
- **Transition Sheet Size:** `64x64` (`4x4` grid of 16 tiles, matching `ts_litoral_ocean_beach.png`, `ts_litoral_beach_grass.png`, `ts_litoral_dirt_grass.png`).
- **Palette Preset:** `coastal_terrain` (or `master`) in `.agents/skills/pixel-static-sprite/references/dying_horizon_palette.json`.
- **Alpha Policy:** Opaque (`alpha = 255`) for ground/ocean tiles; strict hard alpha (`0` or `255`) for overlay decals (foam, cracks, puddles).

## Step 1: Generate Base Terrain Tiles with Nano Banana (`image-generator`)

Generate **flat top-down orthographic** base terrain tiles (never 3/4 angled for ground tiles):

```text
Strict 8-bit retro pixel art seamless top-down terrain tile texture of [TERRAIN, e.g., cracked dry coastal asphalt road / radioactive glowing green wasteland puddle / dry coastal sand with tiny pebbles] for a top-down 2D survival horror game (Mini-DayZ / NES-SNES aesthetic).
100% flat orthographic top-down view, fills the entire square frame edge-to-edge with zero border, zero margin, zero drop shadow, zero text.
Seamless tileable pattern with uniform lighting from left to right and top to bottom, chunky pixel clusters, muted post-apocalyptic coastal palette (4 to 6 colors max), NO anti-aliasing, NO smooth gradients.
```

For animated water/radiation frames, generate a `4x1` grid strip of `16x16` frames with subtle wave/bubble phase progression.

## Step 2: Process with `process_tileset.py` via `uv run`

Run [process_tileset.py](./scripts/process_tileset.py) using one of its 4 subcommands:

### A. Single Seamless Ground Tile + 3x3 Seam Preview

```powershell
# Use --downsample salient when raw 1024x1024 tiles have thin cracks, neon veins, or grate bars
uv run .agents/skills/pixel-tileset/scripts/process_tileset.py tile `
  Sprites/Tilemaps/Zona_Litoral/raw_radiation_pool.png `
  -o Assets/Sprites/Environment/env_radiation_tile.png `
  --tile-size 16 --opaque --downsample salient --make-seamless `
  --palette dying-horizon --palette-preset coastal_terrain `
  --preview-3x3 Sprites/Tilemaps/Zona_Litoral/preview_radiation_3x3.png

# If Nano Banana outputs a 2x2 repeating panel (e.g. industrial steel grating),
# isolate one panel with --crop-box "0,0,0.5,0.5" before downsampling to 16x16:
uv run .agents/skills/pixel-tileset/scripts/process_tileset.py tile `
  Sprites/Generated/Tiles/raw_industrial_floor.jpg `
  -o Assets/Sprites/Generated/Tiles/env_industrial_floor_tile.png `
  --crop-box "0,0,0.5,0.5" --tile-size 16 --opaque --downsample salient --max-colors 10 `
  --preview-3x3 Sprites/Generated/Tiles/preview_industrial_floor_3x3.png
```

### B. 16-Tile Transition Tileset (`wang-corner16` or `cardinal16`)

Automatically combines two base tiles (`--base-a` outer terrain, `--base-b` inner terrain) into a seamless `64x64` (`4x4`) tileset with organic 8-bit pixel edges, Unity `RuleTile` JSON metadata, and an 8x8 autotiled demo preview map:

```powershell
# 2-corner Wang transition (matches existing ts_litoral_* sheets)
uv run .agents/skills/pixel-tileset/scripts/process_tileset.py transitions `
  --base-a Assets/Sprites/Environment/env_sand_tile.png `
  --base-b Assets/Sprites/Environment/env_radiation_tile.png `
  -o Assets/Sprites/Environment/ZonaLitoral/Tilesets/ts_litoral_sand_radiation.png `
  --layout wang-corner16 --tile-size 16 --edge-roughness 2 --seed 2026 `
  --palette dying-horizon --palette-preset coastal_terrain `
  --preview-map Sprites/Tilemaps/Zona_Litoral/preview_sand_radiation_map.png

# 4-bit Cardinal bitmask (N=1, E=2, S=4, W=8) directly mapped to Unity RuleTile 3x3 rules
uv run .agents/skills/pixel-tileset/scripts/process_tileset.py transitions `
  --base-a Assets/Sprites/Environment/env_sand_tile.png `
  --base-b Assets/Sprites/Environment/env_grass_tile.png `
  -o Assets/Sprites/Environment/ZonaLitoral/Tilesets/ts_litoral_sand_grass_cardinal.png `
  --layout cardinal16 --tile-size 16 --border-width 4 --edge-roughness 2 `
  --edge-rim-color "#6F553D" `
  --preview-map Sprites/Tilemaps/Zona_Litoral/preview_cardinal_map.png
```

### C. Slice Multi-Tile Sheet or Animated Wave Strip

```powershell
uv run .agents/skills/pixel-tileset/scripts/process_tileset.py slice `
  Sprites/Tilemaps/Zona_Litoral/raw_rad_waves_4x1.png `
  -o Assets/Sprites/Environment/ZonaLitoral/ts_rad_waves_sheet.png `
  --cols 4 --rows 1 --tile-size 16 --opaque `
  --palette dying-horizon --palette-preset coastal_terrain `
  --export-tiles Assets/Sprites/Environment/ZonaLitoral/ts_rad_waves `
  --tile-prefix ts_rad_wave_frame
```

### D. Check Seamlessness of an Existing Tile

```powershell
uv run .agents/skills/pixel-tileset/scripts/process_tileset.py check-seamless `
  Assets/Sprites/Environment/env_sand_tile.png `
  --preview-3x3 Sprites/Tilemaps/Zona_Litoral/preview_sand_3x3.png
```

## Step 3: Unity 6 Tilemap / RuleTile Integration & QA

1. Inspect the `--preview-3x3` or `--preview-map` PNG to confirm zero visible seams.
2. Import the tileset in Unity 6 with `Filter Mode = Point`, `Compression = None`, `Generate Mip Maps = false`, `PPU = 16`.
3. For 16-tile sheets (`Sprite Mode = Multiple`), slice using the `unity_rect` entries in `<output>.tileset.json` via `ISpriteEditorDataProvider` (`sprite-editor` workflow), then create the `RuleTile` using the `ruletile_3x3` / `cardinal_neighbors` metadata (`create-tile-palette-or-rule-tiles` workflow).
4. Validate with `pixel-asset-qa`:

```powershell
uv run .agents/skills/pixel-asset-qa/scripts/validate_pixel_assets.py `
  --path Assets/Sprites/Environment/ZonaLitoral/Tilesets/ts_litoral_sand_radiation.png --check-meta
```
