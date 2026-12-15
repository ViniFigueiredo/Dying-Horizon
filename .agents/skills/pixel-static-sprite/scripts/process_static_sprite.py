# /// script
# requires-python = ">=3.10"
# dependencies = [
#   "pillow>=10.0.0",
#   "numpy>=1.26.0",
# ]
# ///
"""
Process a raw generated image (e.g. from Nano Banana / image-generator) into a
game-ready 8-bit static pixel-art sprite for Dying Horizon (Unity 6 URP 2D).

Pipeline:
  1. Chroma-key background removal (border flood-fill or global, with auto color detection)
  2. Anti-aliased halo defringing + strict 0/255 alpha binarization
  3. Tight crop to opaque bounding box (optional)
  4. Smart pixel-grid downsampling (mode / median / nearest) to exact native dimensions
  5. Optional stray isolated-pixel despeckle
  6. Palette quantization (auto N-color or locked Dying Horizon palette)
  7. Optional crisp 1px dark outline
  8. RGBA PNG output + JSON report with Unity import recommendations
"""

from __future__ import annotations

import argparse
from collections import Counter, deque
import json
from pathlib import Path
import sys
from typing import Any

import numpy as np
from PIL import Image

DEFAULT_PALETTE_PATH = (
    Path(__file__).resolve().parent.parent / "references" / "dying_horizon_palette.json"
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

BAYER_2X2 = np.array([[0, 2], [3, 1]], dtype=np.float32) / 4.0 - 0.375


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
    hex_list: list[str]
    if isinstance(data, list):
        hex_list = [str(c) for c in data]
    elif isinstance(data, dict):
        if preset:
            presets = data.get("presets", {})
            if preset not in presets:
                available = ", ".join(sorted(presets.keys()))
                raise ValueError(
                    f"Palette preset '{preset}' not found. Available: {available}"
                )
            hex_list = [str(c) for c in presets[preset]]
        elif "presets" in data and "master" in data["presets"]:
            hex_list = [str(c) for c in data["presets"]["master"]]
        elif "colors" in data:
            hex_list = [
                str(entry["hex"] if isinstance(entry, dict) else entry)
                for entry in data["colors"]
            ]
        else:
            raise ValueError(f"Unrecognized palette JSON schema in {palette_path}")
    else:
        raise ValueError(f"Invalid palette JSON structure in {palette_path}")

    rgbs = [parse_hex_color(h) for h in hex_list]
    return np.array(rgbs, dtype=np.uint8)


def detect_border_color(rgba: np.ndarray) -> tuple[int, int, int] | None:
    """Detect dominant opaque RGB color along the image perimeter (quantized to step 4)."""
    h, w, _ = rgba.shape
    border_pixels = np.concatenate(
        [
            rgba[0, :, :],
            rgba[h - 1, :, :],
            rgba[1 : max(1, h - 1), 0, :],
            rgba[1 : max(1, h - 1), w - 1, :],
        ],
        axis=0,
    )
    transparent_ratio = float(np.mean(border_pixels[:, 3] < 128))
    if transparent_ratio > 0.65:
        return None

    opaque_border = border_pixels[border_pixels[:, 3] >= 128, :3]
    if len(opaque_border) == 0:
        return None

    # Quantize to buckets of 4 to absorb mild diffusion noise on solid backgrounds
    buckets = (opaque_border // 4) * 4
    counts = Counter(map(tuple, buckets.tolist()))
    dominant_bucket, _ = counts.most_common(1)[0]
    mask = np.all(buckets == dominant_bucket, axis=1)
    median_rgb = np.median(opaque_border[mask], axis=0)
    return (int(round(median_rgb[0])), int(round(median_rgb[1])), int(round(median_rgb[2])))


def remove_background(
    rgba: np.ndarray,
    mode: str = "flood",
    bg_color: str = "auto",
    tolerance: float = 48.0,
    defringe_passes: int = 1,
) -> tuple[np.ndarray, tuple[int, int, int] | None]:
    """Remove chroma-key background via border flood-fill or global color matching."""
    out = rgba.copy()
    if mode == "none":
        return out, None

    if bg_color.lower() == "auto":
        key_rgb = detect_border_color(out)
        if key_rgb is None:
            # Image already has a transparent background
            return out, None
    else:
        key_rgb = parse_hex_color(bg_color)

    rgb = out[:, :, :3].astype(np.float32)
    alpha = out[:, :, 3]
    key_arr = np.array(key_rgb, dtype=np.float32)
    dist = np.linalg.norm(rgb - key_arr, axis=2)

    h, w = alpha.shape
    bg_mask = np.zeros((h, w), dtype=bool)

    if mode == "global":
        bg_mask = (dist <= tolerance) | (alpha < 128)
    elif mode == "flood":
        eligible = (dist <= tolerance) | (alpha < 128)
        visited = np.zeros((h, w), dtype=bool)
        q: deque[tuple[int, int]] = deque()

        def enqueue_if_eligible(y: int, x: int) -> None:
            if not visited[y, x] and eligible[y, x]:
                visited[y, x] = True
                bg_mask[y, x] = True
                q.append((y, x))

        for x in range(w):
            enqueue_if_eligible(0, x)
            enqueue_if_eligible(h - 1, x)
        for y in range(1, h - 1):
            enqueue_if_eligible(y, 0)
            enqueue_if_eligible(y, w - 1)

        while q:
            cy, cx = q.popleft()
            if cy > 0:
                enqueue_if_eligible(cy - 1, cx)
            if cy + 1 < h:
                enqueue_if_eligible(cy + 1, cx)
            if cx > 0:
                enqueue_if_eligible(cy, cx - 1)
            if cx + 1 < w:
                enqueue_if_eligible(cy, cx + 1)
    else:
        raise ValueError(f"Unsupported bg_mode: {mode}")

    # Defringe: strip anti-aliased edge pixels adjacent to removed background
    # that carry strong chroma spill toward key_rgb.
    defringe_tol = tolerance * 1.65
    for _ in range(max(0, defringe_passes)):
        adj_bg = np.zeros_like(bg_mask)
        adj_bg[1:, :] |= bg_mask[:-1, :]
        adj_bg[:-1, :] |= bg_mask[1:, :]
        adj_bg[:, 1:] |= bg_mask[:, :-1]
        adj_bg[:, :-1] |= bg_mask[:, 1:]
        fringe = (~bg_mask) & adj_bg & ((dist <= defringe_tol) | (alpha < 200))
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
    Remove JPEG 4:2:0 chroma-subsampling halo (e.g. purple/pink bleed on dark outlines
    adjacent to a #FF00FF background) without eroding the sprite's crisp dark outline.
    """
    if key_rgb is None:
        return rgba
    kr, kg, kb = key_rgb
    # Detect magenta-like key (#FF00FF) or cyan-like key (#00FFFF)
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
    r = rgb[:, :, 0]
    g = rgb[:, :, 1]
    b = rgb[:, :, 2]

    if is_magenta_key:
        # Magenta excess above green channel
        spill = np.minimum(r, b) - g
        # Strong bright magenta fringe -> remove pixel completely
        kill = edge_opaque & (spill > 75.0) & (((r + b) * 0.5) > 130.0)
        out[kill] = (0, 0, 0, 0)
        # Mild/dark purple JPEG ringing on outlines -> despill R and B down toward G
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
    """Enforce strict 0 or 255 alpha with zero semi-transparent fringe pixels."""
    out = rgba.copy()
    opaque = out[:, :, 3] >= threshold
    out[opaque, 3] = 255
    out[~opaque] = (0, 0, 0, 0)
    return out


def crop_to_opaque(rgba: np.ndarray) -> np.ndarray:
    """Crop RGBA image tightly to the bounding box of opaque pixels."""
    ys, xs = np.where(rgba[:, :, 3] > 0)
    if len(xs) == 0:
        return rgba
    return rgba[ys.min() : ys.max() + 1, xs.min() : xs.max() + 1].copy()


def _cell_color(opaque_rgb: np.ndarray, method: str) -> tuple[int, int, int]:
    if method == "median":
        med = np.median(opaque_rgb, axis=0)
        return (int(round(med[0])), int(round(med[1])), int(round(med[2])))
    # Default: "mode" — group similar shades in bins of 8, then pick median of the winning bin
    binned = (opaque_rgb // 8) * 8
    counts = Counter(map(tuple, binned.tolist()))
    best_bin, _ = counts.most_common(1)[0]
    members = opaque_rgb[np.all(binned == best_bin, axis=1)]
    med = np.median(members, axis=0)
    return (int(round(med[0])), int(round(med[1])), int(round(med[2])))


def downsample_cell_grid(
    rgba: np.ndarray,
    dst_w: int,
    dst_h: int,
    method: str = "mode",
    cell_alpha_ratio: float = 0.45,
) -> np.ndarray:
    """Smart pixel-grid resampling without blurry bilinear interpolation."""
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
        y1 = max(y0 + 1, int(np.ceil((dy + 1) * src_h / dst_h)))
        y1 = min(y1, src_h)
        for dx in range(dst_w):
            x0 = int(np.floor(dx * src_w / dst_w))
            x1 = max(x0 + 1, int(np.ceil((dx + 1) * src_w / dst_w)))
            x1 = min(x1, src_w)

            cell = rgba[y0:y1, x0:x1]
            opaque_mask = cell[:, :, 3] >= 128
            ratio = float(np.mean(opaque_mask))
            if ratio >= cell_alpha_ratio:
                opaque_rgb = cell[:, :, :3][opaque_mask]
                r, g, b = _cell_color(opaque_rgb, method)
                out[dy, dx] = (r, g, b, 255)

    return out


def fit_to_canvas(
    rgba: np.ndarray,
    target_w: int,
    target_h: int,
    method: str = "mode",
    fit: str = "contain",
    anchor: str = "bottom-center",
    padding: int = 0,
    cell_alpha_ratio: float = 0.45,
) -> np.ndarray:
    """Resize sprite to target canvas using smart grid downsampling and anchor placement."""
    avail_w = max(1, target_w - 2 * padding)
    avail_h = max(1, target_h - 2 * padding)
    src_h, src_w, _ = rgba.shape

    if fit == "stretch":
        resized = downsample_cell_grid(rgba, avail_w, avail_h, method, cell_alpha_ratio)
    elif fit == "contain":
        scale = min(avail_w / max(1, src_w), avail_h / max(1, src_h))
        new_w = max(1, min(avail_w, int(round(src_w * scale))))
        new_h = max(1, min(avail_h, int(round(src_h * scale))))
        resized = downsample_cell_grid(rgba, new_w, new_h, method, cell_alpha_ratio)
    elif fit == "cover":
        scale = max(avail_w / max(1, src_w), avail_h / max(1, src_h))
        new_w = max(avail_w, int(round(src_w * scale)))
        new_h = max(avail_h, int(round(src_h * scale)))
        scaled = downsample_cell_grid(rgba, new_w, new_h, method, cell_alpha_ratio)
        cx = (new_w - avail_w) // 2
        cy = (new_h - avail_h) // 2
        resized = scaled[cy : cy + avail_h, cx : cx + avail_w]
    else:
        raise ValueError(f"Unsupported fit mode: {fit}")

    canvas = np.zeros((target_h, target_w, 4), dtype=np.uint8)
    rh, rw, _ = resized.shape

    ox = (target_w - rw) // 2
    if anchor == "bottom-center":
        oy = target_h - padding - rh
    elif anchor == "top-center":
        oy = padding
    elif anchor == "center":
        oy = (target_h - rh) // 2
    else:
        raise ValueError(f"Unsupported anchor: {anchor}")

    oy = max(0, min(target_h - rh, oy))
    ox = max(0, min(target_w - rw, ox))
    canvas[oy : oy + rh, ox : ox + rw] = resized
    return canvas


def despeckle(rgba: np.ndarray, min_neighbors: int = 1) -> np.ndarray:
    """Remove isolated opaque pixels with fewer than min_neighbors 8-connected neighbors."""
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
    remove_mask = (opaque == 1) & (neighbors < min_neighbors)
    out[remove_mask] = (0, 0, 0, 0)
    return out


def map_to_palette(
    rgba: np.ndarray,
    palette_rgb: np.ndarray,
    dither: str = "none",
    dither_strength: float = 16.0,
) -> np.ndarray:
    """Map opaque pixels to nearest color in palette_rgb using perceptual weighting."""
    out = rgba.copy()
    opaque = out[:, :, 3] >= 128
    if not np.any(opaque):
        return out

    rgb = out[:, :, :3].astype(np.float32)
    if dither == "bayer":
        h, w = opaque.shape
        tiled = np.tile(BAYER_2X2, (h // 2 + 1, w // 2 + 1))[:h, :w]
        rgb = np.clip(rgb + tiled[:, :, None] * dither_strength, 0.0, 255.0)

    pixels = rgb[opaque]  # (N, 3)
    pal = palette_rgb.astype(np.float32)  # (K, 3)
    # Perceptually weighted RGB distance (redmean-inspired weights)
    weights = np.array([0.299, 0.587, 0.114], dtype=np.float32)
    diff = pixels[:, None, :] - pal[None, :, :]
    dist_sq = np.sum((diff * diff) * weights[None, None, :], axis=2)
    nearest_idx = np.argmin(dist_sq, axis=1)
    out[:, :, :3][opaque] = palette_rgb[nearest_idx]
    out[:, :, 3][opaque] = 255
    out[~opaque] = (0, 0, 0, 0)
    return out


def quantize_opaque_colors(
    rgba: np.ndarray,
    max_colors: int = 16,
    palette_rgb: np.ndarray | None = None,
    dither: str = "none",
) -> np.ndarray:
    """Quantize only opaque pixels to either a locked palette or <= max_colors."""
    if palette_rgb is not None:
        return map_to_palette(rgba, palette_rgb, dither=dither)

    if max_colors <= 0:
        return binarize_alpha(rgba)

    out = binarize_alpha(rgba)
    opaque = out[:, :, 3] >= 128
    opaque_pixels = out[:, :, :3][opaque]
    if len(opaque_pixels) == 0:
        return out

    unique_colors = np.unique(opaque_pixels, axis=0)
    if len(unique_colors) <= max_colors:
        return out

    # Pack unique opaque colors into a 1-row RGB image with MAXCOVERAGE so rare vivid accents
    # (red cross, toxic green ooze, glowing eyes) are never starved by flat body pixels.
    strip = Image.fromarray(unique_colors.reshape(1, -1, 3), mode="RGB")
    quantized = strip.quantize(
        colors=max_colors,
        method=Image.Quantize.MAXCOVERAGE,
        dither=Image.Dither.NONE,
    )
    pal_flat = quantized.getpalette()[: max_colors * 3]
    pal_arr = np.array(pal_flat, dtype=np.uint8).reshape(-1, 3)
    # Deduplicate palette entries
    pal_arr = np.unique(pal_arr, axis=0)
    return map_to_palette(out, pal_arr, dither=dither)


def add_pixel_outline(
    rgba: np.ndarray,
    outline_rgb: tuple[int, int, int] = (16, 16, 20),
    connectivity: int = 4,
) -> np.ndarray:
    """Add a crisp 1px opaque outline on transparent pixels adjacent to opaque pixels."""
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

    outline_mask = (~opaque) & adj
    out[outline_mask] = (outline_rgb[0], outline_rgb[1], outline_rgb[2], 255)
    return out


def build_report(
    rgba: np.ndarray,
    input_path: Path,
    output_path: Path,
    category: str,
    detected_bg: tuple[int, int, int] | None,
) -> dict[str, Any]:
    h, w, _ = rgba.shape
    alpha = rgba[:, :, 3]
    opaque_mask = alpha == 255
    partial_alpha = int(np.sum((alpha > 0) & (alpha < 255)))
    opaque_rgb = rgba[:, :, :3][opaque_mask]
    unique_rgb = np.unique(opaque_rgb, axis=0) if len(opaque_rgb) > 0 else np.empty((0, 3), dtype=np.uint8)
    palette_hex = [rgb_to_hex(tuple(c.tolist())) for c in unique_rgb]
    ppu = CATEGORY_PPU.get(category, 16)

    return {
        "input": str(input_path),
        "output": str(output_path),
        "dimensions": {"width": int(w), "height": int(h)},
        "category": category,
        "recommended_ppu": ppu,
        "opaque_pixels": int(np.sum(opaque_mask)),
        "transparent_pixels": int(np.sum(alpha == 0)),
        "partial_alpha_pixels": partial_alpha,
        "has_partial_alpha": partial_alpha > 0,
        "unique_colors": len(palette_hex),
        "palette_hex": palette_hex,
        "detected_bg_color": rgb_to_hex(detected_bg) if detected_bg else None,
        "unity_import_settings": {
            "textureType": "Sprite (2D and UI)",
            "spriteMode": "Single",
            "filterMode": "Point (no filter)",
            "textureCompression": "Uncompressed",
            "generateMipMaps": False,
            "spritePixelsToUnits": ppu,
        },
    }


def process_static_sprite(
    input_path: Path,
    output_path: Path,
    width: int,
    height: int,
    bg_mode: str = "flood",
    bg_color: str = "auto",
    bg_tolerance: float = 48.0,
    defringe_passes: int = 1,
    alpha_threshold: int = 128,
    crop: bool = True,
    downsample: str = "mode",
    cell_alpha_ratio: float = 0.45,
    fit: str = "contain",
    anchor: str = "bottom-center",
    padding: int | None = None,
    despeckle_enabled: bool = False,
    despeckle_min_neighbors: int = 1,
    max_colors: int = 16,
    palette_arg: str | None = None,
    palette_preset: str | None = None,
    dither: str = "none",
    outline: bool = False,
    outline_color: str = "#101014",
    outline_connectivity: int = 4,
    category: str = "prop",
) -> dict[str, Any]:
    img = Image.open(input_path).convert("RGBA")
    rgba = np.asarray(img, dtype=np.uint8)

    rgba, detected_bg = remove_background(
        rgba,
        mode=bg_mode,
        bg_color=bg_color,
        tolerance=bg_tolerance,
        defringe_passes=defringe_passes,
    )
    rgba = despill_chroma_edges(rgba, detected_bg)
    rgba = binarize_alpha(rgba, threshold=alpha_threshold)

    if crop:
        rgba = crop_to_opaque(rgba)

    effective_padding = (1 if outline else 0) if padding is None else padding
    rgba = fit_to_canvas(
        rgba,
        target_w=width,
        target_h=height,
        method=downsample,
        fit=fit,
        anchor=anchor,
        padding=effective_padding,
        cell_alpha_ratio=cell_alpha_ratio,
    )

    if despeckle_enabled:
        rgba = despeckle(rgba, min_neighbors=despeckle_min_neighbors)

    palette_rgb = load_palette(palette_arg, palette_preset) if palette_arg else None
    rgba = quantize_opaque_colors(
        rgba,
        max_colors=max_colors,
        palette_rgb=palette_rgb,
        dither=dither,
    )

    if outline:
        rgba = add_pixel_outline(
            rgba,
            outline_rgb=parse_hex_color(outline_color),
            connectivity=outline_connectivity,
        )

    rgba = binarize_alpha(rgba, threshold=128)
    output_path.parent.mkdir(parents=True, exist_ok=True)
    Image.fromarray(rgba, mode="RGBA").save(output_path, format="PNG")

    return build_report(rgba, input_path, output_path, category, detected_bg)


def build_parser() -> argparse.ArgumentParser:
    p = argparse.ArgumentParser(
        description="Process a raw image into a crisp 8-bit static sprite PNG for Dying Horizon."
    )
    p.add_argument("input", type=Path, help="Input raw image path (PNG/JPG/WEBP).")
    p.add_argument("-o", "--output", type=Path, required=True, help="Output RGBA PNG path.")
    p.add_argument("--size", type=int, help="Square target resolution (e.g. 16, 24, 32, 48, 64).")
    p.add_argument("--width", type=int, help="Target width in native pixels.")
    p.add_argument("--height", type=int, help="Target height in native pixels.")
    p.add_argument(
        "--category",
        choices=sorted(CATEGORY_PPU.keys()),
        default="prop",
        help="Asset category used for Unity PPU recommendation (default: prop).",
    )
    p.add_argument(
        "--bg-mode",
        choices=["flood", "global", "none"],
        default="flood",
        help="Background removal strategy (default: flood).",
    )
    p.add_argument(
        "--bg-color",
        default="auto",
        help="Chroma-key hex color (e.g. #FF00FF) or 'auto' to sample border (default: auto).",
    )
    p.add_argument(
        "--bg-tolerance",
        type=float,
        default=48.0,
        help="Euclidean RGB distance tolerance for chroma removal (default: 48.0).",
    )
    p.add_argument(
        "--defringe-passes",
        type=int,
        default=1,
        help="Number of border anti-alias defringe passes (default: 1).",
    )
    p.add_argument(
        "--alpha-threshold",
        type=int,
        default=128,
        help="Hard alpha binarization cutoff 0..255 (default: 128).",
    )
    p.add_argument(
        "--no-crop",
        action="store_true",
        help="Disable tight cropping to opaque bounding box before downsampling.",
    )
    p.add_argument(
        "--downsample",
        choices=["mode", "median", "nearest"],
        default="mode",
        help="Smart grid downsampling algorithm (default: mode).",
    )
    p.add_argument(
        "--cell-alpha-ratio",
        type=float,
        default=0.45,
        help="Minimum opaque pixel fraction inside a source cell to keep pixel opaque (default: 0.45).",
    )
    p.add_argument(
        "--fit",
        choices=["contain", "stretch", "cover"],
        default="contain",
        help="Canvas fitting mode (default: contain).",
    )
    p.add_argument(
        "--anchor",
        choices=["bottom-center", "center", "top-center"],
        default="bottom-center",
        help="Alignment inside target canvas (default: bottom-center).",
    )
    p.add_argument(
        "--padding",
        type=int,
        default=None,
        help="Transparent pixel padding inside target canvas (default: 1 if --outline else 0).",
    )
    p.add_argument(
        "--despeckle",
        action="store_true",
        help="Remove isolated stray pixels after downsampling.",
    )
    p.add_argument(
        "--despeckle-min-neighbors",
        type=int,
        default=1,
        help="Minimum 8-connected neighbors required to survive despeckle (default: 1).",
    )
    p.add_argument(
        "--max-colors",
        type=int,
        default=16,
        help="Max opaque colors when auto-quantizing (0 disables; default: 16).",
    )
    p.add_argument(
        "--palette",
        default=None,
        help="Path to palette JSON, or 'dying-horizon' for the built-in game palette.",
    )
    p.add_argument(
        "--palette-preset",
        default=None,
        help="Named preset inside palette JSON (e.g. master, coastal_terrain, props_ruins, weapons_gear, mutants_radiation).",
    )
    p.add_argument(
        "--dither",
        choices=["none", "bayer"],
        default="none",
        help="Dithering mode during palette mapping (default: none).",
    )
    p.add_argument(
        "--outline",
        action="store_true",
        help="Add a crisp 1px dark outline around the sprite.",
    )
    p.add_argument(
        "--outline-color",
        default="#101014",
        help="Hex color for 1px outline (default: #101014).",
    )
    p.add_argument(
        "--outline-connectivity",
        type=int,
        choices=[4, 8],
        default=4,
        help="4-connected (crisp retro) or 8-connected (bold) outline (default: 4).",
    )
    p.add_argument(
        "--report",
        type=Path,
        default=None,
        help="Optional path for JSON sidecar report (default: <output>.report.json).",
    )
    p.add_argument(
        "--no-report",
        action="store_true",
        help="Do not write a JSON sidecar report file.",
    )
    return p


def main(argv: list[str] | None = None) -> int:
    parser = build_parser()
    args = parser.parse_args(argv)

    width = args.width or args.size
    height = args.height or args.size
    if not width or not height:
        parser.error("Specify --size N or both --width W and --height H.")

    report = process_static_sprite(
        input_path=args.input,
        output_path=args.output,
        width=width,
        height=height,
        bg_mode=args.bg_mode,
        bg_color=args.bg_color,
        bg_tolerance=args.bg_tolerance,
        defringe_passes=args.defringe_passes,
        alpha_threshold=args.alpha_threshold,
        crop=not args.no_crop,
        downsample=args.downsample,
        cell_alpha_ratio=args.cell_alpha_ratio,
        fit=args.fit,
        anchor=args.anchor,
        padding=args.padding,
        despeckle_enabled=args.despeckle,
        despeckle_min_neighbors=args.despeckle_min_neighbors,
        max_colors=args.max_colors,
        palette_arg=args.palette,
        palette_preset=args.palette_preset,
        dither=args.dither,
        outline=args.outline,
        outline_color=args.outline_color,
        outline_connectivity=args.outline_connectivity,
        category=args.category,
    )

    if not args.no_report:
        report_path = args.report or args.output.with_suffix(".report.json")
        report_path.parent.mkdir(parents=True, exist_ok=True)
        report_path.write_text(json.dumps(report, indent=2), encoding="utf-8")

    print(json.dumps(report, indent=2))
    return 0


if __name__ == "__main__":
    sys.exit(main())
