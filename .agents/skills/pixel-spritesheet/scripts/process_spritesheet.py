# /// script
# requires-python = ">=3.10"
# dependencies = [
#   "pillow>=10.0.0",
#   "numpy>=1.26.0",
# ]
# ///
"""
Process a raw generated multi-frame animation sheet (or folder of frame images)
into a game-ready 8-bit spritesheet for Dying Horizon (Unity 6 URP 2D).

Features:
  - Grid slicing (--cols, --rows) OR connected-component auto-detection (--auto-detect)
  - Border flood-fill chroma-key removal + defringe + strict 0/255 alpha binarization
  - Shared cross-frame uniform scaling + consistent bottom-center / center anchor alignment
    so characters never jitter or change scale across frames
  - Shared cross-frame palette quantization (auto N-color or Dying Horizon palette)
    preventing color flickering between animation frames
  - Outputs: uniform spritesheet PNG, optional individual frame PNGs, Unity-ready JSON
    manifest (including bottom-left unity_rect), and optional animated QA preview GIF.
"""

from __future__ import annotations

import argparse
from collections import Counter, deque
import json
import math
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

CATEGORY_PPU: dict[str, int] = {
    "character": 64,
    "enemy": 64,
    "weapon": 32,
    "structure": 32,
    "tree": 24,
    "vegetation": 24,
    "tile": 16,
    "item": 16,
    "projectile": 16,
    "shadow": 16,
    "prop": 16,
}

ANCHOR_TO_UNITY_PIVOT: dict[str, dict[str, float]] = {
    "bottom-center": {"x": 0.5, "y": 0.0},
    "center": {"x": 0.5, "y": 0.5},
    "top-center": {"x": 0.5, "y": 1.0},
}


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
            hex_list = [
                str(e["hex"] if isinstance(e, dict) else e) for e in data["colors"]
            ]
        else:
            raise ValueError(f"Unrecognized palette JSON schema in {palette_path}")
    else:
        raise ValueError(f"Invalid palette JSON structure in {palette_path}")

    return np.array([parse_hex_color(h) for h in hex_list], dtype=np.uint8)


def detect_border_color(rgba: np.ndarray) -> tuple[int, int, int] | None:
    h, w, _ = rgba.shape
    border = np.concatenate(
        [
            rgba[0, :, :],
            rgba[h - 1, :, :],
            rgba[1 : max(1, h - 1), 0, :],
            rgba[1 : max(1, h - 1), w - 1, :],
        ],
        axis=0,
    )
    if float(np.mean(border[:, 3] < 128)) > 0.65:
        return None
    opaque = border[border[:, 3] >= 128, :3]
    if len(opaque) == 0:
        return None
    buckets = (opaque // 4) * 4
    dominant, _ = Counter(map(tuple, buckets.tolist())).most_common(1)[0]
    med = np.median(opaque[np.all(buckets == dominant, axis=1)], axis=0)
    return (int(round(med[0])), int(round(med[1])), int(round(med[2])))


def remove_background(
    rgba: np.ndarray,
    mode: str = "flood",
    bg_color: str = "auto",
    tolerance: float = 48.0,
    defringe_passes: int = 1,
) -> tuple[np.ndarray, tuple[int, int, int] | None]:
    out = rgba.copy()
    if mode == "none":
        return out, None

    if bg_color.lower() == "auto":
        key_rgb = detect_border_color(out)
        if key_rgb is None:
            return out, None
    else:
        key_rgb = parse_hex_color(bg_color)

    rgb = out[:, :, :3].astype(np.float32)
    alpha = out[:, :, 3]
    dist = np.linalg.norm(rgb - np.array(key_rgb, dtype=np.float32), axis=2)

    h, w = alpha.shape
    bg_mask = np.zeros((h, w), dtype=bool)
    if mode == "global":
        bg_mask = (dist <= tolerance) | (alpha < 128)
    elif mode == "flood":
        eligible = (dist <= tolerance) | (alpha < 128)
        visited = np.zeros((h, w), dtype=bool)
        q: deque[tuple[int, int]] = deque()

        def try_push(y: int, x: int) -> None:
            if not visited[y, x] and eligible[y, x]:
                visited[y, x] = True
                bg_mask[y, x] = True
                q.append((y, x))

        for x in range(w):
            try_push(0, x)
            try_push(h - 1, x)
        for y in range(1, h - 1):
            try_push(y, 0)
            try_push(y, w - 1)

        while q:
            cy, cx = q.popleft()
            if cy > 0:
                try_push(cy - 1, cx)
            if cy + 1 < h:
                try_push(cy + 1, cx)
            if cx > 0:
                try_push(cy, cx - 1)
            if cx + 1 < w:
                try_push(cy, cx + 1)
    else:
        raise ValueError(f"Unsupported bg_mode: {mode}")

    defringe_tol = tolerance * 1.65
    for _ in range(max(0, defringe_passes)):
        adj = np.zeros_like(bg_mask)
        adj[1:, :] |= bg_mask[:-1, :]
        adj[:-1, :] |= bg_mask[1:, :]
        adj[:, 1:] |= bg_mask[:, :-1]
        adj[:, :-1] |= bg_mask[:, 1:]
        fringe = (~bg_mask) & adj & ((dist <= defringe_tol) | (alpha < 200))
        if not np.any(fringe):
            break
        bg_mask |= fringe

    out[bg_mask] = (0, 0, 0, 0)
    return out, key_rgb


def despill_chroma_edges(
    rgba: np.ndarray,
    key_rgb: tuple[int, int, int] | None,
    edge_radius: int = 2,
) -> np.ndarray:
    """
    Remove JPEG 4:2:0 chroma-subsampling halo (purple/pink bleed on outlines next to #FF00FF)
    without eroding crisp dark outlines.
    """
    if key_rgb is None:
        return rgba
    kr, kg, kb = key_rgb
    is_magenta_key = kr >= 180 and kb >= 180 and kg <= 80
    is_cyan_key = kg >= 180 and kb >= 180 and kr <= 80
    if not (is_magenta_key or is_cyan_key):
        return rgba

    out = rgba.copy()
    bg_mask = out[:, :, 3] < 128
    near_bg = bg_mask.copy()
    for _ in range(max(1, edge_radius)):
        nxt = near_bg.copy()
        nxt[1:, :] |= near_bg[:-1, :]
        nxt[:-1, :] |= near_bg[1:, :]
        nxt[:, 1:] |= near_bg[:, :-1]
        nxt[:, :-1] |= near_bg[:, 1:]
        near_bg = nxt

    edge_opaque = (~bg_mask) & near_bg
    if not np.any(edge_opaque):
        return out

    rgb = out[:, :, :3].astype(np.float32)
    r, g, b = rgb[:, :, 0], rgb[:, :, 1], rgb[:, :, 2]

    if is_magenta_key:
        spill = np.minimum(r, b) - g
        kill = edge_opaque & (spill > 75.0) & (((r + b) * 0.5) > 130.0)
        out[kill] = (0, 0, 0, 0)
        bleed = edge_opaque & (~kill) & (spill > 18.0)
        if np.any(bleed):
            out[:, :, 0][bleed] = np.clip(g[bleed] + 6.0, 0, 255).astype(np.uint8)
            out[:, :, 2][bleed] = np.clip(g[bleed] + 6.0, 0, 255).astype(np.uint8)
    elif is_cyan_key:
        spill = np.minimum(g, b) - r
        kill = edge_opaque & (spill > 75.0) & (((g + b) * 0.5) > 130.0)
        out[kill] = (0, 0, 0, 0)
        bleed = edge_opaque & (~kill) & (spill > 18.0)
        if np.any(bleed):
            out[:, :, 1][bleed] = np.clip(r[bleed] + 6.0, 0, 255).astype(np.uint8)
            out[:, :, 2][bleed] = np.clip(r[bleed] + 6.0, 0, 255).astype(np.uint8)

    return out


def binarize_alpha(rgba: np.ndarray, threshold: int = 128) -> np.ndarray:
    out = rgba.copy()
    opaque = out[:, :, 3] >= threshold
    out[opaque, 3] = 255
    out[~opaque] = (0, 0, 0, 0)
    return out


def opaque_bbox(rgba: np.ndarray) -> tuple[int, int, int, int] | None:
    """Return (x0, y0, x1_excl, y1_excl) of opaque pixels or None if empty."""
    ys, xs = np.where(rgba[:, :, 3] >= 128)
    if len(xs) == 0:
        return None
    return (int(xs.min()), int(ys.min()), int(xs.max()) + 1, int(ys.max()) + 1)


def _cell_color(opaque_rgb: np.ndarray, method: str) -> tuple[int, int, int]:
    if method == "median":
        med = np.median(opaque_rgb, axis=0)
        return (int(round(med[0])), int(round(med[1])), int(round(med[2])))
    binned = (opaque_rgb // 8) * 8
    best_bin, _ = Counter(map(tuple, binned.tolist())).most_common(1)[0]
    med = np.median(opaque_rgb[np.all(binned == best_bin, axis=1)], axis=0)
    return (int(round(med[0])), int(round(med[1])), int(round(med[2])))


def downsample_cell_grid(
    rgba: np.ndarray,
    dst_w: int,
    dst_h: int,
    method: str = "mode",
    cell_alpha_ratio: float = 0.45,
) -> np.ndarray:
    src_h, src_w, _ = rgba.shape
    if src_w == dst_w and src_h == dst_h:
        return rgba.copy()

    if method == "nearest":
        ys = np.clip(((np.arange(dst_h) + 0.5) * src_h / dst_h).astype(int), 0, src_h - 1)
        xs = np.clip(((np.arange(dst_w) + 0.5) * src_w / dst_w).astype(int), 0, src_w - 1)
        return rgba[np.ix_(ys, xs)].copy()

    out = np.zeros((dst_h, dst_w, 4), dtype=np.uint8)
    for dy in range(dst_h):
        y0 = int(np.floor(dy * src_h / dst_h))
        y1 = min(src_h, max(y0 + 1, int(np.ceil((dy + 1) * src_h / dst_h))))
        for dx in range(dst_w):
            x0 = int(np.floor(dx * src_w / dst_w))
            x1 = min(src_w, max(x0 + 1, int(np.ceil((dx + 1) * src_w / dst_w))))
            cell = rgba[y0:y1, x0:x1]
            opaque = cell[:, :, 3] >= 128
            if float(np.mean(opaque)) >= cell_alpha_ratio:
                r, g, b = _cell_color(cell[:, :, :3][opaque], method)
                out[dy, dx] = (r, g, b, 255)
    return out


def despeckle(rgba: np.ndarray, min_neighbors: int = 1) -> np.ndarray:
    out = rgba.copy()
    opaque = (out[:, :, 3] >= 128).astype(np.int32)
    padded = np.pad(opaque, 1, mode="constant", constant_values=0)
    neighbors = (
        padded[:-2, :-2]
        + padded[:-2, 1:-1]
        + padded[:-2, 2:]
        + padded[1:-1, :-2]
        + padded[1:-1, 2:]
        + padded[2:, :-2]
        + padded[2:, 1:-1]
        + padded[2:, 2:]
    )
    out[(opaque == 1) & (neighbors < min_neighbors)] = (0, 0, 0, 0)
    return out


def add_pixel_outline(
    rgba: np.ndarray,
    outline_rgb: tuple[int, int, int] = (16, 16, 20),
    connectivity: int = 4,
) -> np.ndarray:
    out = rgba.copy()
    opaque = out[:, :, 3] >= 128
    adj = np.zeros_like(opaque)
    adj[1:, :] |= opaque[:-1, :]
    adj[:-1, :] |= opaque[1:, :]
    adj[:, 1:] |= opaque[:, :-1]
    adj[:, :-1] |= opaque[:, 1:]
    if connectivity == 8:
        adj[1:, 1:] |= opaque[:-1, :-1]
        adj[1:, :-1] |= opaque[:-1, 1:]
        adj[:-1, 1:] |= opaque[1:, :-1]
        adj[:-1, :-1] |= opaque[1:, 1:]
    out[(~opaque) & adj] = (outline_rgb[0], outline_rgb[1], outline_rgb[2], 255)
    return out


def auto_detect_frame_boxes(
    rgba: np.ndarray,
    merge_gap: int = 4,
    min_area: int = 16,
) -> list[tuple[int, int, int, int]]:
    """Find opaque connected sprite regions, merge nearby parts, and sort in reading order."""
    opaque = rgba[:, :, 3] >= 128
    h, w = opaque.shape
    visited = np.zeros((h, w), dtype=bool)
    raw_boxes: list[tuple[int, int, int, int]] = []

    ys, xs = np.where(opaque)
    for sy, sx in zip(ys.tolist(), xs.tolist()):
        if visited[sy, sx]:
            continue
        q: deque[tuple[int, int]] = deque([(sy, sx)])
        visited[sy, sx] = True
        min_x = max_x = sx
        min_y = max_y = sy
        area = 0
        while q:
            cy, cx = q.popleft()
            area += 1
            if cx < min_x:
                min_x = cx
            if cx > max_x:
                max_x = cx
            if cy < min_y:
                min_y = cy
            if cy > max_y:
                max_y = cy
            for ny in range(max(0, cy - 1), min(h, cy + 2)):
                for nx in range(max(0, cx - 1), min(w, cx + 2)):
                    if not visited[ny, nx] and opaque[ny, nx]:
                        visited[ny, nx] = True
                        q.append((ny, nx))
        if area >= min_area:
            raw_boxes.append((min_x, min_y, max_x + 1, max_y + 1))

    # Iteratively merge boxes that overlap when expanded by merge_gap (e.g. detached hat/weapon)
    merged = list(raw_boxes)
    changed = True
    while changed:
        changed = False
        next_boxes: list[tuple[int, int, int, int]] = []
        used = [False] * len(merged)
        for i in range(len(merged)):
            if used[i]:
                continue
            ax0, ay0, ax1, ay1 = merged[i]
            used[i] = True
            for j in range(i + 1, len(merged)):
                if used[j]:
                    continue
                bx0, by0, bx1, by1 = merged[j]
                if (
                    ax0 - merge_gap <= bx1
                    and bx0 - merge_gap <= ax1
                    and ay0 - merge_gap <= by1
                    and by0 - merge_gap <= ay1
                ):
                    ax0 = min(ax0, bx0)
                    ay0 = min(ay0, by0)
                    ax1 = max(ax1, bx1)
                    ay1 = max(ay1, by1)
                    used[j] = True
                    changed = True
            next_boxes.append((ax0, ay0, ax1, ay1))
        merged = next_boxes

    if not merged:
        return []

    # Group into rows by vertical overlap / center-Y clustering, then sort left-to-right
    merged.sort(key=lambda b: (b[1] + b[3]) / 2.0)
    rows: list[list[tuple[int, int, int, int]]] = []
    for box in merged:
        placed = False
        cy = (box[1] + box[3]) / 2.0
        for row in rows:
            row_top = min(b[1] for b in row)
            row_bot = max(b[3] for b in row)
            if row_top <= cy <= row_bot:
                row.append(box)
                placed = True
                break
        if not placed:
            rows.append([box])

    ordered: list[tuple[int, int, int, int]] = []
    for row in rows:
        row.sort(key=lambda b: b[0])
        ordered.extend(row)
    return ordered


def slice_grid_cells(
    rgba: np.ndarray,
    cols: int,
    rows: int,
    max_frames: int | None = None,
) -> list[np.ndarray]:
    h, w, _ = rgba.shape
    cells: list[np.ndarray] = []
    for r in range(rows):
        y0 = int(round(r * h / rows))
        y1 = int(round((r + 1) * h / rows))
        for c in range(cols):
            x0 = int(round(c * w / cols))
            x1 = int(round((c + 1) * w / cols))
            cells.append(rgba[y0:y1, x0:x1].copy())
            if max_frames is not None and len(cells) >= max_frames:
                return cells
    return cells


def map_frames_to_shared_palette(
    frames: list[np.ndarray],
    max_colors: int = 16,
    palette_rgb: np.ndarray | None = None,
) -> tuple[list[np.ndarray], np.ndarray]:
    """Quantize all frames together onto ONE shared palette to eliminate color flicker."""
    all_opaque = [f[:, :, :3][f[:, :, 3] >= 128] for f in frames]
    non_empty = [arr for arr in all_opaque if len(arr) > 0]
    if not non_empty:
        return [binarize_alpha(f) for f in frames], np.empty((0, 3), dtype=np.uint8)

    pooled = np.concatenate(non_empty, axis=0)
    if palette_rgb is not None:
        shared_pal = palette_rgb
    elif max_colors > 0:
        uniq = np.unique(pooled, axis=0)
        if len(uniq) <= max_colors:
            shared_pal = uniq
        else:
            strip = Image.fromarray(uniq.reshape(1, -1, 3), mode="RGB")
            q = strip.quantize(
                colors=max_colors,
                method=Image.Quantize.MAXCOVERAGE,
                dither=Image.Dither.NONE,
            )
            pal_flat = q.getpalette()[: max_colors * 3]
            shared_pal = np.unique(np.array(pal_flat, dtype=np.uint8).reshape(-1, 3), axis=0)
    else:
        shared_pal = np.unique(pooled, axis=0)
        return [binarize_alpha(f) for f in frames], shared_pal

    weights = np.array([0.299, 0.587, 0.114], dtype=np.float32)
    pal_f = shared_pal.astype(np.float32)
    remapped: list[np.ndarray] = []
    for frame in frames:
        out = binarize_alpha(frame)
        opaque = out[:, :, 3] == 255
        if np.any(opaque):
            px = out[:, :, :3][opaque].astype(np.float32)
            diff = px[:, None, :] - pal_f[None, :, :]
            dist_sq = np.sum((diff * diff) * weights[None, None, :], axis=2)
            idx = np.argmin(dist_sq, axis=1)
            out[:, :, :3][opaque] = shared_pal[idx]
        remapped.append(out)

    used_after = np.unique(
        np.concatenate([f[:, :, :3][f[:, :, 3] == 255] for f in remapped if np.any(f[:, :, 3] == 255)], axis=0),
        axis=0,
    )
    return remapped, used_after


def save_preview_gif(
    frames: list[np.ndarray],
    gif_path: Path,
    fps: float = 8.0,
    scale: int = 4,
    bg_hex: str | None = None,
) -> None:
    """Save a crisp nearest-neighbor animated preview GIF for visual QA."""
    if not frames:
        return
    duration_ms = max(20, int(round(1000.0 / max(0.5, fps))))
    pil_frames: list[Image.Image] = []
    bg_rgb = parse_hex_color(bg_hex) if bg_hex else (30, 34, 42)

    for frame in frames:
        h, w, _ = frame.shape
        # Composite onto a subtle dark neutral QA matte so silhouette & foot stability are crystal clear
        matte = np.zeros((h, w, 3), dtype=np.uint8)
        matte[:, :] = bg_rgb
        opaque = frame[:, :, 3] >= 128
        matte[opaque] = frame[:, :, :3][opaque]
        im = Image.fromarray(matte, mode="RGB")
        if scale > 1:
            im = im.resize((w * scale, h * scale), resample=Image.Resampling.NEAREST)
        pil_frames.append(im.convert("P", palette=Image.Palette.ADAPTIVE, colors=256))

    gif_path.parent.mkdir(parents=True, exist_ok=True)
    pil_frames[0].save(
        gif_path,
        format="GIF",
        save_all=True,
        append_images=pil_frames[1:],
        duration=duration_ms,
        loop=0,
        disposal=2,
        optimize=False,
    )


def process_spritesheet(
    inputs: list[Path],
    output_path: Path,
    frame_width: int,
    frame_height: int,
    cols: int | None = None,
    rows: int | None = None,
    auto_detect: bool = False,
    merge_gap: int = 4,
    min_component_area: int = 16,
    max_frames: int | None = None,
    drop_empty: bool = True,
    bg_mode: str = "flood",
    bg_color: str = "auto",
    bg_tolerance: float = 48.0,
    defringe_passes: int = 1,
    alpha_threshold: int = 128,
    downsample: str = "mode",
    cell_alpha_ratio: float = 0.45,
    scale_mode: str = "uniform",
    anchor: str = "bottom-center",
    padding: int | None = None,
    despeckle_enabled: bool = False,
    max_colors: int = 16,
    palette_arg: str | None = None,
    palette_preset: str | None = None,
    outline: bool = False,
    outline_color: str = "#101014",
    outline_connectivity: int = 4,
    out_cols: int | None = None,
    export_frames_dir: Path | None = None,
    frame_prefix: str | None = None,
    preview_gif: Path | None = None,
    preview_scale: int = 4,
    preview_bg: str | None = None,
    fps: float = 8.0,
    category: str = "character",
) -> dict[str, Any]:
    raw_cells: list[np.ndarray] = []

    if len(inputs) == 1 and inputs[0].is_dir():
        frame_files = sorted(
            [p for p in inputs[0].iterdir() if p.suffix.lower() in {".png", ".jpg", ".jpeg", ".webp"}]
        )
        if not frame_files:
            raise ValueError(f"No image files found in directory: {inputs[0]}")
        inputs = frame_files

    if len(inputs) > 1:
        for p in inputs:
            arr = np.asarray(Image.open(p).convert("RGBA"), dtype=np.uint8)
            arr, key_rgb = remove_background(arr, bg_mode, bg_color, bg_tolerance, defringe_passes)
            arr = despill_chroma_edges(arr, key_rgb)
            arr = binarize_alpha(arr, alpha_threshold)
            raw_cells.append(arr)
    else:
        sheet = np.asarray(Image.open(inputs[0]).convert("RGBA"), dtype=np.uint8)
        if auto_detect:
            cleaned, key_rgb = remove_background(sheet, bg_mode, bg_color, bg_tolerance, defringe_passes)
            cleaned = despill_chroma_edges(cleaned, key_rgb)
            cleaned = binarize_alpha(cleaned, alpha_threshold)
            boxes = auto_detect_frame_boxes(cleaned, merge_gap=merge_gap, min_area=min_component_area)
            if max_frames is not None:
                boxes = boxes[:max_frames]
            for x0, y0, x1, y1 in boxes:
                raw_cells.append(cleaned[y0:y1, x0:x1].copy())
        else:
            if not cols or not rows:
                raise ValueError("Provide --cols and --rows, or enable --auto-detect.")
            cells = slice_grid_cells(sheet, cols=cols, rows=rows, max_frames=max_frames)
            for cell in cells:
                cleaned, key_rgb = remove_background(cell, bg_mode, bg_color, bg_tolerance, defringe_passes)
                cleaned = despill_chroma_edges(cleaned, key_rgb)
                cleaned = binarize_alpha(cleaned, alpha_threshold)
                raw_cells.append(cleaned)

    # Extract tight crops for each frame
    cropped_frames: list[np.ndarray | None] = []
    for cell in raw_cells:
        bbox = opaque_bbox(cell)
        if bbox is None:
            if not drop_empty:
                cropped_frames.append(None)
        else:
            x0, y0, x1, y1 = bbox
            cropped_frames.append(cell[y0:y1, x0:x1].copy())

    non_empty_crops = [c for c in cropped_frames if c is not None]
    if not non_empty_crops:
        raise ValueError("No opaque sprite pixels detected in any frame.")

    effective_padding = (2 if outline else 1) if padding is None else padding
    avail_w = max(1, frame_width - 2 * effective_padding)
    avail_h = max(1, frame_height - 2 * effective_padding)

    # Uniform cross-frame scale prevents character size popping between animation frames
    max_src_w = max(c.shape[1] for c in non_empty_crops)
    max_src_h = max(c.shape[0] for c in non_empty_crops)
    uniform_scale = min(avail_w / max(1, max_src_w), avail_h / max(1, max_src_h))

    aligned_frames: list[np.ndarray] = []
    for crop in cropped_frames:
        canvas = np.zeros((frame_height, frame_width, 4), dtype=np.uint8)
        if crop is not None:
            ch, cw, _ = crop.shape
            if scale_mode == "uniform":
                scale = uniform_scale
            else:
                scale = min(avail_w / max(1, cw), avail_h / max(1, ch))
            dst_w = max(1, min(avail_w, int(round(cw * scale))))
            dst_h = max(1, min(avail_h, int(round(ch * scale))))
            resized = downsample_cell_grid(crop, dst_w, dst_h, downsample, cell_alpha_ratio)
            if despeckle_enabled:
                resized = despeckle(resized, min_neighbors=1)
            ox = (frame_width - dst_w) // 2
            if anchor == "bottom-center":
                oy = frame_height - effective_padding - dst_h
            elif anchor == "top-center":
                oy = effective_padding
            else:
                oy = (frame_height - dst_h) // 2
            oy = max(0, min(frame_height - dst_h, oy))
            ox = max(0, min(frame_width - dst_w, ox))
            canvas[oy : oy + dst_h, ox : ox + dst_w] = resized
        aligned_frames.append(canvas)

    palette_rgb = load_palette(palette_arg, palette_preset) if palette_arg else None
    aligned_frames, shared_palette = map_frames_to_shared_palette(
        aligned_frames,
        max_colors=max_colors,
        palette_rgb=palette_rgb,
    )

    if outline:
        outline_rgb = parse_hex_color(outline_color)
        aligned_frames = [
            add_pixel_outline(f, outline_rgb=outline_rgb, connectivity=outline_connectivity)
            for f in aligned_frames
        ]
        # Recompute unique palette including outline color
        all_op = [f[:, :, :3][f[:, :, 3] == 255] for f in aligned_frames if np.any(f[:, :, 3] == 255)]
        if all_op:
            shared_palette = np.unique(np.concatenate(all_op, axis=0), axis=0)

    aligned_frames = [binarize_alpha(f, 128) for f in aligned_frames]

    n_frames = len(aligned_frames)
    final_cols = out_cols if out_cols and out_cols > 0 else n_frames
    final_rows = math.ceil(n_frames / final_cols)
    sheet_w = final_cols * frame_width
    sheet_h = final_rows * frame_height

    sheet_canvas = np.zeros((sheet_h, sheet_w, 4), dtype=np.uint8)
    prefix = frame_prefix or output_path.stem
    frame_entries: list[dict[str, Any]] = []

    if export_frames_dir:
        export_frames_dir.mkdir(parents=True, exist_ok=True)

    for idx, frame in enumerate(aligned_frames):
        r = idx // final_cols
        c = idx % final_cols
        px = c * frame_width
        py_top = r * frame_height
        # Unity SpriteRect.rect uses bottom-left origin (y=0 at bottom of texture)
        py_unity = sheet_h - py_top - frame_height
        sheet_canvas[py_top : py_top + frame_height, px : px + frame_width] = frame

        fname = f"{prefix}_{idx}"
        exported_path: str | None = None
        if export_frames_dir:
            out_f = export_frames_dir / f"{fname}.png"
            Image.fromarray(frame, mode="RGBA").save(out_f, format="PNG")
            exported_path = str(out_f)

        frame_entries.append(
            {
                "index": idx,
                "name": fname,
                "col": c,
                "row": r,
                "pil_rect": {"x": px, "y": py_top, "width": frame_width, "height": frame_height},
                "unity_rect": {"x": px, "y": py_unity, "width": frame_width, "height": frame_height},
                "exported_file": exported_path,
            }
        )

    output_path.parent.mkdir(parents=True, exist_ok=True)
    Image.fromarray(sheet_canvas, mode="RGBA").save(output_path, format="PNG")

    if preview_gif:
        save_preview_gif(aligned_frames, preview_gif, fps=fps, scale=preview_scale, bg_hex=preview_bg)

    ppu = CATEGORY_PPU.get(category, 64)
    pivot = ANCHOR_TO_UNITY_PIVOT[anchor]
    manifest: dict[str, Any] = {
        "output": str(output_path),
        "sheet_dimensions": {"width": sheet_w, "height": sheet_h},
        "frame_dimensions": {"width": frame_width, "height": frame_height},
        "frame_count": n_frames,
        "layout": {"cols": final_cols, "rows": final_rows},
        "fps": fps,
        "anchor": anchor,
        "pivot": pivot,
        "category": category,
        "recommended_ppu": ppu,
        "unique_colors": int(len(shared_palette)),
        "palette_hex": [rgb_to_hex(tuple(c.tolist())) for c in shared_palette],
        "preview_gif": str(preview_gif) if preview_gif else None,
        "unity_import_settings": {
            "textureType": "Sprite (2D and UI)",
            "spriteMode": "Multiple",
            "filterMode": "Point (no filter)",
            "textureCompression": "Uncompressed",
            "generateMipMaps": False,
            "spritePixelsToUnits": ppu,
            "pivot": pivot,
        },
        "frames": frame_entries,
    }
    return manifest


def build_parser() -> argparse.ArgumentParser:
    p = argparse.ArgumentParser(
        description="Slice, clean, align, and quantize a multi-frame 8-bit spritesheet for Dying Horizon."
    )
    p.add_argument(
        "inputs",
        nargs="+",
        type=Path,
        help="Input raw spritesheet PNG, folder of frames, or list of frame image paths.",
    )
    p.add_argument("-o", "--output", type=Path, required=True, help="Output spritesheet RGBA PNG path.")
    p.add_argument("--frame-size", type=int, help="Square native frame size (e.g. 64, 32, 16).")
    p.add_argument("--frame-width", type=int, help="Native frame width in pixels.")
    p.add_argument("--frame-height", type=int, help="Native frame height in pixels.")
    p.add_argument("--cols", type=int, default=None, help="Grid columns in input sheet.")
    p.add_argument("--rows", type=int, default=None, help="Grid rows in input sheet.")
    p.add_argument(
        "--auto-detect",
        action="store_true",
        help="Auto-detect frame bounding boxes via connected components instead of fixed grid.",
    )
    p.add_argument("--merge-gap", type=int, default=4, help="Pixel gap to merge nearby parts in auto-detect (default: 4).")
    p.add_argument("--min-component-area", type=int, default=16, help="Min pixel area to treat as a frame in auto-detect.")
    p.add_argument("--max-frames", type=int, default=None, help="Optional max frame count to extract.")
    p.add_argument("--keep-empty", action="store_true", help="Keep blank grid cells instead of dropping them.")
    p.add_argument("--bg-mode", choices=["flood", "global", "none"], default="flood")
    p.add_argument("--bg-color", default="auto", help="Chroma key hex color or 'auto' (default: auto).")
    p.add_argument("--bg-tolerance", type=float, default=48.0)
    p.add_argument("--defringe-passes", type=int, default=1)
    p.add_argument("--alpha-threshold", type=int, default=128)
    p.add_argument("--downsample", choices=["mode", "median", "nearest"], default="mode")
    p.add_argument("--cell-alpha-ratio", type=float, default=0.45)
    p.add_argument(
        "--scale-mode",
        choices=["uniform", "per-frame"],
        default="uniform",
        help="Uniform scale across all frames prevents character size popping (default: uniform).",
    )
    p.add_argument(
        "--anchor",
        choices=["bottom-center", "center", "top-center"],
        default="bottom-center",
        help="Frame alignment anchor (default: bottom-center for grounded feet).",
    )
    p.add_argument("--padding", type=int, default=None, help="Frame inner margin in native pixels.")
    p.add_argument("--despeckle", action="store_true")
    p.add_argument("--max-colors", type=int, default=16, help="Shared cross-frame max colors (default: 16).")
    p.add_argument("--palette", default=None, help="Path to palette JSON or 'dying-horizon'.")
    p.add_argument("--palette-preset", default=None, help="Preset name inside palette JSON.")
    p.add_argument("--outline", action="store_true", help="Add 1px dark outline to each frame.")
    p.add_argument("--outline-color", default="#101014")
    p.add_argument("--outline-connectivity", type=int, choices=[4, 8], default=4)
    p.add_argument("--out-cols", type=int, default=None, help="Columns in output spritesheet (default: single horizontal strip).")
    p.add_argument("--export-frames", type=Path, default=None, help="Optional directory to export individual frame PNGs.")
    p.add_argument("--frame-prefix", default=None, help="Filename prefix for frame names/files (default: output stem).")
    p.add_argument("--preview-gif", type=Path, default=None, help="Optional animated preview GIF path for visual QA.")
    p.add_argument("--preview-scale", type=int, default=4, help="Nearest-neighbor upscale factor for preview GIF (default: 4).")
    p.add_argument("--preview-bg", default=None, help="Hex background color for preview GIF matte (default: #1E222A).")
    p.add_argument("--fps", type=float, default=8.0, help="Animation FPS stored in manifest & GIF (default: 8.0).")
    p.add_argument("--category", choices=sorted(CATEGORY_PPU.keys()), default="character")
    p.add_argument("--manifest", type=Path, default=None, help="JSON manifest path (default: <output>.manifest.json).")
    p.add_argument("--no-manifest", action="store_true", help="Skip writing JSON manifest file.")
    return p


def main(argv: list[str] | None = None) -> int:
    parser = build_parser()
    args = parser.parse_args(argv)

    fw = args.frame_width or args.frame_size
    fh = args.frame_height or args.frame_size
    if not fw or not fh:
        parser.error("Specify --frame-size N or both --frame-width W and --frame-height H.")

    manifest = process_spritesheet(
        inputs=args.inputs,
        output_path=args.output,
        frame_width=fw,
        frame_height=fh,
        cols=args.cols,
        rows=args.rows,
        auto_detect=args.auto_detect,
        merge_gap=args.merge_gap,
        min_component_area=args.min_component_area,
        max_frames=args.max_frames,
        drop_empty=not args.keep_empty,
        bg_mode=args.bg_mode,
        bg_color=args.bg_color,
        bg_tolerance=args.bg_tolerance,
        defringe_passes=args.defringe_passes,
        alpha_threshold=args.alpha_threshold,
        downsample=args.downsample,
        cell_alpha_ratio=args.cell_alpha_ratio,
        scale_mode=args.scale_mode,
        anchor=args.anchor,
        padding=args.padding,
        despeckle_enabled=args.despeckle,
        max_colors=args.max_colors,
        palette_arg=args.palette,
        palette_preset=args.palette_preset,
        outline=args.outline,
        outline_color=args.outline_color,
        outline_connectivity=args.outline_connectivity,
        out_cols=args.out_cols,
        export_frames_dir=args.export_frames,
        frame_prefix=args.frame_prefix,
        preview_gif=args.preview_gif,
        preview_scale=args.preview_scale,
        preview_bg=args.preview_bg,
        fps=args.fps,
        category=args.category,
    )

    if not args.no_manifest:
        manifest_path = args.manifest or args.output.with_suffix(".manifest.json")
        manifest_path.parent.mkdir(parents=True, exist_ok=True)
        manifest_path.write_text(json.dumps(manifest, indent=2), encoding="utf-8")

    print(json.dumps(manifest, indent=2))
    return 0


if __name__ == "__main__":
    sys.exit(main())
