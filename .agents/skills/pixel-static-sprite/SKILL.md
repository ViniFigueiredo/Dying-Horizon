---
name: pixel-static-sprite
description: >-
  Generate and process game-ready 8-bit retro top-down static sprites (props,
  trees, weapons, loot items, structures, environmental objects) for Dying
  Horizon using the image-generator subagent (Nano Banana) and a uv-runnable
  Python post-processing script. Use whenever creating new static pixel-art
  sprites or converting raw concept/generated images into crisp Unity RGBA PNGs.
---

# Pixel Static Sprite Pipeline (Dying Horizon)

Produces crisp, zero-antialiasing 8-bit pixel-art static sprites conforming to Dying Horizon's art rules (`AGENTS.md` Section 2) and Unity 6 URP 2D import settings.

## Target Resolutions & Unity PPU Reference

| Category (`--category`) | Native Size (px) | Unity PPU | Typical Anchor | Naming Prefix |
| :--- | :--- | :---: | :--- | :--- |
| `item`, `projectile`, `shadow` | `16x16` | `16` | `center` | `item_`, `spr_`, `shadow_` |
| `prop` (small) | `16x16` | `16` | `bottom-center` | `prop_` |
| `tree`, `vegetation` | `24x24` or `48x48` | `24` | `bottom-center` | `prop_` |
| `weapon` | `32x32` | `32` | `center` | `wpn_` |
| `structure`, `prop` (medium) | `32x32` or `64x64` | `32` | `bottom-center` | `prop_` |
| `character`, `enemy` (static idle) | `64x64` | `64` | `bottom-center` | `spr_` |

## Step 1: Generate Raw Sprite with Nano Banana (`image-generator`)

Invoke the `image-generator` subagent to generate the raw image into a scratch folder (or `Sprites/<Category>/raw_...png`).

Use this prompt template (adapt the bracketed fields):

```text
Strict 8-bit retro pixel art sprite of [SUBJECT, e.g., rusted oil barrel / coastal dead palm tree / rusted 1911 pistol / medical supply crate] for a post-apocalyptic coastal survival horror top-down 2D game (Mini-DayZ / NES-SNES aesthetic).
Top-down 3/4 view, centered single object, chunky crisp pixel clusters, dark pixel outline, flat shading with muted post-apocalyptic coastal tones (rust, weathered wood, olive, faded steel, sand).
NO anti-aliasing, NO smooth gradients, NO drop shadow on the ground, NO text, NO frame or border.
Isolated on a completely flat, solid bright magenta (#FF00FF) background with zero vignette or lighting variation.
```

> **Chroma-key tip:** Use `#FF00FF` for almost all sprites because magenta is absent from Dying Horizon's palette (`references/dying_horizon_palette.json`). If the subject itself contains magenta/purple, switch the prompt background to solid bright cyan (`#00FFFF`) and pass `--bg-color "#00FFFF"`.

## Step 2: Process with `process_static_sprite.py` via `uv run`

Run [process_static_sprite.py](./scripts/process_static_sprite.py) using `uv run` (PEP 723 inline metadata automatically installs `pillow` and `numpy`):

```powershell
# Example 1: 32x32 Weapon locked to Dying Horizon weapons palette
uv run .agents/skills/pixel-static-sprite/scripts/process_static_sprite.py `
  Sprites/Armas/raw_pistol.png `
  -o Assets/Sprites/Weapons/wpn_pistol_makarov.png `
  --size 32 --category weapon --anchor center `
  --bg-mode flood --bg-color "#FF00FF" --bg-tolerance 55 `
  --palette dying-horizon --palette-preset weapons_gear `
  --despeckle --outline

# Example 2: 48x48 Coastal Tree with bottom-center anchor for YSort2D
uv run .agents/skills/pixel-static-sprite/scripts/process_static_sprite.py `
  Sprites/Tilemaps/Zona_Litoral/Props_e_Estruturas/raw_dead_palm.png `
  -o Assets/Sprites/Environment/ZonaLitoral/Props/prop_dead_palm.png `
  --size 48 --category tree --anchor bottom-center `
  --palette dying-horizon --palette-preset props_ruins `
  --despeckle --outline

# Example 3: 16x16 Loot Item with auto 12-color quantization
uv run .agents/skills/pixel-static-sprite/scripts/process_static_sprite.py `
  Sprites/raw_medkit.png `
  -o Assets/Sprites/Items/item_medkit.png `
  --size 16 --category item --anchor center --max-colors 12 --outline
```

### Key Flags

- `--size N` (or `--width W --height H`): Exact native output resolution.
- `--bg-mode flood|global|none`: `flood` (default) removes only background connected to the border, preserving enclosed interior pixels; use `global` if the sprite has enclosed cutouts showing `#FF00FF`. Built-in **JPEG chroma despill** automatically removes JPEG 4:2:0 purple halo bleed from dark outlines next to `#FF00FF` without eroding the outline.
- `--bg-color auto|#RRGGBB`: `auto` detects the uniform border color automatically.
- `--downsample mode|median|nearest`: `mode` (default) chooses the dominant pixel cluster per grid cell so edges never blur.
- `--palette dying-horizon` + `--palette-preset <name>`: Locks colors to [dying_horizon_palette.json](./references/dying_horizon_palette.json) (`master`, `coastal_terrain`, `props_ruins`, `weapons_gear`, `mutants_radiation`).
- `--max-colors N`: Auto-quantize opaque pixels to at most `N` colors (default `16`) when `--palette` is not set.
- `--outline` / `--despeckle`: Optional crisp 1px dark outline (`#101014`) and isolated stray-pixel cleanup.
- Sidecar JSON report (`<output>.report.json`): Automatically records dimensions, exact color count, palette hex list, and Unity import recommendations.

## Step 3: Unity 6 Import Configuration & Verification

1. Place the final PNG in `Assets/Sprites/<Subfolder>/` (keep raw source in `Sprites/` if archiving).
2. Configure the texture in Unity (or via Unity CLI `script eval`, never hand-editing `.meta` sprite rects):
   - `Texture Type`: `Sprite (2D and UI)` (`textureType: 8`)
   - `Sprite Mode`: `Single`
   - `Filter Mode`: `Point (no filter)` (`filterMode: 0`)
   - `Compression`: `None / Uncompressed` (`textureCompression: 0`)
   - `Generate Mip Maps`: `false` (`enableMipMap: 0`)
   - `Pixels Per Unit`: value reported in `recommended_ppu` (`64`, `32`, `24`, or `16`)
   - `Pivot`: `Bottom` (`0.5, 0.0`) for `YSort2D` props/trees/structures; `Center` (`0.5, 0.5`) for weapons/items/projectiles.
3. Validate the final PNG and its `.meta` using the `pixel-asset-qa` skill:

```powershell
uv run .agents/skills/pixel-asset-qa/scripts/validate_pixel_assets.py `
  --path Assets/Sprites/Weapons/wpn_pistol_makarov.png --check-meta
```
