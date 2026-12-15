# /// script
# requires-python = ">=3.10"
# dependencies = [
#   "pillow>=10.0.0",
#   "numpy>=1.26.0",
# ]
# ///
"""
Audit and validate 8-bit pixel-art PNG assets and Unity 6 .meta import settings
against Dying Horizon rules (AGENTS.md Section 2).

Checks performed per PNG:
  1. Valid PNG file & RGBA mode (strict transparency support)
  2. Zero partial-alpha pixels (every pixel alpha strictly 0 or 255)
  3. Retro palette size within limit (default <= 32 unique opaque RGB colors)
  4. Native pixel-grid dimensions (multiples of 16 or 24, or exact --expected-size)
  5. Optional Unity .meta validation:
       - textureType == 8 (Sprite 2D and UI)
       - textureSettings.filterMode == 0 (FilterMode.Point)
       - mipmaps.enableMipMap == 0 (Generate Mip Maps = false)
       - Active platformSettings (DefaultTexturePlatform + any overridden: 1):
         textureCompression == 0 (Uncompressed)
       - spritePixelsToUnits matches category rule (64, 32, 24, or 16)

Exit codes:
  0 = all audited assets passed
  1 = one or more assets failed validation
  2 = CLI / path error
"""

from __future__ import annotations

import argparse
import json
from pathlib import Path
import re
import sys
from typing import Any

import numpy as np
from PIL import Image

VALID_DYING_HORIZON_PPUS = {16, 24, 32, 64}

CATEGORY_PPU: dict[str, int] = {
    "character": 64,
    "enemy": 64,
    "weapon": 32,
    "structure": 32,
    "tree": 24,
    "vegetation": 24,
    "tile": 16,
    "tile_hq": 32,
    "item": 16,
    "projectile": 16,
    "shadow": 16,
    "prop": 16,
}

CATEGORY_ALLOWED_PPUS: dict[str, set[int]] = {
    "character": {64},
    "enemy": {64},
    "weapon": {32},
    "structure": {32},
    "tree": {24, 32},
    "vegetation": {24, 32},
    "tile": {16, 32},
    "tile_hq": {32},
    "item": {16, 24},
    "projectile": {16},
    "shadow": {16},
    "prop": {16, 24, 32},
}


def infer_category_and_ppu(path: Path) -> tuple[str, set[int]]:
    """Infer Dying Horizon asset category and allowed PPU set from path & filename."""
    norm = path.as_posix().lower()
    name = path.stem.lower()

    if any(k in name for k in ("bullet", "muzzle", "projectile", "shell", "shadow")):
        return "projectile", {16}
    if "/items/" in norm or name.startswith("item_"):
        return "item", {16, 24}
    if (
        "/tilesets/" in norm
        or "/tiles_16x16/" in norm
        or "/tiles/" in norm
        or "ts_" in name
        or name.startswith("env_")
        or "_tile" in name
    ):
        return "tile", {16, 32}
    if any(k in name for k in ("palm", "pine", "dead_tree", "tree", "bush", "foliage")):
        return "tree", {24, 32}
    if "/weapons/" in norm or name.startswith("wpn_"):
        return "weapon", {32}
    if any(
        k in name
        for k in (
            "campfire",
            "shack",
            "rusted_car",
            "wrecked_car",
            "wrecked_boat",
            "military_tent",
            "tent",
            "abandoned_house",
            "house",
            "cabin",
            "bunker",
            "watchtower",
            "barricade",
            "barrel",
            "structure",
            "shelter",
        )
    ):
        return "structure", {32}
    if (
        "/enemies/" in norm
        or "/mutants/" in norm
        or "/characters/" in norm
        or "/personagens/" in norm
        or any(
            k in name
            for k in ("survivor", "zombie", "kraby", "birdie", "mutant", "brute", "walker", "runner", "player")
        )
    ):
        return "character_or_enemy", {64}
    if name.startswith("prop_"):
        return "prop", {16, 24, 32}
    return "unknown", VALID_DYING_HORIZON_PPUS


def parse_unity_texture_meta(meta_path: Path) -> dict[str, Any]:
    """
    Lightweight, zero-dependency parser for Unity 6 TextureImporter .meta YAML.
    Extracts textureType, enableMipMap, filterMode, spritePixelsToUnits, spriteMode,
    and platformSettings entries (buildTarget, textureCompression, overridden).
    """
    text = meta_path.read_text(encoding="utf-8", errors="replace")
    lines = text.splitlines()

    result: dict[str, Any] = {
        "is_texture_importer": False,
        "textureType": None,
        "enableMipMap": None,
        "filterMode": None,
        "spritePixelsToUnits": None,
        "spriteMode": None,
        "platformSettings": [],
    }

    in_importer = False
    section: str | None = None
    current_platform: dict[str, Any] | None = None

    for raw_line in lines:
        if not raw_line.strip() or raw_line.strip().startswith("#"):
            continue
        indent = len(raw_line) - len(raw_line.lstrip(" "))
        stripped = raw_line.strip()

        if indent == 0:
            if stripped == "TextureImporter:":
                in_importer = True
                result["is_texture_importer"] = True
                section = None
                continue
            elif in_importer:
                break

        if not in_importer:
            continue

        if indent == 2 and not stripped.startswith("- "):
            if current_platform is not None:
                result["platformSettings"].append(current_platform)
                current_platform = None

            if stripped.endswith(":"):
                section = stripped[:-1]
            else:
                section = None
                m = re.match(r"^([A-Za-z0-9_]+):\s*(.*)$", stripped)
                if m:
                    k, v = m.group(1), m.group(2).strip()
                    if k in {"textureType", "spriteMode"}:
                        try:
                            result[k] = int(v)
                        except ValueError:
                            pass
                    elif k == "spritePixelsToUnits":
                        try:
                            fv = float(v)
                            result[k] = int(fv) if fv.is_integer() else fv
                        except ValueError:
                            pass
        elif section == "mipmaps" and indent == 4:
            m = re.match(r"^enableMipMap:\s*(-?\d+)", stripped)
            if m:
                result["enableMipMap"] = int(m.group(1))
        elif section == "textureSettings" and indent == 4:
            m = re.match(r"^filterMode:\s*(-?\d+)", stripped)
            if m:
                result["filterMode"] = int(m.group(1))
        elif section == "platformSettings":
            if stripped.startswith("- "):
                if current_platform is not None:
                    result["platformSettings"].append(current_platform)
                current_platform = {}
                rest = stripped[2:].strip()
                m = re.match(r"^([A-Za-z0-9_]+):\s*(.*)$", rest)
                if m:
                    current_platform[m.group(1)] = m.group(2).strip()
            elif current_platform is not None and indent >= 4:
                m = re.match(r"^([A-Za-z0-9_]+):\s*(.*)$", stripped)
                if m:
                    k, v = m.group(1), m.group(2).strip()
                    if k in {"textureCompression", "overridden"}:
                        try:
                            current_platform[k] = int(v)
                        except ValueError:
                            current_platform[k] = v
                    else:
                        current_platform[k] = v

    if current_platform is not None:
        result["platformSettings"].append(current_platform)

    return result


def parse_expected_size(size_str: str | None) -> tuple[int, int] | None:
    if not size_str:
        return None
    m = re.match(r"^\s*(\d+)\s*[xX]\s*(\d+)\s*$", size_str)
    if not m:
        raise ValueError(f"Invalid --expected-size '{size_str}'. Use WxH (e.g. 32x32).")
    return (int(m.group(1)), int(m.group(2)))


def validate_single_asset(
    png_path: Path,
    max_colors: int = 32,
    allow_rgb_opaque: bool = False,
    expected_size: tuple[int, int] | None = None,
    check_meta: bool = False,
    require_meta: bool = False,
    category_override: str | None = None,
    expected_ppu_override: int | None = None,
    grid_units: tuple[int, ...] = (16, 24),
) -> dict[str, Any]:
    errors: list[str] = []
    warnings: list[str] = []

    info: dict[str, Any] = {
        "path": str(png_path),
        "passed": False,
        "errors": errors,
        "warnings": warnings,
        "metrics": {},
    }

    try:
        with Image.open(png_path) as im:
            fmt = im.format
            mode = im.mode
            w, h = im.size
            rgba = np.asarray(im.convert("RGBA"), dtype=np.uint8)
    except Exception as exc:
        errors.append(f"Failed to open PNG: {exc}")
        return info

    if fmt != "PNG":
        errors.append(f"Expected PNG format, got '{fmt}'.")

    if mode != "RGBA":
        if allow_rgb_opaque and mode == "RGB":
            warnings.append(f"Image mode is RGB (allowed via --allow-rgb-opaque); RGBA preferred.")
        else:
            errors.append(f"Expected RGBA PNG mode, got '{mode}'.")

    # Partial alpha check
    alpha = rgba[:, :, 3]
    partial_mask = (alpha > 0) & (alpha < 255)
    partial_count = int(np.sum(partial_mask))
    if partial_count > 0:
        ys, xs = np.where(partial_mask)
        sample_coords = [[int(x), int(y), int(alpha[y, x])] for y, x in list(zip(ys, xs))[:5]]
        errors.append(
            f"Found {partial_count} partial-alpha pixels (anti-aliased fringe). "
            f"Sample [x, y, alpha]: {sample_coords}"
        )

    # Unique opaque colors check
    opaque_rgb = rgba[:, :, :3][alpha == 255]
    unique_colors = int(len(np.unique(opaque_rgb, axis=0))) if len(opaque_rgb) > 0 else 0
    if unique_colors > max_colors:
        errors.append(
            f"Palette has {unique_colors} unique opaque colors, exceeding retro limit of {max_colors}."
        )

    # Dimensions check
    if expected_size is not None:
        if (w, h) != expected_size:
            errors.append(f"Dimensions {w}x{h} do not match expected {expected_size[0]}x{expected_size[1]}.")
    else:
        w_ok = any(w >= u and w % u == 0 for u in grid_units)
        h_ok = any(h >= u and h % u == 0 for u in grid_units)
        if not (w_ok and h_ok):
            errors.append(
                f"Dimensions {w}x{h} are not multiples of native Dying Horizon grid units {list(grid_units)}."
            )

    inferred_cat, inferred_ppus = infer_category_and_ppu(png_path)
    if expected_ppu_override is not None:
        expected_ppus = {expected_ppu_override}
        effective_cat = category_override or inferred_cat
    elif category_override is not None:
        expected_ppus = CATEGORY_ALLOWED_PPUS.get(category_override, {CATEGORY_PPU[category_override]})
        effective_cat = category_override
    else:
        expected_ppus = inferred_ppus
        effective_cat = inferred_cat

    info["metrics"] = {
        "format": fmt,
        "mode": mode,
        "width": w,
        "height": h,
        "partial_alpha_pixels": partial_count,
        "unique_opaque_colors": unique_colors,
        "inferred_category": effective_cat,
        "expected_ppu": sorted(expected_ppus),
    }

    # Unity .meta checks
    if check_meta or require_meta:
        meta_path = Path(f"{png_path}.meta")
        if not meta_path.is_file():
            if require_meta:
                errors.append(f"Missing required Unity .meta file: {meta_path}")
            else:
                warnings.append(f"No Unity .meta file found next to {png_path.name}; skipped meta checks.")
        else:
            meta = parse_unity_texture_meta(meta_path)
            info["meta"] = meta
            if not meta["is_texture_importer"]:
                errors.append(f"Unity .meta is not a TextureImporter: {meta_path}")
            else:
                if meta["textureType"] != 8:
                    errors.append(
                        f".meta textureType is {meta['textureType']} (expected 8 = Sprite 2D and UI)."
                    )
                if meta["filterMode"] != 0:
                    errors.append(
                        f".meta filterMode is {meta['filterMode']} (expected 0 = FilterMode.Point)."
                    )
                if meta["enableMipMap"] != 0:
                    errors.append(
                        f".meta enableMipMap is {meta['enableMipMap']} (expected 0 = false)."
                    )
                ppu = meta["spritePixelsToUnits"]
                if ppu not in expected_ppus:
                    errors.append(
                        f".meta spritePixelsToUnits is {ppu} (expected one of {sorted(expected_ppus)} for category '{effective_cat}')."
                    )

                active_platforms = [
                    ps
                    for ps in meta["platformSettings"]
                    if ps.get("buildTarget") == "DefaultTexturePlatform" or ps.get("overridden") == 1
                ]
                if not active_platforms:
                    warnings.append(".meta has no DefaultTexturePlatform entry in platformSettings.")
                for ps in active_platforms:
                    if ps.get("textureCompression") != 0:
                        errors.append(
                            f".meta platform '{ps.get('buildTarget')}' has textureCompression={ps.get('textureCompression')} "
                            "(expected 0 = Uncompressed)."
                        )

    info["passed"] = len(errors) == 0
    return info


def collect_png_files(target: Path, recursive: bool = True) -> list[Path]:
    if target.is_file():
        return [target]
    if target.is_dir():
        pattern = "**/*.png" if recursive else "*.png"
        return sorted(p for p in target.glob(pattern) if p.is_file())
    raise FileNotFoundError(f"Target path does not exist: {target}")


def format_human_report(summary: dict[str, Any]) -> str:
    lines: list[str] = []
    lines.append(
        f"Dying Horizon Pixel QA: {summary['passed_count']}/{summary['total_files']} passed, "
        f"{summary['failed_count']} failed, {summary['warning_count']} warnings"
    )
    lines.append("-" * 78)
    for item in summary["results"]:
        status = "PASS" if item["passed"] else "FAIL"
        m = item.get("metrics", {})
        dim = f"{m.get('width', '?')}x{m.get('height', '?')}"
        cols = m.get("unique_opaque_colors", "?")
        lines.append(f"[{status}] {item['path']} ({dim}, colors={cols}, mode={m.get('mode', '?')})")
        for err in item["errors"]:
            lines.append(f"   ERROR: {err}")
        for warn in item["warnings"]:
            lines.append(f"   WARN:  {warn}")
    return "\n".join(lines)


def build_parser() -> argparse.ArgumentParser:
    p = argparse.ArgumentParser(
        description="Audit PNG pixel-art sprites and Unity .meta files against Dying Horizon rules."
    )
    p.add_argument(
        "target",
        nargs="?",
        type=Path,
        default=None,
        help="PNG file or directory to audit (alternative to --path).",
    )
    p.add_argument(
        "--path",
        type=Path,
        default=None,
        help="PNG file or directory to audit.",
    )
    p.add_argument("--recursive", action="store_true", help="Recurse into subdirectories (default behavior).")
    p.add_argument("--no-recursive", action="store_true", help="Do not recurse into subdirectories.")
    p.add_argument(
        "--max-colors",
        type=int,
        default=32,
        help="Maximum allowed unique opaque RGB colors per asset (default: 32).",
    )
    p.add_argument(
        "--allow-rgb-opaque",
        action="store_true",
        help="Allow RGB PNG mode (warn instead of error) for opaque tiles.",
    )
    p.add_argument(
        "--expected-size",
        default=None,
        help="Require exact WxH dimensions (e.g. 32x32, 64x64).",
    )
    p.add_argument(
        "--check-meta",
        action="store_true",
        help="Validate sibling Unity .meta files when present.",
    )
    p.add_argument(
        "--require-meta",
        action="store_true",
        help="Fail if sibling Unity .meta file is missing (implies --check-meta).",
    )
    p.add_argument(
        "--category",
        choices=sorted(CATEGORY_PPU.keys()),
        default=None,
        help="Override inferred category for PPU validation.",
    )
    p.add_argument(
        "--expected-ppu",
        type=int,
        default=None,
        help="Override expected Unity spritePixelsToUnits explicitly.",
    )
    p.add_argument(
        "--strict-warnings",
        action="store_true",
        help="Exit non-zero if any warnings are emitted.",
    )
    p.add_argument(
        "--format",
        choices=["human", "json"],
        default="human",
        help="Output format on stdout (default: human).",
    )
    p.add_argument(
        "--json-out",
        type=Path,
        default=None,
        help="Optional path to save full JSON audit report.",
    )
    return p


def main(argv: list[str] | None = None) -> int:
    parser = build_parser()
    args = parser.parse_args(argv)

    target_path = args.path or args.target
    if target_path is None:
        parser.error("Provide a target path positionally or via --path.")

    try:
        expected_size = parse_expected_size(args.expected_size)
        files = collect_png_files(target_path, recursive=not args.no_recursive)
    except Exception as exc:
        print(f"Error: {exc}", file=sys.stderr)
        return 2

    if not files:
        print(f"Error: No PNG files found at {target_path}", file=sys.stderr)
        return 2

    results = [
        validate_single_asset(
            png_path=f,
            max_colors=args.max_colors,
            allow_rgb_opaque=args.allow_rgb_opaque,
            expected_size=expected_size,
            check_meta=args.check_meta,
            require_meta=args.require_meta,
            category_override=args.category,
            expected_ppu_override=args.expected_ppu,
        )
        for f in files
    ]

    passed_count = sum(1 for r in results if r["passed"])
    failed_count = len(results) - passed_count
    warning_count = sum(len(r["warnings"]) for r in results)

    summary = {
        "target": str(target_path),
        "total_files": len(results),
        "passed_count": passed_count,
        "failed_count": failed_count,
        "warning_count": warning_count,
        "all_passed": failed_count == 0 and (not args.strict_warnings or warning_count == 0),
        "results": results,
    }

    if args.json_out:
        args.json_out.parent.mkdir(parents=True, exist_ok=True)
        args.json_out.write_text(json.dumps(summary, indent=2), encoding="utf-8")

    if args.format == "json":
        print(json.dumps(summary, indent=2))
    else:
        print(format_human_report(summary))

    return 0 if summary["all_passed"] else 1


if __name__ == "__main__":
    sys.exit(main())
