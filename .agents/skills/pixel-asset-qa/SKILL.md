---
name: pixel-asset-qa
description: >-
  Audit and validate pixel-art PNG assets and Unity 6 .meta import settings
  against Dying Horizon's strict 8-bit art rules (RGBA format, zero partial
  alpha, retro palette cap, native 16/24/32/64 grid multiples, Point filter,
  Uncompressed, MipMaps disabled, and category PPU). Use before committing new
  sprites/tilesets or whenever auditing Assets/Sprites/.
---

# Pixel Asset QA & Unity Import Auditor (Dying Horizon)

Validates raw or Unity-imported pixel-art PNGs and their sibling `.meta` files against `AGENTS.md` Section 2 rules. Returns exit code `0` on pass and `1` on failure so it works in both interactive agent workflows and CI checks.

## Rules Enforced

1. **PNG Format & RGBA Mode:** Every sprite must be a valid RGBA PNG.
2. **Zero Anti-Aliased Fringe (Hard Alpha):** Every pixel alpha must be strictly `0` or `255` (zero semi-transparent pixels `1..254`).
3. **Retro Palette Budget:** Default `<= 32` unique opaque RGB colors per sprite/tileset (override with `--max-colors 16` for tighter NES/SNES budgets).
4. **Native Pixel Grid Dimensions:** Width and height must be multiples of `16` or `24` (covering `16`, `24`, `32`, `48`, `64`, `96`, `128`, `256`, ...), or match `--expected-size WxH`.
5. **Unity 6 `.meta` Import Compliance (`--check-meta` / `--require-meta`):**
   - `textureType: 8` (`Sprite (2D and UI)`)
   - `textureSettings.filterMode: 0` (`FilterMode.Point`)
   - `mipmaps.enableMipMap: 0` (`Generate Mip Maps = false`)
   - `platformSettings`: `DefaultTexturePlatform` (and any platform with `overridden: 1`) must have `textureCompression: 0` (`Uncompressed`)
   - `spritePixelsToUnits`:
     - `64`: Characters & Enemies (`Survivor`, `Zombie`, `Kraby`, `Birdie`)
     - `32`: Weapons & Medium Structures (`wpn_*`, campfires, shacks, cars, boats)
     - `24`: Trees & Coastal Vegetation (`prop_coastal_palm`, `prop_dead_tree`, `prop_coastal_pine`)
     - `16`: Terrain Tiles, Items, Projectiles, Shadows (`ts_*`, `env_*`, `item_*`, `spr_bullet_*`, `shadow_*`)

## Running the Validator via `uv run`

Run [validate_pixel_assets.py](./scripts/validate_pixel_assets.py):

```powershell
# Audit a single newly generated sprite + its Unity .meta
uv run .agents/skills/pixel-asset-qa/scripts/validate_pixel_assets.py `
  --path Assets/Sprites/Weapons/wpn_pistol_1911.png --check-meta

# Audit an entire folder recursively with JSON output
uv run .agents/skills/pixel-asset-qa/scripts/validate_pixel_assets.py `
  --path Assets/Sprites/Environment/ZonaLitoral --require-meta --format json

# Strict 16-color + exact 32x32 check on a weapon sprite before Unity import
uv run .agents/skills/pixel-asset-qa/scripts/validate_pixel_assets.py `
  --path Assets/Sprites/Weapons/wpn_shotgun_rusty.png `
  --expected-size 32x32 --max-colors 16 --category weapon --check-meta
```

## Fixing Common QA Failures

| QA Error | Root Cause | Recommended Fix |
| :--- | :--- | :--- |
| `Found N partial-alpha pixels` | Anti-aliased export or blurry resize | Re-process through `pixel-static-sprite` (`process_static_sprite.py`) or `pixel-spritesheet` (`process_spritesheet.py`). |
| `Palette has N colors, exceeding 32` | Smooth gradients / diffusion noise | Re-run with `--palette dying-horizon` or `--max-colors 16`. |
| `.meta filterMode is 1` | Unity default Bilinear filtering | Fix via Unity Inspector or Unity CLI `script eval` (`TextureImporter.filterMode = FilterMode.Point`). Never hand-edit `.meta` sprite rects. |
| `.meta textureCompression is 1` | Unity default Normal compression | Set `TextureImporter.textureCompression = TextureImporterCompression.Uncompressed` in Unity. |
| `.meta spritePixelsToUnits mismatch` | Wrong PPU for asset category | Set `TextureImporter.spritePixelsToUnits` to `64` / `32` / `24` / `16` per category table above. |
