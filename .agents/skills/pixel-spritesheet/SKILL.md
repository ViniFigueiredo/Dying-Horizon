---
name: pixel-spritesheet
description: >-
  Generate and process 8-bit multi-frame pixel-art animation spritesheets
  (walk, idle, attack, death) for Dying Horizon characters and mutants using
  Nano Banana (image-generator) and a uv-runnable Python script with uniform
  foot-anchor alignment, shared cross-frame palette quantization, Unity
  slicing manifests, and animated GIF visual QA previews. Use when creating
  or re-processing animated characters, enemies, or effect strips.
---

# Pixel Spritesheet Pipeline (Dying Horizon)

Converts Nano Banana (`image-generator`) multi-frame sheets or individual raw frames into flicker-free, foot-aligned 8-bit spritesheets ready for Unity 6 `Sprite Mode: Multiple` and `ISpriteEditorDataProvider`.

## Standard Animation Specs

| Entity | Frame Size | PPU | Anchor / Pivot | Typical FPS | Naming Convention |
| :--- | :---: | :---: | :--- | :---: | :--- |
| Survivor (`character`) | `64x64` | `64` | `bottom-center` (`0.5, 0.0`) | `8` | `spr_survivor_walk_spritesheet.png` |
| Mutants (`enemy`: Zombie, Kraby, Birdie) | `64x64` | `64` | `bottom-center` (`0.5, 0.0`) | `8-10` | `spr_zombie_walk_spritesheet.png` |
| Muzzle Flash / Explosion FX (`projectile`) | `16x16` or `32x32` | `16` or `32` | `center` (`0.5, 0.5`) | `12` | `spr_muzzle_flash_sheet.png` |

## Step 1: Generate Raw Animation Sheet with Nano Banana (`image-generator`)

Invoke the `image-generator` subagent. Request a **strictly uniform grid** (e.g., `4 columns x 1 row` for a 4-frame walk cycle, or `4 columns x 2 rows` for 8 frames) so grid slicing is exact:

```text
Strict 8-bit retro pixel art animation spritesheet of [ENTITY & ACTION, e.g., post-apocalyptic coastal survivor walking right, 4-frame walk cycle] for a top-down 2D survival horror game (Mini-DayZ style).
Arranged in an evenly spaced [4 columns by 1 row] horizontal grid, identical character scale and proportions in every frame, feet aligned along the exact same horizontal baseline.
Chunky crisp pixel art, dark pixel outline, muted post-apocalyptic colors, NO anti-aliasing, NO motion blur, NO ground shadow, NO grid lines, NO borders, NO labels or numbers.
Completely flat solid bright magenta (#FF00FF) background across the entire sheet.
```

> **Real-world Nano Banana JPEG tips:**
> - Nano Banana saves `.jpg` renders (with up to `16:9` aspect ratio for 4x1 strips). Always use `--auto-detect --merge-gap 12` when spacing varies across a 16:9 strip.
> - Use `--bg-mode global --bg-color "#FF00FF" --bg-tolerance 65 --defringe-passes 2` for characters/mutants whose arms or legs form enclosed magenta pockets against the torso.
> - Built-in **JPEG chroma despill** automatically cleans 4:2:0 purple/magenta outline ringing without eroding the sprite's crisp dark outline.

## Step 2: Process with `process_spritesheet.py` via `uv run`

Run [process_spritesheet.py](./scripts/process_spritesheet.py) using `uv run`:

```powershell
# Example 1: Grid-sliced 4x1 mutant walk cycle with Dying Horizon palette + GIF preview + individual frames
uv run .agents/skills/pixel-spritesheet/scripts/process_spritesheet.py `
  Sprites/Inimigos/Kraby/raw_kraby_walk_4x1.png `
  -o Assets/Sprites/Enemies/Kraby/spr_kraby_walk_spritesheet.png `
  --cols 4 --rows 1 --frame-size 64 --category enemy `
  --anchor bottom-center --scale-mode uniform `
  --bg-mode flood --bg-color "#FF00FF" --bg-tolerance 55 `
  --palette dying-horizon --palette-preset mutants_radiation `
  --despeckle --outline --fps 8 `
  --export-frames Assets/Sprites/Enemies/Kraby/Frames `
  --frame-prefix spr_kraby_walk `
  --preview-gif Sprites/Inimigos/Kraby/preview_kraby_walk.gif

# Example 2: Auto-detect unevenly spaced frames from a raw sheet
uv run .agents/skills/pixel-spritesheet/scripts/process_spritesheet.py `
  Sprites/Personagens/Sobrevivente/raw_survivor_attack.png `
  -o Assets/Sprites/spr_survivor_attack_sheet.png `
  --auto-detect --merge-gap 6 --frame-size 64 --category character `
  --max-colors 16 --fps 10 --preview-gif Sprites/Personagens/Sobrevivente/preview_attack.gif

# Example 3: Pack a folder of individual raw frames into one unified sheet
uv run .agents/skills/pixel-spritesheet/scripts/process_spritesheet.py `
  Sprites/Inimigos/Zombie/Frames `
  -o Assets/Sprites/Enemies/Zombie/spr_zombie_walk_clean.png `
  --frame-size 64 --out-cols 5 --category enemy --max-colors 16 --fps 8
```

### Why These Defaults Matter

- `--scale-mode uniform`: Computes one shared scale factor from the largest frame so characters never visibly grow/shrink mid-walk.
- `--anchor bottom-center`: Locks every frame's bottom opaque pixel to the exact same foot row, eliminating vertical jitter.
- **Shared cross-frame palette quantization**: Pools opaque pixels across all frames before computing the palette so colors never flicker between frames.
- **Manifest (`<output>.manifest.json`)**: Contains both `pil_rect` (top-left origin) and `unity_rect` (bottom-left origin) for direct use in Unity 6 `ISpriteEditorDataProvider`.

## Step 3: Slice in Unity 6 & Run QA

1. Inspect the generated `--preview-gif` to verify smooth motion, zero foot jitter, and clean silhouette.
2. Slice the sheet in Unity 6 using the `sprite-editor` workflow (`ISpriteEditorDataProvider` via Unity CLI `script eval`) using the exact `unity_rect`, `name`, and `pivot` values from `<output>.manifest.json`. Do NOT hand-edit `.meta` sprite rects.
3. Verify import settings (`FilterMode.Point`, `Uncompressed`, `Generate Mip Maps = false`, `PPU = 64`) and run `pixel-asset-qa`:

```powershell
uv run .agents/skills/pixel-asset-qa/scripts/validate_pixel_assets.py `
  --path Assets/Sprites/Enemies/Kraby/spr_kraby_walk_spritesheet.png --check-meta
```
