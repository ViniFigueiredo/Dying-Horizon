"""
Automated end-to-end test suite for Dying Horizon's Pixel Art Asset Pipeline skills.

Run via:
  uv run --with pytest --with pillow --with numpy pytest .agents/skills/tests/test_pixel_pipeline.py -v
"""

from __future__ import annotations

import json
from pathlib import Path
import subprocess
import sys

import numpy as np
from PIL import Image
import pytest

REPO_ROOT = Path(__file__).resolve().parents[3]
SKILLS_ROOT = REPO_ROOT / ".agents" / "skills"

STATIC_SCRIPT = SKILLS_ROOT / "pixel-static-sprite" / "scripts" / "process_static_sprite.py"
SHEET_SCRIPT = SKILLS_ROOT / "pixel-spritesheet" / "scripts" / "process_spritesheet.py"
TILESET_SCRIPT = SKILLS_ROOT / "pixel-tileset" / "scripts" / "process_tileset.py"
QA_SCRIPT = SKILLS_ROOT / "pixel-asset-qa" / "scripts" / "validate_pixel_assets.py"
PALETTE_JSON = SKILLS_ROOT / "pixel-static-sprite" / "references" / "dying_horizon_palette.json"


def run_script(script: Path, args: list[str], use_uv: bool = False) -> subprocess.CompletedProcess[str]:
    cmd = ["uv", "run", str(script), *args] if use_uv else [sys.executable, str(script), *args]
    return subprocess.run(
        cmd,
        cwd=str(REPO_ROOT),
        capture_output=True,
        text=True,
        check=False,
    )


def make_unity_meta(
    texture_type: int = 8,
    filter_mode: int = 0,
    enable_mip_map: int = 0,
    ppu: int = 32,
    default_compression: int = 0,
    standalone_compression: int = 1,
    standalone_overridden: int = 0,
) -> str:
    return f"""fileFormatVersion: 2
guid: 1234567890abcdef1234567890abcdef
TextureImporter:
  serializedVersion: 13
  mipmaps:
    mipMapMode: 0
    enableMipMap: {enable_mip_map}
  textureSettings:
    serializedVersion: 2
    filterMode: {filter_mode}
    aniso: 1
  spriteMode: 1
  spritePixelsToUnits: {ppu}
  textureType: {texture_type}
  platformSettings:
  - serializedVersion: 4
    buildTarget: DefaultTexturePlatform
    maxTextureSize: 2048
    textureCompression: {default_compression}
    overridden: 0
  - serializedVersion: 4
    buildTarget: Standalone
    maxTextureSize: 2048
    textureCompression: {standalone_compression}
    overridden: {standalone_overridden}
"""


# ---------------------------------------------------------------------------
# 1. pixel-static-sprite tests
# ---------------------------------------------------------------------------


def test_static_sprite_chroma_flood_preserves_interior_and_locks_palette(tmp_path: Path) -> None:
    """Flood-fill removes noisy magenta border + fringe while preserving enclosed interior magenta."""
    raw = np.zeros((128, 128, 4), dtype=np.uint8)
    # Slightly noisy magenta chroma background (#FF00FF +/- noise)
    raw[:, :] = (254, 4, 252, 255)
    raw[0:4, :] = (255, 0, 255, 255)

    # Anti-aliased magenta fringe ring around sprite
    raw[22:106, 30:98] = (210, 40, 200, 180)
    # Solid steel/rust body
    raw[26:102, 34:94] = (130, 74, 42, 255)
    raw[34:94, 42:86] = (71, 76, 93, 255)
    # Enclosed interior magenta detail (must survive flood-fill!)
    raw[56:72, 56:72] = (255, 0, 255, 255)

    raw_path = tmp_path / "raw_crate.png"
    out_path = tmp_path / "wpn_test_gun.png"
    Image.fromarray(raw, mode="RGBA").save(raw_path)

    res = run_script(
        STATIC_SCRIPT,
        [
            str(raw_path),
            "-o",
            str(out_path),
            "--size",
            "32",
            "--category",
            "weapon",
            "--anchor",
            "center",
            "--bg-mode",
            "flood",
            "--bg-color",
            "auto",
            "--bg-tolerance",
            "50",
            "--palette",
            "dying-horizon",
            "--palette-preset",
            "weapons_gear",
            "--outline",
        ],
    )
    assert res.returncode == 0, res.stderr
    assert out_path.is_file()
    report_path = out_path.with_suffix(".report.json")
    assert report_path.is_file()

    out_img = np.asarray(Image.open(out_path))
    assert out_img.shape == (32, 32, 4)

    # Strict 0/255 alpha (zero anti-aliased fringe)
    alpha = out_img[:, :, 3]
    assert set(np.unique(alpha).tolist()).issubset({0, 255})
    # Corners must be transparent
    assert alpha[0, 0] == 0 and alpha[31, 31] == 0
    # Center (where enclosed magenta sat) must remain opaque!
    assert alpha[16, 16] == 255

    # Every opaque pixel must belong strictly to weapons_gear preset (+ outline #101014 which is in preset)
    pal_data = json.loads(PALETTE_JSON.read_text(encoding="utf-8"))
    allowed_hex = set(pal_data["presets"]["weapons_gear"])
    report = json.loads(report_path.read_text(encoding="utf-8"))
    assert report["recommended_ppu"] == 32
    assert report["has_partial_alpha"] is False
    assert set(report["palette_hex"]).issubset(allowed_hex)

    # Must pass QA validator cleanly
    qa = run_script(QA_SCRIPT, ["--path", str(out_path)])
    assert qa.returncode == 0, qa.stdout + qa.stderr


def test_static_sprite_despeckle_and_max_colors(tmp_path: Path) -> None:
    """Despeckle strips isolated stray pixels; auto-quantization enforces max-colors."""
    raw = np.zeros((32, 32, 4), dtype=np.uint8)
    # Rainbow gradient box (many colors)
    for y in range(6, 26):
        for x in range(6, 26):
            raw[y, x] = ((x * 11) % 256, (y * 13) % 256, ((x + y) * 7) % 256, 255)
    # Isolated stray 1px speckle in corner
    raw[1, 1] = (200, 100, 50, 255)

    raw_path = tmp_path / "noisy_item.png"
    out_path = tmp_path / "item_clean.png"
    Image.fromarray(raw, mode="RGBA").save(raw_path)

    res = run_script(
        STATIC_SCRIPT,
        [
            str(raw_path),
            "-o",
            str(out_path),
            "--size",
            "32",
            "--no-crop",
            "--bg-mode",
            "none",
            "--max-colors",
            "8",
            "--despeckle",
        ],
    )
    assert res.returncode == 0, res.stderr
    arr = np.asarray(Image.open(out_path))
    assert arr[1, 1, 3] == 0, "Isolated stray pixel should have been despeckled"
    opaque_rgb = arr[:, :, :3][arr[:, :, 3] == 255]
    assert len(np.unique(opaque_rgb, axis=0)) <= 8


# ---------------------------------------------------------------------------
# 2. pixel-spritesheet tests
# ---------------------------------------------------------------------------


def test_spritesheet_grid_alignment_shared_palette_and_gif(tmp_path: Path) -> None:
    """Grid slicing aligns feet identically, shares palette across frames, exports frames & GIF."""
    # Build 4x1 raw sheet (4 * 96 = 384 x 96) with slightly jittered vertical positions & different shades
    sheet = np.full((96, 384, 4), (255, 0, 255, 255), dtype=np.uint8)
    frame_y_offsets = [12, 20, 8, 16]  # deliberate vertical jitter in raw input
    for i, y_off in enumerate(frame_y_offsets):
        cx = i * 96 + 48
        # Draw body (40x56) with slightly varied RGB per frame (30+ total unique colors across sheet)
        for dy in range(56):
            for dx in range(-18, 18):
                r = min(255, 60 + i * 10 + (dy % 8) * 12)
                g = min(255, 110 + (dx % 7) * 10)
                b = min(255, 50 + (dy % 5) * 15)
                sheet[y_off + dy, cx + dx] = (r, g, b, 255)

    raw_sheet = tmp_path / "raw_zombie_4x1.png"
    out_sheet = tmp_path / "spr_zombie_walk_spritesheet.png"
    frames_dir = tmp_path / "frames"
    gif_path = tmp_path / "preview.gif"
    Image.fromarray(sheet, mode="RGBA").save(raw_sheet)

    res = run_script(
        SHEET_SCRIPT,
        [
            str(raw_sheet),
            "-o",
            str(out_sheet),
            "--cols",
            "4",
            "--rows",
            "1",
            "--frame-size",
            "64",
            "--category",
            "enemy",
            "--anchor",
            "bottom-center",
            "--max-colors",
            "12",
            "--fps",
            "8",
            "--export-frames",
            str(frames_dir),
            "--frame-prefix",
            "spr_zombie_walk",
            "--preview-gif",
            str(gif_path),
            "--preview-scale",
            "2",
        ],
    )
    assert res.returncode == 0, res.stderr
    assert out_sheet.is_file()
    assert gif_path.is_file()
    manifest_path = out_sheet.with_suffix(".manifest.json")
    assert manifest_path.is_file()

    arr = np.asarray(Image.open(out_sheet))
    assert arr.shape == (64, 256, 4)
    # Zero partial alpha
    assert set(np.unique(arr[:, :, 3]).tolist()).issubset({0, 255})
    # Shared cross-frame palette strictly <= 12 colors
    opaque_rgb = arr[:, :, :3][arr[:, :, 3] == 255]
    assert len(np.unique(opaque_rgb, axis=0)) <= 12

    # Every frame must share the exact same bottom foot baseline Y!
    foot_rows = []
    for i in range(4):
        frame = arr[:, i * 64 : (i + 1) * 64]
        ys = np.where(frame[:, :, 3] == 255)[0]
        foot_rows.append(int(ys.max()))
    assert len(set(foot_rows)) == 1, f"Feet jittered across frames: {foot_rows}"

    # Verify individual exported frames
    for i in range(4):
        fp = frames_dir / f"spr_zombie_walk_{i}.png"
        assert fp.is_file()
        assert Image.open(fp).size == (64, 64)

    # Verify manifest unity_rect & metadata
    manifest = json.loads(manifest_path.read_text(encoding="utf-8"))
    assert manifest["frame_count"] == 4
    assert manifest["recommended_ppu"] == 64
    assert manifest["pivot"] == {"x": 0.5, "y": 0.0}
    assert manifest["frames"][0]["unity_rect"] == {"x": 0, "y": 0, "width": 64, "height": 64}
    assert manifest["frames"][3]["unity_rect"] == {"x": 192, "y": 0, "width": 64, "height": 64}

    # Verify animated preview GIF
    with Image.open(gif_path) as gif:
        assert gif.format == "GIF"
        assert getattr(gif, "n_frames", 1) == 4
        assert gif.size == (128, 128)

    # Passes QA validator
    qa = run_script(QA_SCRIPT, ["--path", str(out_sheet)])
    assert qa.returncode == 0, qa.stdout + qa.stderr


def test_spritesheet_auto_detect_uneven_frames(tmp_path: Path) -> None:
    """Auto-detect extracts unevenly placed sprites in left-to-right, top-to-bottom order."""
    sheet = np.full((120, 200, 4), (0, 255, 255, 255), dtype=np.uint8)
    # Row 1: two sprites unevenly spaced
    sheet[10:42, 8:36] = (180, 40, 40, 255)
    sheet[14:46, 120:152] = (40, 180, 40, 255)
    # Row 2: one sprite
    sheet[70:105, 50:85] = (40, 40, 180, 255)

    raw = tmp_path / "raw_uneven.png"
    out = tmp_path / "spr_detected.png"
    Image.fromarray(sheet, mode="RGBA").save(raw)

    res = run_script(
        SHEET_SCRIPT,
        [
            str(raw),
            "-o",
            str(out),
            "--auto-detect",
            "--frame-size",
            "32",
            "--out-cols",
            "2",
        ],
    )
    assert res.returncode == 0, res.stderr
    manifest = json.loads(out.with_suffix(".manifest.json").read_text(encoding="utf-8"))
    assert manifest["frame_count"] == 3
    assert manifest["sheet_dimensions"] == {"width": 64, "height": 64}
    # Verify unity_rect bottom-left origin on multi-row sheet (row 0 top -> unity_y=32, row 1 bottom -> unity_y=0)
    assert manifest["frames"][0]["unity_rect"]["y"] == 32
    assert manifest["frames"][2]["unity_rect"]["y"] == 0


# ---------------------------------------------------------------------------
# 3. pixel-tileset tests
# ---------------------------------------------------------------------------


def test_tileset_single_tile_seamless_and_3x3_preview(tmp_path: Path) -> None:
    """Single tile downsampling + seamless repair + 3x3 preview + check-seamless."""
    # Create deliberately non-seamless gradient image (dark left -> bright right)
    raw = np.zeros((64, 64, 4), dtype=np.uint8)
    for y in range(64):
        for x in range(64):
            raw[y, x] = (int(x * 3.5), int(y * 3.0), 80, 255)

    raw_path = tmp_path / "raw_ground.png"
    tile_path = tmp_path / "env_ground_tile.png"
    preview_path = tmp_path / "preview_3x3.png"
    Image.fromarray(raw, mode="RGBA").save(raw_path)

    res = run_script(
        TILESET_SCRIPT,
        [
            "tile",
            str(raw_path),
            "-o",
            str(tile_path),
            "--tile-size",
            "16",
            "--opaque",
            "--make-seamless",
            "--palette",
            "dying-horizon",
            "--palette-preset",
            "coastal_terrain",
            "--preview-3x3",
            str(preview_path),
            "--preview-scale",
            "4",
        ],
    )
    assert res.returncode == 0, res.stderr
    assert tile_path.is_file()
    assert preview_path.is_file()
    assert Image.open(tile_path).size == (16, 16)
    assert Image.open(preview_path).size == (16 * 3 * 4, 16 * 3 * 4)

    # Check-seamless subcommand works
    chk = run_script(TILESET_SCRIPT, ["check-seamless", str(tile_path)])
    assert chk.returncode == 0, chk.stderr
    chk_data = json.loads(chk.stdout)
    assert "seamless_score" in chk_data["seamless_check"]

    # Passes QA validator
    qa = run_script(QA_SCRIPT, ["--path", str(tile_path)])
    assert qa.returncode == 0, qa.stdout + qa.stderr


def test_tileset_slice_animated_frames(tmp_path: Path) -> None:
    """Slice 4x1 raw water strip into 64x16 tileset + individual exported 16x16 tiles."""
    raw = np.zeros((32, 128, 4), dtype=np.uint8)
    colors = [(1, 34, 75), (16, 46, 80), (36, 84, 120), (76, 136, 168)]
    for i, rgb in enumerate(colors):
        raw[:, i * 32 : (i + 1) * 32] = (*rgb, 255)

    raw_path = tmp_path / "raw_waves.png"
    out_path = tmp_path / "ts_waves.png"
    exp_dir = tmp_path / "tiles"
    Image.fromarray(raw, mode="RGBA").save(raw_path)

    res = run_script(
        TILESET_SCRIPT,
        [
            "slice",
            str(raw_path),
            "-o",
            str(out_path),
            "--cols",
            "4",
            "--rows",
            "1",
            "--tile-size",
            "16",
            "--opaque",
            "--export-tiles",
            str(exp_dir),
            "--tile-prefix",
            "ts_wave",
        ],
    )
    assert res.returncode == 0, res.stderr
    assert Image.open(out_path).size == (64, 16)
    for i in range(4):
        assert (exp_dir / f"ts_wave_{i}.png").is_file()


@pytest.mark.parametrize("layout", ["wang-corner16", "cardinal16"])
def test_tileset_transitions_both_layouts_and_seam_continuity(tmp_path: Path, layout: str) -> None:
    """Generate 16-tile transitions for both Wang and Cardinal layouts + preview map + QA pass."""
    sand = np.full((16, 16, 4), (247, 212, 121, 255), dtype=np.uint8)
    grass = np.full((16, 16, 4), (63, 150, 48, 255), dtype=np.uint8)
    sand_p = tmp_path / "env_sand_tile.png"
    grass_p = tmp_path / "env_grass_tile.png"
    out_p = tmp_path / f"ts_litoral_sand_grass_{layout}.png"
    map_p = tmp_path / f"preview_map_{layout}.png"
    Image.fromarray(sand, mode="RGBA").save(sand_p)
    Image.fromarray(grass, mode="RGBA").save(grass_p)

    res = run_script(
        TILESET_SCRIPT,
        [
            "transitions",
            "--base-a",
            str(sand_p),
            "--base-b",
            str(grass_p),
            "-o",
            str(out_p),
            "--layout",
            layout,
            "--tile-size",
            "16",
            "--edge-roughness",
            "2",
            "--seed",
            "2026",
            "--preview-map",
            str(map_p),
        ],
    )
    assert res.returncode == 0, res.stderr
    assert out_p.is_file()
    assert map_p.is_file()

    sheet = np.asarray(Image.open(out_p))
    assert sheet.shape == (64, 64, 4)

    meta = json.loads(out_p.with_suffix(".tileset.json").read_text(encoding="utf-8"))
    assert meta["tile_count"] == 16
    assert len(meta["tiles"]) == 16

    # Extract 16 tiles
    tiles = [
        sheet[(i // 4) * 16 : (i // 4 + 1) * 16, (i % 4) * 16 : (i % 4 + 1) * 16]
        for i in range(16)
    ]
    if layout == "wang-corner16":
        # Tile 0 must be 100% sand, Tile 15 must be 100% grass
        assert np.all(tiles[0] == sand)
        assert np.all(tiles[15] == grass)
        # Edge continuity check: right edge of tile mask=6 (NE=1, SE=1) must match left edge of tile mask=9 (NW=1, SW=1)
        assert np.array_equal(tiles[6][:, -1], tiles[9][:, 0])
        # Top edge of tile mask=3 (NW=1, NE=1) must match bottom edge of tile mask=12 (SE=1, SW=1)
        assert np.array_equal(tiles[3][0, :], tiles[12][-1, :])
    else:
        # cardinal16: Tile 15 (N=E=S=W=1) is 100% grass, and RuleTile metadata is present
        assert np.all(tiles[15] == grass)
        assert meta["tiles"][15]["ruletile_3x3"] == ["X.X", ".*.", "X.X"]
        assert meta["tiles"][0]["ruletile_3x3"] == ["X!X", "!*!", "X!X"]

    qa = run_script(QA_SCRIPT, ["--path", str(out_p)])
    assert qa.returncode == 0, qa.stdout + qa.stderr


# ---------------------------------------------------------------------------
# 4. pixel-asset-qa tests (pass, fail cases, Unity .meta & real uv run CLI)
# ---------------------------------------------------------------------------


def test_qa_validator_passes_clean_asset_and_valid_meta(tmp_path: Path) -> None:
    arr = np.zeros((32, 32, 4), dtype=np.uint8)
    arr[4:28, 4:28] = (71, 76, 93, 255)
    png = tmp_path / "wpn_clean.png"
    Image.fromarray(arr, mode="RGBA").save(png)
    Path(f"{png}.meta").write_text(make_unity_meta(ppu=32), encoding="utf-8")

    res = run_script(QA_SCRIPT, ["--path", str(png), "--require-meta", "--format", "json"])
    assert res.returncode == 0, res.stdout + res.stderr
    data = json.loads(res.stdout)
    assert data["all_passed"] is True
    assert data["passed_count"] == 1


def test_qa_validator_catches_partial_alpha_excess_colors_and_bad_dims(tmp_path: Path) -> None:
    # Bad dimensions (37x37) + partial alpha + >32 colors
    arr = np.zeros((37, 37, 4), dtype=np.uint8)
    for y in range(37):
        for x in range(37):
            arr[y, x] = ((x * 7) % 256, (y * 9) % 256, 120, 255)
    arr[5, 5, 3] = 128  # anti-aliased fringe pixel

    bad_png = tmp_path / "bad_sprite.png"
    Image.fromarray(arr, mode="RGBA").save(bad_png)

    res = run_script(QA_SCRIPT, ["--path", str(bad_png), "--format", "json"])
    assert res.returncode == 1
    data = json.loads(res.stdout)
    errs = " | ".join(data["results"][0]["errors"])
    assert "partial-alpha" in errs
    assert "exceeding retro limit" in errs
    assert "not multiples of native" in errs


def test_qa_validator_catches_bad_unity_meta_settings(tmp_path: Path) -> None:
    arr = np.full((32, 32, 4), (40, 40, 40, 255), dtype=np.uint8)
    png = tmp_path / "wpn_bad_meta.png"
    Image.fromarray(arr, mode="RGBA").save(png)
    Path(f"{png}.meta").write_text(
        make_unity_meta(
            texture_type=0,
            filter_mode=1,
            enable_mip_map=1,
            ppu=100,
            default_compression=1,
            standalone_compression=1,
            standalone_overridden=1,
        ),
        encoding="utf-8",
    )

    res = run_script(QA_SCRIPT, ["--path", str(png), "--check-meta", "--format", "json"])
    assert res.returncode == 1
    errs = " | ".join(json.loads(res.stdout)["results"][0]["errors"])
    assert "textureType" in errs
    assert "filterMode" in errs
    assert "enableMipMap" in errs
    assert "spritePixelsToUnits" in errs
    assert "textureCompression" in errs


def test_qa_validator_real_dying_horizon_assets_via_uv_run() -> None:
    """Verify real uv run execution on Windows PowerShell against existing compliant repo sprites."""
    crate = REPO_ROOT / "Assets" / "Sprites" / "Items" / "item_supply_crate.png"
    sand = REPO_ROOT / "Assets" / "Sprites" / "Environment" / "env_sand_tile.png"
    if not crate.is_file() or not sand.is_file():
        pytest.skip("Repository sample assets not present")

    for asset in (crate, sand):
        res = run_script(
            QA_SCRIPT,
            ["--path", str(asset), "--require-meta", "--strict-warnings"],
            use_uv=True,
        )
        assert res.returncode == 0, f"uv run QA failed on {asset}:\n{res.stdout}\n{res.stderr}"


def test_all_four_scripts_help_via_uv_run() -> None:
    """Smoke-test PEP 723 inline uv run invocation for every skill script on Windows PowerShell."""
    for script in (STATIC_SCRIPT, SHEET_SCRIPT, TILESET_SCRIPT, QA_SCRIPT):
        res = run_script(script, ["--help"], use_uv=True)
        assert res.returncode == 0, f"uv run --help failed for {script}:\n{res.stderr}"


def test_jpeg_chroma_despill_cleans_purple_outline_ringing(tmp_path: Path) -> None:
    """Verify automatic chroma despill neutralizes JPEG purple ringing on outlines next to #FF00FF."""
    raw = np.full((32, 32, 4), (255, 0, 255, 255), dtype=np.uint8)
    # Dark-purple JPEG ringing ring around dark outline (#600860)
    raw[6:26, 6:26] = (96, 8, 96, 255)
    # Interior green body
    raw[8:24, 8:24] = (80, 180, 60, 255)

    raw_p = tmp_path / "raw_ringing.png"
    out_p = tmp_path / "clean_despilled.png"
    Image.fromarray(raw, mode="RGBA").save(raw_p)

    res = run_script(
        STATIC_SCRIPT,
        [str(raw_p), "-o", str(out_p), "--size", "16", "--bg-mode", "global", "--bg-color", "#FF00FF"],
    )
    assert res.returncode == 0, res.stderr
    arr = np.asarray(Image.open(out_p))
    opaque_rgb = arr[:, :, :3][arr[:, :, 3] == 255].astype(np.int32)
    assert len(opaque_rgb) > 0
    # No purple/magenta spill should survive (min(R, B) - G must stay small)
    max_spill = int(np.max(np.minimum(opaque_rgb[:, 0], opaque_rgb[:, 2]) - opaque_rgb[:, 1]))
    assert max_spill <= 15, f"Magenta JPEG spill survived: {max_spill}"


def test_tileset_salient_downsample_preserves_thin_veins_and_crop_box(tmp_path: Path) -> None:
    """Salient mode preserves thin neon veins and --crop-box extracts a single 2x2 tile quadrant."""
    raw = np.full((128, 128, 4), (40, 40, 36, 255), dtype=np.uint8)
    # Draw thin bright toxic green crack inside top-left 64x64 quadrant (~20% of cell pixels)
    raw[10:54, 28:32] = (100, 220, 40, 255)

    raw_p = tmp_path / "raw_salient.png"
    out_p = tmp_path / "env_salient_tile.png"
    Image.fromarray(raw, mode="RGBA").save(raw_p)

    res = run_script(
        TILESET_SCRIPT,
        [
            "tile",
            str(raw_p),
            "-o",
            str(out_p),
            "--crop-box",
            "0,0,0.5,0.5",
            "--tile-size",
            "16",
            "--opaque",
            "--downsample",
            "salient",
            "--max-colors",
            "8",
        ],
    )
    assert res.returncode == 0, res.stderr
    arr = np.asarray(Image.open(out_p))
    # Bright green vein pixels must survive 64x64 -> 16x16 downsampling!
    green_pixels = int(np.sum((arr[:, :, 1] > 180) & (arr[:, :, 0] < 130)))
    assert green_pixels >= 6, f"Expected salient green vein to survive, got {green_pixels} px"

    # Also verify positional + --recursive CLI syntax on validate_pixel_assets.py
    qa = run_script(QA_SCRIPT, [str(out_p), "--recursive"])
    assert qa.returncode == 0, qa.stdout + qa.stderr
