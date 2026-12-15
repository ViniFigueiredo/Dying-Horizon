# /// script
# requires-python = ">=3.10"
# dependencies = [
#   "pillow>=10.0.0",
#   "numpy>=1.26.0",
# ]
# ///
"""
Process raw Nano Banana terrain images into crisp, seamless 8-bit tiles and
16-tile transition tilesets for Dying Horizon (Unity 6 Tilemap / RuleTile).

Subcommands:
  tile            Process a single seamless ground/water tile (16x16 default) + 3x3 preview
  slice           Slice a raw grid sheet into N x M tiles (e.g. animated water frames)
  transitions     Generate a 16-tile 4-bit cardinal or 2-corner Wang transition tileset
                  from two base tiles (--base-a, --base-b) with Unity RuleTile metadata
  check-seamless  Measure wrap-around seam continuity on an existing tile + 3x3 preview
"""

from __future__ import annotations

import argparse
from collections import Counter
import json
from pathlib import Path
import sys
from typing import Any

import numpy as np
from PIL import Image

DEFAULT_PALETTE_PATH = (
    Path(__file__).resolve().parents[2]
    / "pixel-static-sprite"
    / "references"
    / "dying_horizon_palette.json"
)


def parse_hex_color(value: str) -> tuple[int, int, int]:
    cleaned = value.strip().lstrip("#")
    if len(cleaned) != 6:
        raise ValueError(f"Invalid hex color '{value}'. Expected #RRGGBB.")
    return (int(cleaned[0:2], 16), int(cleaned[2:4], 16), int(cleaned[4:6], 16))


def rgb_to_hex(rgb: tuple[int, int, int]) -> str:
    return f"#{int(rgb[0]):02X}{int(rgb[1]):02X}{int(rgb[2]):02X}"


def load_palette(palette_arg: str, preset: str | None = None) -> np.ndarray:
    if palette_arg.lower() in {"dying-horizon", "dying_horizon", "default"}:
        palette_path = DEFAULT_PALETTE_PATH
    else:
        palette_path = Path(palette_arg)
    if not palette_path.is_file():
        raise FileNotFoundError(f"Palette file not found: {palette_path}")

    data = json.loads(palette_path.read_text(encoding="utf-8"))
    if isinstance(data, list):
        hex_list = [str(c) for c in data]
    elif isinstance(data, dict):
        if preset:
            presets = data.get("presets", {})
            if preset not in presets:
                raise ValueError(
                    f"Palette preset '{preset}' not found. Available: {', '.join(sorted(presets))}"
                )
            hex_list = [str(c) for c in presets[preset]]
        elif "presets" in data and "master" in data["presets"]:
            hex_list = [str(c) for c in data["presets"]["master"]]
        elif "colors" in data:
            hex_list = [str(e["hex"] if isinstance(e, dict) else e) for e in data["colors"]]
        else:
            raise ValueError(f"Unrecognized palette JSON schema in {palette_path}")
    else:
        raise ValueError(f"Invalid palette JSON structure in {palette_path}")
    return np.array([parse_hex_color(h) for h in hex_list], dtype=np.uint8)


def binarize_alpha(rgba: np.ndarray, threshold: int = 128, force_opaque: bool = False) -> np.ndarray:
    out = rgba.copy()
    if force_opaque:
        out[:, :, 3] = 255
        return out
    opaque = out[:, :, 3] >= threshold
    out[opaque, 3] = 255
    out[~opaque] = (0, 0, 0, 0)
    return out


def _cell_color(
    opaque_rgb: np.ndarray,
    method: str,
    global_bg_rgb: np.ndarray | None = None,
) -> tuple[int, int, int]:
    if method == "median":
        med = np.median(opaque_rgb, axis=0)
        return (int(round(med[0])), int(round(med[1])), int(round(med[2])))
    if method == "salient" and global_bg_rgb is not None:
        # Preserve thin high-contrast features (cracks, neon radiation veins, steel grate bars, rust)
        # that occupy 14%+ of a source cell and would otherwise be erased by majority mode.
        dists = np.linalg.norm(opaque_rgb.astype(np.float32) - global_bg_rgb[None, :], axis=1)
        salient_mask = dists >= 28.0
        if float(np.mean(salient_mask)) >= 0.14:
            opaque_rgb = opaque_rgb[salient_mask]
    binned = (opaque_rgb // 8) * 8
    best_bin, _ = Counter(map(tuple, binned.tolist())).most_common(1)[0]
    med = np.median(opaque_rgb[np.all(binned == best_bin, axis=1)], axis=0)
    return (int(round(med[0])), int(round(med[1])), int(round(med[2])))


def apply_crop_box(rgba: np.ndarray, crop_box: str | None) -> np.ndarray:
    if not crop_box:
        return rgba
    parts = [float(p.strip()) for p in crop_box.split(",")]
    if len(parts) != 4:
        raise ValueError(f"Invalid --crop-box '{crop_box}'. Expected 'x0,y0,x1,y1' in 0..1.")
    x0f, y0f, x1f, y1f = parts
    h, w, _ = rgba.shape
    x0 = max(0, min(w - 1, int(round(x0f * w))))
    y0 = max(0, min(h - 1, int(round(y0f * h))))
    x1 = max(x0 + 1, min(w, int(round(x1f * w))))
    y1 = max(y0 + 1, min(h, int(round(y1f * h))))
    return rgba[y0:y1, x0:x1].copy()


def downsample_tile(
    rgba: np.ndarray,
    tile_w: int,
    tile_h: int,
    method: str = "mode",
    force_opaque: bool = False,
) -> np.ndarray:
    src_h, src_w, _ = rgba.shape
    if src_w == tile_w and src_h == tile_h:
        return binarize_alpha(rgba, force_opaque=force_opaque)

    if method == "nearest":
        ys = np.clip(((np.arange(tile_h) + 0.5) * src_h / tile_h).astype(int), 0, src_h - 1)
        xs = np.clip(((np.arange(tile_w) + 0.5) * src_w / tile_w).astype(int), 0, src_w - 1)
        return binarize_alpha(rgba[np.ix_(ys, xs)], force_opaque=force_opaque)

    global_bg_rgb: np.ndarray | None = None
    if method == "salient":
        flat = rgba[:, :, :3].reshape(-1, 3)
        binned = (flat // 12) * 12
        dom_bin, _ = Counter(map(tuple, binned.tolist())).most_common(1)[0]
        global_bg_rgb = np.median(flat[np.all(binned == dom_bin, axis=1)], axis=0).astype(np.float32)

    out = np.zeros((tile_h, tile_w, 4), dtype=np.uint8)
    for dy in range(tile_h):
        y0 = int(np.floor(dy * src_h / tile_h))
        y1 = min(src_h, max(y0 + 1, int(np.ceil((dy + 1) * src_h / tile_h))))
        for dx in range(tile_w):
            x0 = int(np.floor(dx * src_w / tile_w))
            x1 = min(src_w, max(x0 + 1, int(np.ceil((dx + 1) * src_w / tile_w))))
            cell = rgba[y0:y1, x0:x1]
            if force_opaque:
                r, g, b = _cell_color(cell[:, :, :3].reshape(-1, 3), method, global_bg_rgb)
                out[dy, dx] = (r, g, b, 255)
            else:
                opaque = cell[:, :, 3] >= 128
                if float(np.mean(opaque)) >= 0.45:
                    r, g, b = _cell_color(cell[:, :, :3][opaque], method, global_bg_rgb)
                    out[dy, dx] = (r, g, b, 255)
    return out


def make_tile_seamless(rgba: np.ndarray, seed: int = 2026) -> np.ndarray:
    """
    Eliminate wrap-around edge seams via toroidal half-shift + deterministic
    pixel-art diamond selection (keeps crisp discrete pixels, zero mushy blur).
    """
    h, w, _ = rgba.shape
    shifted = np.roll(np.roll(rgba, shift=h // 2, axis=0), shift=w // 2, axis=1)
    rng = np.random.default_rng(seed)

    yy, xx = np.mgrid[0:h, 0:w]
    # Distance to nearest border normalized 0 (on border) .. 1 (at center)
    dx = np.minimum(xx, (w - 1) - xx) / max(1.0, (w - 1) / 2.0)
    dy = np.minimum(yy, (h - 1) - yy) / max(1.0, (h - 1) / 2.0)
    center_weight = np.minimum(dx, dy)  # 0 at outer border, 1 at center

    # Shifted copy has its original center right on our outer borders!
    # Pick shifted pixel near borders, original pixel near center, with jagged pixel dithering
    jitter = rng.uniform(-0.18, 0.18, size=(h, w))
    use_original = (center_weight + jitter) >= 0.38
    # Guarantee border ring comes from the seamless interior of `shifted`
    use_original[0, :] = False
    use_original[-1, :] = False
    use_original[:, 0] = False
    use_original[:, -1] = False

    out = np.where(use_original[:, :, None], rgba, shifted)
    return out.astype(np.uint8)


def measure_seamlessness(rgba: np.ndarray) -> dict[str, Any]:
    """Compute wrap-around RGB edge discontinuity across left-right and top-bottom borders."""
    rgb = rgba[:, :, :3].astype(np.float32)
    h, w, _ = rgb.shape

    lr_diff = np.linalg.norm(rgb[:, 0, :] - rgb[:, w - 1, :], axis=1)
    tb_diff = np.linalg.norm(rgb[0, :, :] - rgb[h - 1, :, :], axis=1)

    # Compare against average interior adjacent pixel step so high-contrast pixel textures
    # aren't unfairly penalized compared to flat fills.
    interior_h = np.linalg.norm(rgb[:, 1:, :] - rgb[:, :-1, :], axis=2)
    interior_v = np.linalg.norm(rgb[1:, :, :] - rgb[:-1, :, :], axis=2)
    baseline = float(max(1.0, (np.mean(interior_h) + np.mean(interior_v)) / 2.0))

    lr_mean = float(np.mean(lr_diff))
    tb_mean = float(np.mean(tb_diff))
    mean_edge = (lr_mean + tb_mean) / 2.0
    seam_ratio = mean_edge / baseline

    # Score 0..100 (100 = indistinguishable from interior texture)
    score = max(0.0, min(100.0, 100.0 - max(0.0, seam_ratio - 1.0) * 35.0 - max(0.0, mean_edge - 40.0) * 0.4))
    is_seamless = mean_edge <= max(45.0, baseline * 1.75)

    return {
        "horizontal_edge_delta": round(lr_mean, 2),
        "vertical_edge_delta": round(tb_mean, 2),
        "interior_neighbor_delta": round(baseline, 2),
        "seam_ratio": round(seam_ratio, 2),
        "seamless_score": round(score, 1),
        "is_seamless": bool(is_seamless),
    }


def quantize_tiles_shared(
    tiles: list[np.ndarray],
    max_colors: int = 16,
    palette_rgb: np.ndarray | None = None,
    force_opaque: bool = False,
) -> tuple[list[np.ndarray], np.ndarray]:
    """Quantize a list of tiles onto ONE shared retro palette."""
    cleaned = [binarize_alpha(t, force_opaque=force_opaque) for t in tiles]
    all_op = [t[:, :, :3][t[:, :, 3] == 255] for t in cleaned if np.any(t[:, :, 3] == 255)]
    if not all_op:
        return cleaned, np.empty((0, 3), dtype=np.uint8)

    pooled = np.concatenate(all_op, axis=0)
    if palette_rgb is not None:
        shared_pal = palette_rgb
    elif max_colors > 0:
        uniq = np.unique(pooled, axis=0)
        if len(uniq) <= max_colors:
            shared_pal = uniq
        else:
            # Quantize on unique colors (with mild frequency sqrt-weighting via FASTOCTREE/MAXCOVERAGE)
            # so vibrant accent pixels (toxic green cracks, rust) are never starved by flat background noise.
            strip = Image.fromarray(uniq.reshape(1, -1, 3), mode="RGB")
            q = strip.quantize(colors=max_colors, method=Image.Quantize.MAXCOVERAGE, dither=Image.Dither.NONE)
            pal_flat = q.getpalette()[: max_colors * 3]
            shared_pal = np.unique(np.array(pal_flat, dtype=np.uint8).reshape(-1, 3), axis=0)
    else:
        return cleaned, np.unique(pooled, axis=0)

    weights = np.array([0.299, 0.587, 0.114], dtype=np.float32)
    pal_f = shared_pal.astype(np.float32)
    remapped: list[np.ndarray] = []
    for tile in cleaned:
        out = tile.copy()
        op = out[:, :, 3] == 255
        if np.any(op):
            px = out[:, :, :3][op].astype(np.float32)
            diff = px[:, None, :] - pal_f[None, :, :]
            idx = np.argmin(np.sum((diff * diff) * weights[None, None, :], axis=2), axis=1)
            out[:, :, :3][op] = shared_pal[idx]
        remapped.append(out)

    used = np.unique(
        np.concatenate([t[:, :, :3][t[:, :, 3] == 255] for t in remapped if np.any(t[:, :, 3] == 255)], axis=0),
        axis=0,
    )
    return remapped, used


def save_3x3_preview(tile: np.ndarray, preview_path: Path, scale: int = 4) -> None:
    tiled = np.tile(tile, (3, 3, 1))
    im = Image.fromarray(tiled, mode="RGBA")
    if scale > 1:
        im = im.resize((tiled.shape[1] * scale, tiled.shape[0] * scale), resample=Image.Resampling.NEAREST)
    preview_path.parent.mkdir(parents=True, exist_ok=True)
    im.save(preview_path, format="PNG")


def _periodic_1d_roughness(length: int, amplitude: int, rng: np.random.Generator) -> np.ndarray:
    """Deterministic 1D pixel roughness profile that wraps cleanly at endpoints 0 and length-1."""
    if amplitude <= 0:
        return np.zeros(length, dtype=np.int32)
    vals = rng.integers(-amplitude, amplitude + 1, size=length)
    # Pin endpoints equal so adjacent tiles align at the exact pixel corner
    edge_val = 0
    vals[0] = edge_val
    vals[-1] = edge_val
    # Mild 3-tap smoothing so edge feels organic pixel-art rather than random static
    out = np.zeros(length, dtype=np.int32)
    for i in range(length):
        out[i] = int(round((vals[(i - 1) % length] + 2 * vals[i] + vals[(i + 1) % length]) / 4.0))
    out[0] = 0
    out[-1] = 0
    return out


def _apply_rim_shade(
    tile: np.ndarray,
    mask_b: np.ndarray,
    rim_rgb: tuple[int, int, int] | None,
) -> np.ndarray:
    if rim_rgb is None:
        return tile
    out = tile.copy()
    adj_a = np.zeros_like(mask_b)
    not_b = ~mask_b
    adj_a[1:, :] |= not_b[:-1, :]
    adj_a[:-1, :] |= not_b[1:, :]
    adj_a[:, 1:] |= not_b[:, :-1]
    adj_a[:, :-1] |= not_b[:, 1:]
    rim = mask_b & adj_a
    out[rim] = (rim_rgb[0], rim_rgb[1], rim_rgb[2], 255)
    return out


def generate_cardinal16_transitions(
    base_a: np.ndarray,
    base_b: np.ndarray,
    border_width: int = 4,
    roughness: int = 2,
    seed: int = 2026,
    rim_rgb: tuple[int, int, int] | None = None,
) -> tuple[list[np.ndarray], list[dict[str, Any]]]:
    """
    Generate 16 seamless 4-bit cardinal bitmask tiles (N=1, E=2, S=4, W=8).
    Bit=1 means neighbor is ALSO terrain B (This); Bit=0 exposes terrain A (NotThis).
    """
    h, w, _ = base_b.shape
    rng = np.random.default_rng(seed)
    rough_n = _periodic_1d_roughness(w, roughness, rng)
    rough_s = _periodic_1d_roughness(w, roughness, rng)
    rough_w = _periodic_1d_roughness(h, roughness, rng)
    rough_e = _periodic_1d_roughness(h, roughness, rng)

    tiles: list[np.ndarray] = []
    rules: list[dict[str, Any]] = []

    for mask in range(16):
        has_n = bool(mask & 1)
        has_e = bool(mask & 2)
        has_s = bool(mask & 4)
        has_w = bool(mask & 8)

        is_b = np.ones((h, w), dtype=bool)
        for y in range(h):
            for x in range(w):
                if not has_n and y < max(1, border_width + int(rough_n[x])):
                    is_b[y, x] = False
                if not has_s and (h - 1 - y) < max(1, border_width + int(rough_s[x])):
                    is_b[y, x] = False
                if not has_w and x < max(1, border_width + int(rough_w[y])):
                    is_b[y, x] = False
                if not has_e and (w - 1 - x) < max(1, border_width + int(rough_e[y])):
                    is_b[y, x] = False

                # Round outer corners slightly when two orthogonal sides are exposed
                corner_r = max(1, border_width + 1)
                if not has_n and not has_w and (x + y) < corner_r + 2:
                    is_b[y, x] = False
                if not has_n and not has_e and ((w - 1 - x) + y) < corner_r + 2:
                    is_b[y, x] = False
                if not has_s and not has_w and (x + (h - 1 - y)) < corner_r + 2:
                    is_b[y, x] = False
                if not has_s and not has_e and ((w - 1 - x) + (h - 1 - y)) < corner_r + 2:
                    is_b[y, x] = False

        tile = np.where(is_b[:, :, None], base_b, base_a).astype(np.uint8)
        tile = _apply_rim_shade(tile, is_b, rim_rgb)
        tiles.append(tile)

        # Unity RuleTile 3x3 text grid ('.' = This, '!' = NotThis, 'X' = Don't Care, '*' = Self)
        n_sym = "." if has_n else "!"
        e_sym = "." if has_e else "!"
        s_sym = "." if has_s else "!"
        w_sym = "." if has_w else "!"
        rules.append(
            {
                "index": mask,
                "bitmask": mask,
                "bitmask_binary": f"{mask:04b}",
                "cardinal_neighbors": {
                    "N": "This" if has_n else "NotThis",
                    "E": "This" if has_e else "NotThis",
                    "S": "This" if has_s else "NotThis",
                    "W": "This" if has_w else "NotThis",
                },
                "ruletile_3x3": [
                    f"X{n_sym}X",
                    f"{w_sym}*{e_sym}",
                    f"X{s_sym}X",
                ],
            }
        )

    return tiles, rules


def generate_wang_corner16_transitions(
    base_a: np.ndarray,
    base_b: np.ndarray,
    roughness: int = 2,
    seed: int = 2026,
    rim_rgb: tuple[int, int, int] | None = None,
) -> tuple[list[np.ndarray], list[dict[str, Any]]]:
    """
    Generate 16 seamless 2-corner Wang tiles (NW=1, NE=2, SE=4, SW=8).
    Guarantees exact pixel alignment along every shared edge across all 16 tiles.
    """
    h, w, _ = base_b.shape
    rng = np.random.default_rng(seed)
    noise_amp = min(0.24, roughness * 0.08)

    # Tile-periodic 2D noise field so opposite edges have identical perturbation
    noise = rng.uniform(-noise_amp, noise_amp, size=(h, w)).astype(np.float32)
    noise[-1, :] = noise[0, :]
    noise[:, -1] = noise[:, 0]
    # Keep corners unperturbed so corner ownership is unambiguous
    noise[0, 0] = noise[0, -1] = noise[-1, 0] = noise[-1, -1] = 0.0

    yy, xx = np.mgrid[0:h, 0:w]
    u = xx / max(1.0, float(w - 1))
    v = yy / max(1.0, float(h - 1))

    tiles: list[np.ndarray] = []
    rules: list[dict[str, Any]] = []

    for mask in range(16):
        nw = 1.0 if (mask & 1) else 0.0
        ne = 1.0 if (mask & 2) else 0.0
        se = 1.0 if (mask & 4) else 0.0
        sw = 1.0 if (mask & 8) else 0.0

        if mask == 0:
            is_b = np.zeros((h, w), dtype=bool)
        elif mask == 15:
            is_b = np.ones((h, w), dtype=bool)
        else:
            field = (
                (1.0 - u) * (1.0 - v) * nw
                + u * (1.0 - v) * ne
                + (1.0 - u) * v * sw
                + u * v * se
            )
            is_b = (field + noise) >= 0.5

        tile = np.where(is_b[:, :, None], base_b, base_a).astype(np.uint8)
        tile = _apply_rim_shade(tile, is_b, rim_rgb)
        tiles.append(tile)
        rules.append(
            {
                "index": mask,
                "bitmask": mask,
                "bitmask_binary": f"{mask:04b}",
                "wang_corners": {
                    "NW": "B" if (mask & 1) else "A",
                    "NE": "B" if (mask & 2) else "A",
                    "SE": "B" if (mask & 4) else "A",
                    "SW": "B" if (mask & 8) else "A",
                },
            }
        )

    return tiles, rules


def render_transition_preview_map(
    tiles: list[np.ndarray],
    layout: str,
    preview_path: Path,
    scale: int = 4,
) -> None:
    """Render an 8x8 autotiled demo map showing islands, peninsulas, and corridors."""
    th, tw, _ = tiles[0].shape
    grid_b = np.array(
        [
            [0, 0, 0, 0, 0, 0, 0, 0],
            [0, 1, 1, 1, 0, 1, 0, 0],
            [0, 1, 1, 1, 1, 1, 1, 0],
            [0, 1, 1, 0, 0, 1, 1, 0],
            [0, 0, 1, 0, 1, 1, 0, 0],
            [0, 1, 1, 1, 1, 0, 0, 0],
            [0, 0, 1, 1, 0, 0, 1, 0],
            [0, 0, 0, 0, 0, 0, 0, 0],
        ],
        dtype=np.int32,
    )
    mh, mw = grid_b.shape
    canvas = np.zeros((mh * th, mw * tw, 4), dtype=np.uint8)

    if layout == "cardinal16":
        for r in range(mh):
            for c in range(mw):
                if grid_b[r, c] == 0:
                    # Background uses pure A (we approximate via tile 0's outer border or tile 0)
                    # Actually for cardinal16, tile 0 has A around edges; fill with tile 0 corner color or mask=0
                    t = tiles[0]
                else:
                    n = 1 if (r > 0 and grid_b[r - 1, c] == 1) else 0
                    e = 2 if (c + 1 < mw and grid_b[r, c + 1] == 1) else 0
                    s = 4 if (r + 1 < mh and grid_b[r + 1, c] == 1) else 0
                    w = 8 if (c > 0 and grid_b[r, c - 1] == 1) else 0
                    t = tiles[n | e | s | w]
                canvas[r * th : (r + 1) * th, c * tw : (c + 1) * tw] = t
    else:
        # Dual-grid vertex sampling for wang-corner16 (7x7 tiles from 8x8 vertices)
        canvas = np.zeros(((mh - 1) * th, (mw - 1) * tw, 4), dtype=np.uint8)
        for r in range(mh - 1):
            for c in range(mw - 1):
                nw = 1 if grid_b[r, c] else 0
                ne = 2 if grid_b[r, c + 1] else 0
                se = 4 if grid_b[r + 1, c + 1] else 0
                sw = 8 if grid_b[r + 1, c] else 0
                t = tiles[nw | ne | se | sw]
                canvas[r * th : (r + 1) * th, c * tw : (c + 1) * tw] = t

    im = Image.fromarray(canvas, mode="RGBA")
    if scale > 1:
        im = im.resize((canvas.shape[1] * scale, canvas.shape[0] * scale), resample=Image.Resampling.NEAREST)
    preview_path.parent.mkdir(parents=True, exist_ok=True)
    im.save(preview_path, format="PNG")


def pack_tiles_grid(tiles: list[np.ndarray], cols: int) -> tuple[np.ndarray, int, int]:
    th, tw, _ = tiles[0].shape
    n = len(tiles)
    rows = (n + cols - 1) // cols
    sheet = np.zeros((rows * th, cols * tw, 4), dtype=np.uint8)
    for idx, t in enumerate(tiles):
        r = idx // cols
        c = idx % cols
        sheet[r * th : (r + 1) * th, c * tw : (c + 1) * tw] = t
    return sheet, cols, rows


def cmd_tile(args: argparse.Namespace) -> dict[str, Any]:
    raw = np.asarray(Image.open(args.input).convert("RGBA"), dtype=np.uint8)
    raw = apply_crop_box(raw, args.crop_box)
    tile = downsample_tile(raw, args.tile_size, args.tile_size, method=args.downsample, force_opaque=args.opaque)
    if args.make_seamless:
        tile = make_tile_seamless(tile, seed=args.seed)

    palette_rgb = load_palette(args.palette, args.palette_preset) if args.palette else None
    tiles_q, used_pal = quantize_tiles_shared([tile], max_colors=args.max_colors, palette_rgb=palette_rgb, force_opaque=args.opaque)
    tile = tiles_q[0]

    args.output.parent.mkdir(parents=True, exist_ok=True)
    Image.fromarray(tile, mode="RGBA").save(args.output, format="PNG")

    if args.preview_3x3:
        save_3x3_preview(tile, args.preview_3x3, scale=args.preview_scale)

    seam = measure_seamlessness(tile)
    meta = {
        "mode": "tile",
        "input": str(args.input),
        "output": str(args.output),
        "tile_size": args.tile_size,
        "unique_colors": int(len(used_pal)),
        "palette_hex": [rgb_to_hex(tuple(c.tolist())) for c in used_pal],
        "seamless_check": seam,
        "preview_3x3": str(args.preview_3x3) if args.preview_3x3 else None,
        "unity_import_settings": {
            "textureType": "Sprite (2D and UI)",
            "spriteMode": "Single",
            "filterMode": "Point (no filter)",
            "textureCompression": "Uncompressed",
            "generateMipMaps": False,
            "spritePixelsToUnits": args.tile_size,
        },
    }
    return meta


def cmd_slice(args: argparse.Namespace) -> dict[str, Any]:
    raw = np.asarray(Image.open(args.input).convert("RGBA"), dtype=np.uint8)
    h, w, _ = raw.shape
    tiles: list[np.ndarray] = []
    for r in range(args.rows):
        y0 = int(round(r * h / args.rows))
        y1 = int(round((r + 1) * h / args.rows))
        for c in range(args.cols):
            x0 = int(round(c * w / args.cols))
            x1 = int(round((c + 1) * w / args.cols))
            cell = raw[y0:y1, x0:x1]
            t = downsample_tile(cell, args.tile_size, args.tile_size, method=args.downsample, force_opaque=args.opaque)
            tiles.append(t)

    palette_rgb = load_palette(args.palette, args.palette_preset) if args.palette else None
    tiles_q, used_pal = quantize_tiles_shared(tiles, max_colors=args.max_colors, palette_rgb=palette_rgb, force_opaque=args.opaque)

    out_cols = args.out_cols or args.cols
    sheet, f_cols, f_rows = pack_tiles_grid(tiles_q, out_cols)
    sheet_h, sheet_w, _ = sheet.shape
    args.output.parent.mkdir(parents=True, exist_ok=True)
    Image.fromarray(sheet, mode="RGBA").save(args.output, format="PNG")

    if args.export_tiles:
        args.export_tiles.mkdir(parents=True, exist_ok=True)

    prefix = args.tile_prefix or args.output.stem
    tile_entries: list[dict[str, Any]] = []
    for idx, t in enumerate(tiles_q):
        r = idx // f_cols
        c = idx % f_cols
        px = c * args.tile_size
        py_top = r * args.tile_size
        py_unity = sheet_h - py_top - args.tile_size
        exported = None
        if args.export_tiles:
            ep = args.export_tiles / f"{prefix}_{idx}.png"
            Image.fromarray(t, mode="RGBA").save(ep, format="PNG")
            exported = str(ep)
        tile_entries.append(
            {
                "index": idx,
                "name": f"{prefix}_{idx}",
                "col": c,
                "row": r,
                "pil_rect": {"x": px, "y": py_top, "width": args.tile_size, "height": args.tile_size},
                "unity_rect": {"x": px, "y": py_unity, "width": args.tile_size, "height": args.tile_size},
                "exported_file": exported,
            }
        )

    if args.preview_3x3 and tiles_q:
        save_3x3_preview(tiles_q[0], args.preview_3x3, scale=args.preview_scale)

    return {
        "mode": "slice",
        "input": str(args.input),
        "output": str(args.output),
        "sheet_dimensions": {"width": sheet_w, "height": sheet_h},
        "tile_size": args.tile_size,
        "tile_count": len(tiles_q),
        "layout": {"cols": f_cols, "rows": f_rows},
        "unique_colors": int(len(used_pal)),
        "palette_hex": [rgb_to_hex(tuple(c.tolist())) for c in used_pal],
        "unity_import_settings": {
            "textureType": "Sprite (2D and UI)",
            "spriteMode": "Multiple",
            "filterMode": "Point (no filter)",
            "textureCompression": "Uncompressed",
            "generateMipMaps": False,
            "spritePixelsToUnits": args.tile_size,
        },
        "tiles": tile_entries,
    }


def cmd_transitions(args: argparse.Namespace) -> dict[str, Any]:
    raw_a = np.asarray(Image.open(args.base_a).convert("RGBA"), dtype=np.uint8)
    raw_b = np.asarray(Image.open(args.base_b).convert("RGBA"), dtype=np.uint8)
    tile_a = downsample_tile(raw_a, args.tile_size, args.tile_size, method=args.downsample, force_opaque=True)
    tile_b = downsample_tile(raw_b, args.tile_size, args.tile_size, method=args.downsample, force_opaque=True)

    rim_rgb = parse_hex_color(args.edge_rim_color) if args.edge_rim_color else None
    if args.layout == "cardinal16":
        tiles, rules = generate_cardinal16_transitions(
            tile_a,
            tile_b,
            border_width=args.border_width,
            roughness=args.edge_roughness,
            seed=args.seed,
            rim_rgb=rim_rgb,
        )
    else:
        tiles, rules = generate_wang_corner16_transitions(
            tile_a,
            tile_b,
            roughness=args.edge_roughness,
            seed=args.seed,
            rim_rgb=rim_rgb,
        )

    palette_rgb = load_palette(args.palette, args.palette_preset) if args.palette else None
    tiles_q, used_pal = quantize_tiles_shared(tiles, max_colors=args.max_colors, palette_rgb=palette_rgb, force_opaque=True)

    sheet, f_cols, f_rows = pack_tiles_grid(tiles_q, cols=4)
    sheet_h, sheet_w, _ = sheet.shape
    args.output.parent.mkdir(parents=True, exist_ok=True)
    Image.fromarray(sheet, mode="RGBA").save(args.output, format="PNG")

    if args.preview_map:
        render_transition_preview_map(tiles_q, args.layout, args.preview_map, scale=args.preview_scale)

    prefix = args.tile_prefix or args.output.stem
    for idx, rule in enumerate(rules):
        r = idx // f_cols
        c = idx % f_cols
        px = c * args.tile_size
        py_top = r * args.tile_size
        py_unity = sheet_h - py_top - args.tile_size
        rule["name"] = f"{prefix}_{idx}"
        rule["col"] = c
        rule["row"] = r
        rule["pil_rect"] = {"x": px, "y": py_top, "width": args.tile_size, "height": args.tile_size}
        rule["unity_rect"] = {"x": px, "y": py_unity, "width": args.tile_size, "height": args.tile_size}

    return {
        "mode": "transitions",
        "layout_type": args.layout,
        "base_a": str(args.base_a),
        "base_b": str(args.base_b),
        "output": str(args.output),
        "sheet_dimensions": {"width": sheet_w, "height": sheet_h},
        "tile_size": args.tile_size,
        "tile_count": 16,
        "layout": {"cols": f_cols, "rows": f_rows},
        "seed": args.seed,
        "unique_colors": int(len(used_pal)),
        "palette_hex": [rgb_to_hex(tuple(c.tolist())) for c in used_pal],
        "preview_map": str(args.preview_map) if args.preview_map else None,
        "unity_import_settings": {
            "textureType": "Sprite (2D and UI)",
            "spriteMode": "Multiple",
            "filterMode": "Point (no filter)",
            "textureCompression": "Uncompressed",
            "generateMipMaps": False,
            "spritePixelsToUnits": args.tile_size,
        },
        "tiles": rules,
    }


def cmd_check_seamless(args: argparse.Namespace) -> dict[str, Any]:
    tile = np.asarray(Image.open(args.input).convert("RGBA"), dtype=np.uint8)
    seam = measure_seamlessness(tile)
    if args.preview_3x3:
        save_3x3_preview(tile, args.preview_3x3, scale=args.preview_scale)
    return {
        "mode": "check-seamless",
        "input": str(args.input),
        "dimensions": {"width": int(tile.shape[1]), "height": int(tile.shape[0])},
        "seamless_check": seam,
        "preview_3x3": str(args.preview_3x3) if args.preview_3x3 else None,
    }


def add_common_palette_args(p: argparse.ArgumentParser) -> None:
    p.add_argument("--tile-size", type=int, default=16, help="Native square tile size in px (default: 16).")
    p.add_argument("--downsample", choices=["mode", "median", "nearest", "salient"], default="mode")
    p.add_argument("--max-colors", type=int, default=16, help="Shared palette max colors (default: 16).")
    p.add_argument("--palette", default=None, help="Palette JSON path or 'dying-horizon'.")
    p.add_argument("--palette-preset", default=None, help="Preset name inside palette JSON (e.g. coastal_terrain).")
    p.add_argument("--preview-scale", type=int, default=4, help="Nearest-neighbor upscale factor for previews.")
    p.add_argument("--metadata", type=Path, default=None, help="Output JSON metadata path (default: <output>.tileset.json).")
    p.add_argument("--no-metadata", action="store_true", help="Do not write JSON metadata file.")


def build_parser() -> argparse.ArgumentParser:
    p = argparse.ArgumentParser(
        description="Process 8-bit terrain tiles, tile sheets, and 16-tile RuleTile/Wang transitions for Dying Horizon."
    )
    sub = p.add_subparsers(dest="command", required=True)

    p_tile = sub.add_parser("tile", help="Process a single seamless ground/water tile.")
    p_tile.add_argument("input", type=Path, help="Input raw tile image.")
    p_tile.add_argument("-o", "--output", type=Path, required=True, help="Output tile PNG path.")
    p_tile.add_argument("--crop-box", default=None, help="Optional normalized crop 'x0,y0,x1,y1' (e.g. '0,0,0.5,0.5' for 1 panel of a 2x2 tile render).")
    p_tile.add_argument("--opaque", action="store_true", help="Force all pixels alpha=255 (recommended for ground tiles).")
    p_tile.add_argument("--make-seamless", action="store_true", help="Apply toroidal pixel-art seamless edge repair.")
    p_tile.add_argument("--seed", type=int, default=2026)
    p_tile.add_argument("--preview-3x3", type=Path, default=None, help="Optional 3x3 tiled preview PNG path.")
    add_common_palette_args(p_tile)

    p_slice = sub.add_parser("slice", help="Slice a raw grid image into clean native tiles.")
    p_slice.add_argument("input", type=Path, help="Input raw tile sheet image.")
    p_slice.add_argument("-o", "--output", type=Path, required=True, help="Output tileset PNG path.")
    p_slice.add_argument("--cols", type=int, required=True, help="Columns in input grid.")
    p_slice.add_argument("--rows", type=int, required=True, help="Rows in input grid.")
    p_slice.add_argument("--out-cols", type=int, default=None, help="Columns in output grid (default: --cols).")
    p_slice.add_argument("--opaque", action="store_true", help="Force all pixels alpha=255.")
    p_slice.add_argument("--export-tiles", type=Path, default=None, help="Optional dir to save individual tile PNGs.")
    p_slice.add_argument("--tile-prefix", default=None, help="Prefix for exported tile names.")
    p_slice.add_argument("--preview-3x3", type=Path, default=None, help="Optional 3x3 preview PNG of tile 0.")
    add_common_palette_args(p_slice)

    p_trans = sub.add_parser("transitions", help="Generate a 16-tile transition tileset from two base tiles.")
    p_trans.add_argument("--base-a", type=Path, required=True, help="Outer/background base tile (e.g. sand).")
    p_trans.add_argument("--base-b", type=Path, required=True, help="Inner/foreground base tile (e.g. grass).")
    p_trans.add_argument("-o", "--output", type=Path, required=True, help="Output 4x4 (64x64) tileset PNG path.")
    p_trans.add_argument(
        "--layout",
        choices=["cardinal16", "wang-corner16"],
        default="wang-corner16",
        help="cardinal16 (N/E/S/W RuleTile bitmask) or wang-corner16 (2-corner Wang, default).",
    )
    p_trans.add_argument("--border-width", type=int, default=4, help="Exposed border width in px for cardinal16 (default: 4).")
    p_trans.add_argument("--edge-roughness", type=int, default=2, help="Pixel-art organic edge jitter amplitude (default: 2).")
    p_trans.add_argument("--edge-rim-color", default=None, help="Optional hex color for 1px shoreline/edge accent.")
    p_trans.add_argument("--seed", type=int, default=2026)
    p_trans.add_argument("--tile-prefix", default=None)
    p_trans.add_argument("--preview-map", type=Path, default=None, help="Optional 8x8 autotiled demo preview PNG.")
    add_common_palette_args(p_trans)

    p_chk = sub.add_parser("check-seamless", help="Check an existing tile for wrap-around seams.")
    p_chk.add_argument("input", type=Path, help="Input tile PNG path.")
    p_chk.add_argument("--preview-3x3", type=Path, default=None, help="Optional 3x3 tiled preview PNG path.")
    p_chk.add_argument("--preview-scale", type=int, default=4)

    return p


def main(argv: list[str] | None = None) -> int:
    parser = build_parser()
    args = parser.parse_args(argv)

    if args.command == "tile":
        meta = cmd_tile(args)
    elif args.command == "slice":
        meta = cmd_slice(args)
    elif args.command == "transitions":
        meta = cmd_transitions(args)
    elif args.command == "check-seamless":
        meta = cmd_check_seamless(args)
    else:
        parser.error(f"Unknown command: {args.command}")

    if args.command != "check-seamless" and not args.no_metadata:
        meta_path = args.metadata or args.output.with_suffix(".tileset.json")
        meta_path.parent.mkdir(parents=True, exist_ok=True)
        meta_path.write_text(json.dumps(meta, indent=2), encoding="utf-8")

    print(json.dumps(meta, indent=2))
    return 0


if __name__ == "__main__":
    sys.exit(main())
