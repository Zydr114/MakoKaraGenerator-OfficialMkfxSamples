#!/usr/bin/env python3
"""Generate 8 cinematic, procedural noise-based 1280x720 PNG preview backgrounds
designed for showcasing MakoKaraGenerator karaoke lyric visual effects.

Each backdrop keeps high lyric readability across the center horizontal band while
giving edges, clouds, lighting, and atmosphere rich anime-MV / painted depth.

Outputs are written to assets/preview-backgrounds/*.png with TPDF dithering to
eliminate 8-bit gradient banding.
"""

from __future__ import annotations

import math
import time
from pathlib import Path
from typing import Callable

import cv2
import numpy as np
from PIL import Image

WIDTH = 1280
HEIGHT = 720
ROOT = Path(__file__).resolve().parent.parent
OUT_DIR = ROOT / "assets" / "preview-backgrounds"


# ---------------------------------------------------------------------------
# Color & tone utilities (linear RGB <-> sRGB, dithering, metrics)
# ---------------------------------------------------------------------------

def hex_to_linear(hex_color: str) -> np.ndarray:
    h = hex_color.lstrip("#")
    srgb = np.array([int(h[i:i + 2], 16) / 255.0 for i in (0, 2, 4)], dtype=np.float32)
    return srgb_to_linear(srgb)


def srgb_to_linear(c: np.ndarray) -> np.ndarray:
    return np.where(c <= 0.04045, c / 12.92, np.power(np.clip((c + 0.055) / 1.055, 0.0, 1.0), 2.4)).astype(np.float32)


def linear_to_srgb(c: np.ndarray) -> np.ndarray:
    c = np.clip(c, 0.0, 1.0)
    return np.where(c <= 0.0031308, c * 12.92, 1.055 * np.power(c, 1.0 / 2.4) - 0.055).astype(np.float32)


def smoothstep(edge0: float, edge1: float, x: np.ndarray) -> np.ndarray:
    t = np.clip((x - edge0) / max(edge1 - edge0, 1e-6), 0.0, 1.0)
    return t * t * (3.0 - 2.0 * t)


def mix(a: np.ndarray, b: np.ndarray, t: np.ndarray | float) -> np.ndarray:
    return a * (1.0 - t) + b * t


def aces_filmic(x: np.ndarray) -> np.ndarray:
    """Gentle filmic tone curve for luminous highlights without harsh clipping."""
    x = np.maximum(x, 0.0)
    a, b, c, d, e = 2.51, 0.03, 2.43, 0.59, 0.14
    return np.clip((x * (a * x + b)) / (x * (c * x + d) + e), 0.0, 1.0)


def soft_gradient_vertical(y_norm: np.ndarray, stops: list[tuple[float, str]]) -> np.ndarray:
    """Evaluate a multi-stop vertical gradient in linear RGB."""
    colors = [hex_to_linear(s[1]) for s in stops]
    positions = [s[0] for s in stops]
    out = np.empty((*y_norm.shape, 3), dtype=np.float32)
    out[:] = colors[0]
    for i in range(len(stops) - 1):
        p0, p1 = positions[i], positions[i + 1]
        t = smoothstep(p0, p1, y_norm)[..., None]
        mask = (y_norm >= p0) & (y_norm <= p1)
        seg = mix(colors[i], colors[i + 1], t)
        out = np.where(mask[..., None], seg, out)
    out = np.where((y_norm > positions[-1])[..., None], colors[-1], out)
    return out


def make_grid(w: int = WIDTH, h: int = HEIGHT) -> tuple[np.ndarray, np.ndarray, np.ndarray, np.ndarray]:
    """Return normalized x, y in [0,1] and aspect-corrected ax, ay (y in [0,1], x in [0, w/h])."""
    xs = np.linspace(0.0, 1.0, w, dtype=np.float32)
    ys = np.linspace(0.0, 1.0, h, dtype=np.float32)
    x, y = np.meshgrid(xs, ys)
    aspect = w / h
    return x, y, x * aspect, y


def center_lyric_mask(x: np.ndarray, y: np.ndarray, rx: float = 0.44, ry: float = 0.19, soft: float = 0.22) -> np.ndarray:
    """Smooth elliptical mask centered at (0.5, 0.50); 1 inside center band, 0 outside."""
    dx = (x - 0.5) / rx
    dy = (y - 0.50) / ry
    d = np.sqrt(dx * dx + dy * dy + 1e-6)
    return 1.0 - smoothstep(1.0 - soft, 1.0 + soft * 2.2, d)


def apply_vignette(img: np.ndarray, x: np.ndarray, y: np.ndarray, strength: float = 0.36, power: float = 2.0) -> np.ndarray:
    dx = (x - 0.5) * 1.12
    dy = (y - 0.5) * 1.24
    r = np.sqrt(dx * dx + dy * dy)
    vig = 1.0 - strength * np.clip(np.power(r / 0.88, power), 0.0, 1.0)
    return img * vig[..., None]


def add_dither_and_save(img_linear: np.ndarray, path: Path, rng: np.random.Generator,
                        use_aces: bool = False, exposure: float = 1.0,
                        dither_amp: float = 0.85, srgb_grain: float = 0.0) -> dict:
    """Convert linear RGB -> sRGB uint8 with optional subtle cinema grain & TPDF dithering."""
    lin = img_linear * exposure
    if use_aces:
        lin = aces_filmic(lin)
    srgb = linear_to_srgb(np.clip(lin, 0.0, 1.0)) * 255.0

    # Applying subtle grain in sRGB domain keeps shadows velvety & natural (never harsh static!)
    if srgb_grain > 0.0:
        g = rng.standard_normal((srgb.shape[0], srgb.shape[1]), dtype=np.float32)
        g = gaussian_blur(g, 0.55)
        srgb += (g * srgb_grain)[..., None]

    # Triangular PDF dither eliminates 8-bit sky/cloud banding completely
    d1 = rng.random(srgb.shape, dtype=np.float32)
    d2 = rng.random(srgb.shape, dtype=np.float32)
    tpdf = (d1 - d2) * dither_amp
    out_u8 = np.clip(np.rint(srgb + tpdf), 0, 255).astype(np.uint8)

    path.parent.mkdir(parents=True, exist_ok=True)
    Image.fromarray(out_u8, mode="RGB").save(path, format="PNG", optimize=True, compress_level=6)

    # Compute center horizontal lyric-band luminance (y: 35%-65%, x: 15%-85%)
    srgb01 = out_u8.astype(np.float32) / 255.0
    lum = 0.2126 * srgb01[..., 0] + 0.7152 * srgb01[..., 1] + 0.0722 * srgb01[..., 2]
    band = lum[int(HEIGHT * 0.35):int(HEIGHT * 0.65), int(WIDTH * 0.15):int(WIDTH * 0.85)]
    return {
        "file": str(path),
        "size": f"{out_u8.shape[1]}x{out_u8.shape[0]}",
        "center_lum_01": float(band.mean()),
        "center_lum_255": float(band.mean() * 255.0),
        "center_std_255": float(band.std() * 255.0),
        "center_p95_255": float(np.percentile(band, 95) * 255.0),
        "overall_lum_255": float(lum.mean() * 255.0),
    }


def gaussian_blur(arr: np.ndarray, sigma: float) -> np.ndarray:
    if sigma <= 0.1:
        return arr
    return cv2.GaussianBlur(arr, (0, 0), sigmaX=sigma, sigmaY=sigma, borderType=cv2.BORDER_REFLECT101)


def upscale_cubic(arr: np.ndarray, w: int = WIDTH, h: int = HEIGHT) -> np.ndarray:
    return cv2.resize(arr, (w, h), interpolation=cv2.INTER_CUBIC)


# ---------------------------------------------------------------------------
# Vectorized 2D Gradient (Perlin) Noise, fBM, Domain Warping, Worley Caustics
# ---------------------------------------------------------------------------

def _fade(t: np.ndarray) -> np.ndarray:
    return t * t * t * (t * (t * 6.0 - 15.0) + 10.0)


def perlin2d(px: np.ndarray, py: np.ndarray, seed: int = 0) -> np.ndarray:
    """Smooth 2D Perlin gradient noise returning roughly [-0.75, 0.75]."""
    rng = np.random.default_rng(seed)
    table_size = 256
    perm = np.arange(table_size, dtype=np.int32)
    rng.shuffle(perm)
    perm = np.concatenate([perm, perm])
    angles = rng.uniform(0.0, 2.0 * math.pi, size=table_size).astype(np.float32)
    gx_tbl = np.cos(angles)
    gy_tbl = np.sin(angles)

    x0 = np.floor(px).astype(np.int32)
    y0 = np.floor(py).astype(np.int32)
    fx = (px - x0).astype(np.float32)
    fy = (py - y0).astype(np.float32)

    xi = x0 & 255
    yi = y0 & 255

    u = _fade(fx)
    v = _fade(fy)

    aa = perm[perm[xi] + yi] & 255
    ab = perm[perm[xi] + yi + 1] & 255
    ba = perm[perm[xi + 1] + yi] & 255
    bb = perm[perm[xi + 1] + yi + 1] & 255

    n00 = gx_tbl[aa] * fx + gy_tbl[aa] * fy
    n10 = gx_tbl[ba] * (fx - 1.0) + gy_tbl[ba] * fy
    n01 = gx_tbl[ab] * fx + gy_tbl[ab] * (fy - 1.0)
    n11 = gx_tbl[bb] * (fx - 1.0) + gy_tbl[bb] * (fy - 1.0)

    nx0 = n00 + u * (n10 - n00)
    nx1 = n01 + u * (n11 - n01)
    return nx0 + v * (nx1 - nx0)


def fbm2d(px: np.ndarray, py: np.ndarray, octaves: int = 5, lacunarity: float = 2.05,
          gain: float = 0.5, seed: int = 0) -> np.ndarray:
    """Multi-octave Perlin fBM normalized roughly to [-1, 1]."""
    total = np.zeros_like(px, dtype=np.float32)
    amp = 0.5
    freq = 1.0
    norm = 0.0
    c, s = math.cos(0.52), math.sin(0.52)
    rx, ry = px.astype(np.float32), py.astype(np.float32)
    for i in range(octaves):
        total += amp * perlin2d(rx * freq + i * 17.3, ry * freq - i * 11.7, seed + i * 97)
        norm += amp
        amp *= gain
        freq *= lacunarity
        nx = c * rx - s * ry
        ny = s * rx + c * ry
        rx, ry = nx, ny
    return np.clip(total / max(norm * 0.72, 1e-6), -1.2, 1.2)


def fbm01(px: np.ndarray, py: np.ndarray, octaves: int = 5, lacunarity: float = 2.05,
          gain: float = 0.5, seed: int = 0) -> np.ndarray:
    return np.clip(fbm2d(px, py, octaves, lacunarity, gain, seed) * 0.5 + 0.5, 0.0, 1.0)


def ridged_fbm(px: np.ndarray, py: np.ndarray, octaves: int = 4, lacunarity: float = 2.1,
               gain: float = 0.52, seed: int = 0) -> np.ndarray:
    total = np.zeros_like(px, dtype=np.float32)
    amp = 0.5
    freq = 1.0
    norm = 0.0
    c, s = math.cos(0.45), math.sin(0.45)
    rx, ry = px.astype(np.float32), py.astype(np.float32)
    for i in range(octaves):
        n = 1.0 - np.abs(perlin2d(rx * freq + i * 13.1, ry * freq + i * 7.9, seed + i * 61))
        n = n * n
        total += amp * n
        norm += amp
        amp *= gain
        freq *= lacunarity
        nx = c * rx - s * ry
        ny = s * rx + c * ry
        rx, ry = nx, ny
    return np.clip(total / max(norm, 1e-6), 0.0, 1.0)


def domain_warp_fbm(px: np.ndarray, py: np.ndarray, warp1: float = 0.9, warp2: float = 0.55,
                    octaves: int = 5, seed: int = 0) -> tuple[np.ndarray, np.ndarray, np.ndarray]:
    """Double domain-warped fBM returning (value in [0,1], q magnitude, r magnitude)."""
    qx = fbm2d(px, py, octaves=3, seed=seed + 11)
    qy = fbm2d(px + 5.2, py + 1.3, octaves=3, seed=seed + 23)

    rx = fbm2d(px + warp1 * qx + 1.7, py + warp1 * qy + 9.2, octaves=3, seed=seed + 37)
    ry = fbm2d(px + warp1 * qx + 8.3, py + warp1 * qy + 2.8, octaves=3, seed=seed + 53)

    val = fbm01(px + warp2 * rx, py + warp2 * ry, octaves=octaves, seed=seed + 71)
    q_mag = np.sqrt(qx * qx + qy * qy)
    r_mag = np.sqrt(rx * rx + ry * ry)
    return val, np.clip(q_mag, 0.0, 1.5), np.clip(r_mag, 0.0, 1.5)


def worley_edges(px: np.ndarray, py: np.ndarray, period_x: int = 12, period_y: int = 7,
                 jitter: float = 0.88, seed: int = 0) -> np.ndarray:
    """Compute smooth Voronoi F2 - F1 edge metric (0 on bright caustic ridge, ~0.7 inside cell)."""
    rng = np.random.default_rng(seed)
    pts_x = rng.uniform(0.5 - 0.5 * jitter, 0.5 + 0.5 * jitter, size=(period_y + 4, period_x + 4)).astype(np.float32)
    pts_y = rng.uniform(0.5 - 0.5 * jitter, 0.5 + 0.5 * jitter, size=(period_y + 4, period_x + 4)).astype(np.float32)

    sx = px * period_x
    sy = py * period_y
    ix = np.floor(sx).astype(np.int32)
    iy = np.floor(sy).astype(np.int32)

    f1 = np.full(px.shape, 1e6, dtype=np.float32)
    f2 = np.full(px.shape, 1e6, dtype=np.float32)

    for dy in (-1, 0, 1):
        for dx in (-1, 0, 1):
            cx = ix + dx
            cy = iy + dy
            gx = np.mod(cx, period_x) + 2
            gy = np.mod(cy, period_y) + 2
            fx = cx + pts_x[gy, gx]
            fy = cy + pts_y[gy, gx]
            dist = np.sqrt((sx - fx) ** 2 + (sy - fy) ** 2)
            m1 = dist < f1
            f2 = np.where(m1, f1, np.minimum(f2, dist))
            f1 = np.where(m1, dist, f1)

    return f2 - f1


def scatter_bokeh(canvas: np.ndarray, rng: np.random.Generator, count: int,
                  color_fn: Callable[[np.random.Generator], np.ndarray],
                  pos_fn: Callable[[np.random.Generator], tuple[float, float]],
                  r_range: tuple[float, float], alpha_range: tuple[float, float],
                  softness: float = 0.55, ring_bias: float = 0.16,
                  gaussian_mode: bool = False) -> np.ndarray:
    """Paint soft photographic bokeh discs (or pure smooth Gaussian glow orbs) into linear RGB."""
    h, w = canvas.shape[:2]
    out = canvas.copy()
    for _ in range(count):
        cx_n, cy_n = pos_fn(rng)
        r = float(rng.uniform(*r_range))
        alpha = float(rng.uniform(*alpha_range))
        color = color_fn(rng)

        cx = cx_n * w
        cy = cy_n * h
        pad = int(r * (3.2 if gaussian_mode else 2.2)) + 4
        x0 = max(0, int(cx) - pad)
        x1 = min(w, int(cx) + pad + 1)
        y0 = max(0, int(cy) - pad)
        y1 = min(h, int(cy) + pad + 1)
        if x1 <= x0 or y1 <= y0:
            continue

        yy, xx = np.ogrid[y0:y1, x0:x1]
        d = np.sqrt((xx - cx) ** 2 + (yy - cy) ** 2) / max(r, 1.0)
        if gaussian_mode:
            wgt = (np.exp(-(d * d) * 1.8) * 0.72 + np.exp(-(d * d) * 0.55) * 0.28) * alpha
        else:
            disc = 1.0 - smoothstep(1.0 - softness, 1.15, d)
            rim = np.exp(-((d - 0.80) / 0.20) ** 2) * ring_bias
            glow = np.exp(-(d * d) * 0.9) * 0.24
            wgt = np.clip(disc * (0.68 + rim) + glow, 0.0, 1.15) * alpha
        out[y0:y1, x0:x1] += wgt[..., None] * color[None, None, :]
    return out


def scatter_stars(canvas: np.ndarray, rng: np.random.Generator, count: int,
                  y_max: float = 0.78, center_avoid: float = 0.65,
                  tint_palette: list[str] | None = None, halo_count: int = 12) -> np.ndarray:
    """Add crisp multi-scale starfield with properly unclipped circular glow halos."""
    h, w = canvas.shape[:2]
    out = canvas.copy()
    if tint_palette is None:
        tint_palette = ["#dfeaff", "#ffffff", "#fff2db", "#cfe0ff", "#e8dfff"]
    tints = [hex_to_linear(c) for c in tint_palette]

    for _ in range(count):
        xn = float(rng.uniform(0.0, 1.0))
        yn = float(rng.uniform(0.0, 1.0) ** 1.15 * y_max)
        cdx = (xn - 0.5) / 0.38
        cdy = (yn - 0.50) / 0.17
        if math.sqrt(cdx * cdx + cdy * cdy) < 1.0 and rng.random() < center_avoid:
            continue

        x = xn * (w - 1)
        y = yn * (h - 1)
        bright = float(rng.uniform(0.0, 1.0) ** 3.8)
        amp = 0.08 + bright * 1.15
        tint = tints[int(rng.integers(0, len(tints)))]
        sigma2 = 0.42 if bright < 0.65 else 0.92
        pad = 6 if bright < 0.65 else 10

        ix0 = max(0, int(x) - pad)
        ix1 = min(w, int(x) + pad + 1)
        iy0 = max(0, int(y) - pad)
        iy1 = min(h, int(y) + pad + 1)
        yy, xx = np.ogrid[iy0:iy1, ix0:ix1]
        d2 = (xx - x) ** 2 + (yy - y) ** 2
        core = np.exp(-d2 / sigma2)
        horiz_fade = 1.0 - max(0.0, (yn - 0.55) / 0.45) * 0.65
        out[iy0:iy1, ix0:ix1] += (core * amp * horiz_fade)[..., None] * tint

    # Distinct outer hero stars with wide unclipped silky optical halos
    for _ in range(halo_count):
        for _try in range(10):
            xn = float(rng.uniform(0.04, 0.96))
            yn = float(rng.uniform(0.04, 0.68))
            if abs(yn - 0.50) > 0.15 or abs(xn - 0.50) > 0.35:
                break
        x = xn * (w - 1)
        y = yn * (h - 1)
        tint = tints[int(rng.integers(0, len(tints)))]
        amp = float(rng.uniform(0.42, 0.85))
        pad = 32  # wide enough that exp(-32^2 / 65) < 1.5e-7 -> zero box edges!
        ix0 = max(0, int(x) - pad)
        ix1 = min(w, int(x) + pad + 1)
        iy0 = max(0, int(y) - pad)
        iy1 = min(h, int(y) + pad + 1)
        yy, xx = np.ogrid[iy0:iy1, ix0:ix1]
        d2 = (xx - x) ** 2 + (yy - y) ** 2
        star = np.exp(-d2 / 0.95) * 1.15 + np.exp(-d2 / 14.0) * 0.20 + np.exp(-d2 / 64.0) * 0.055
        out[iy0:iy1, ix0:ix1] += (star * amp)[..., None] * tint
    return out


# ---------------------------------------------------------------------------
# 1. cloud-twilight.png
# ---------------------------------------------------------------------------

def gen_cloud_twilight(path: Path) -> dict:
    rng = np.random.default_rng(101)
    x, y, ax, ay = make_grid()

    # Deep indigo-to-plum twilight sky with dusky rose horizon
    sky = soft_gradient_vertical(y, [
        (0.00, "#090f24"),
        (0.28, "#151837"),
        (0.54, "#241c3c"),
        (0.76, "#3b2540"),
        (1.00, "#4c2c40"),
    ])

    glow_l = np.exp(-(((x - 0.18) / 0.36) ** 2 + ((y - 0.86) / 0.24) ** 2))
    glow_r = np.exp(-(((x - 0.84) / 0.38) ** 2 + ((y - 0.84) / 0.24) ** 2))
    sky += glow_l[..., None] * hex_to_linear("#ba5b4c") * 0.26
    sky += glow_r[..., None] * hex_to_linear("#9e5266") * 0.18

    sky = scatter_stars(sky, rng, count=210, y_max=0.44, center_avoid=0.95, halo_count=4)

    hx, hy, hax, hay = make_grid(WIDTH // 2, HEIGHT // 2)
    c_val_h, q_h, _ = domain_warp_fbm(hax * 2.3 + 1.4, hay * 3.1 + 0.8, warp1=0.78, warp2=0.48, octaves=5, seed=109)
    c_puff_h = fbm01(hax * 4.8 + 0.9, hay * 5.6 - 0.4, octaves=4, seed=127)
    c_hi_h, _, _ = domain_warp_fbm(hax * 3.1 + 4.1, hay * 4.8 - 0.6, warp1=0.72, warp2=0.40, octaves=4, seed=131)

    c_val = upscale_cubic(c_val_h)
    c_puff = upscale_cubic(c_puff_h)
    c_hi = upscale_cubic(c_hi_h)
    c_q = upscale_cubic(q_h)

    # Combine broad billowing domain-warped mass with sculpted cumulus puff octaves
    fine = fbm2d(ax * 9.5, ay * 12.0, octaves=3, seed=149) * 0.042
    cloud_shape = np.clip(c_val * 0.72 + c_puff * 0.28 + fine, 0.0, 1.0)

    # Sculpted cumulus bottom bank + soft high wisps + calm middle lyric valley
    bottom_env = smoothstep(0.51, 0.88, y + (c_q - 0.5) * 0.09)
    top_env = (1.0 - smoothstep(0.05, 0.39, y - (c_hi - 0.5) * 0.08)) * 0.80
    center_calm = center_lyric_mask(x, y, rx=0.48, ry=0.17, soft=0.30)

    low_field = cloud_shape * bottom_env
    low_density = smoothstep(0.28, 0.64, cloud_shape) * bottom_env

    # Soft finite-difference lighting normal for warm rose-amber cloud tops
    low_smooth = gaussian_blur(low_field, 2.2)
    gy = np.gradient(low_smooth, axis=0)
    gx = np.gradient(low_smooth, axis=1)
    rim_edge = np.clip(-gy * 32.0 + gx * 6.0, 0.0, 1.0) * smoothstep(0.46, 0.86, y)
    rim_crest = smoothstep(0.30, 0.50, cloud_shape) * (1.0 - smoothstep(0.54, 0.78, cloud_shape)) * bottom_env
    rim_light = np.clip(rim_crest * 0.82 + rim_edge * 0.78, 0.0, 1.0)

    low_shadow_col = hex_to_linear("#161529")
    low_mid_col = hex_to_linear("#312542")
    low_rim_rose = hex_to_linear("#d47276")
    low_rim_amber = hex_to_linear("#eea26c")
    rim_col = mix(low_rim_rose, low_rim_amber, np.clip(1.0 - np.abs(x - 0.22) * 1.15, 0.0, 1.0)[..., None])

    cloud_col = mix(low_shadow_col, low_mid_col, smoothstep(0.34, 0.76, cloud_shape)[..., None])
    cloud_col = mix(cloud_col, rim_col, (rim_light * 0.56)[..., None] * (0.65 + 0.35 * (1.0 - center_calm[..., None])))
    cloud_col *= (1.0 - smoothstep(0.76, 1.0, y) * 0.42)[..., None]

    # Upper wispy stratocumulus catching faint rose-lavender twilight
    hi_density = smoothstep(0.40, 0.78, c_hi) * top_env * (1.0 - center_calm * 0.65)
    hi_col = mix(hex_to_linear("#1f2345"), hex_to_linear("#7b5272"), smoothstep(0.14, 0.42, y)[..., None])
    hi_rim = smoothstep(0.42, 0.62, c_hi) * (1.0 - smoothstep(0.64, 0.80, c_hi)) * top_env
    hi_col += hi_rim[..., None] * hex_to_linear("#c77886") * 0.22

    img = mix(sky, hi_col, (hi_density * 0.72)[..., None])
    img = mix(img, cloud_col, np.clip(low_density * 0.94, 0.0, 0.95)[..., None])

    # Gentle atmospheric horizon mist
    haze = np.exp(-((y - 0.56) / 0.16) ** 2) * 0.09
    img = mix(img, hex_to_linear("#261d3a"), np.clip(haze, 0.0, 0.14)[..., None])
    img *= (1.0 - center_calm * 0.24)[..., None]

    img = apply_vignette(img, x, y, strength=0.34, power=2.0)
    return add_dither_and_save(img, path, rng, use_aces=False, exposure=1.02, srgb_grain=0.9)


# ---------------------------------------------------------------------------
# 2. nebula-deep.png
# ---------------------------------------------------------------------------

def gen_nebula_deep(path: Path) -> dict:
    rng = np.random.default_rng(202)
    x, y, ax, ay = make_grid()

    base = soft_gradient_vertical(y, [
        (0.00, "#040610"),
        (0.50, "#060b18"),
        (1.00, "#050712"),
    ])

    hx, hy, hax, hay = make_grid(WIDTH // 2, HEIGHT // 2)
    ang = -0.44
    ca, sa = math.cos(ang), math.sin(ang)
    rx = (hax - 0.88) * ca - (hay - 0.50) * sa
    ry = (hax - 0.88) * sa + (hay - 0.50) * ca

    neb_a_h, q_a, r_a = domain_warp_fbm(rx * 1.65 + 2.3, ry * 2.15 + 0.8, warp1=1.08, warp2=0.68, octaves=5, seed=211)
    neb_b_h, _, _ = domain_warp_fbm(rx * 2.2 - 1.4, ry * 2.8 + 3.1, warp1=0.95, warp2=0.58, octaves=5, seed=229)
    dust_h = ridged_fbm(rx * 2.5 + 0.9, ry * 3.1 - 1.7, octaves=4, seed=241)

    neb_a = upscale_cubic(neb_a_h)
    neb_b = upscale_cubic(neb_b_h)
    neb_q = upscale_cubic(q_a)
    neb_r = upscale_cubic(r_a)
    dust = upscale_cubic(dust_h)

    band_env = np.exp(-(((y - 0.50) + (x - 0.50) * 0.48) / 0.46) ** 2)
    outer_frame = 1.0 - center_lyric_mask(x, y, rx=0.41, ry=0.18, soft=0.35)
    wing_l = np.exp(-(((x - 0.16) / 0.35) ** 2 + ((y - 0.72) / 0.37) ** 2))
    wing_r = np.exp(-(((x - 0.84) / 0.34) ** 2 + ((y - 0.28) / 0.36) ** 2))
    wing_tr = np.exp(-(((x - 0.78) / 0.30) ** 2 + ((y - 0.78) / 0.30) ** 2))
    wing_tl = np.exp(-(((x - 0.20) / 0.28) ** 2 + ((y - 0.22) / 0.28) ** 2))

    teal_mask = smoothstep(0.30, 0.76, neb_a) * (0.26 * band_env + 0.82 * wing_l + 0.52 * wing_r)
    violet_mask = smoothstep(0.35, 0.82, neb_b) * (0.20 * band_env + 0.84 * wing_r + 0.48 * wing_tl + 0.42 * wing_tr)
    edge_ion = smoothstep(0.46, 0.64, neb_a) * (1.0 - smoothstep(0.67, 0.85, neb_a)) * (wing_l + wing_r * 0.8)

    dust_carve = 1.0 - smoothstep(0.55, 0.88, dust) * 0.64

    # Richer saturated cosmic teal & sapphire-cyan on left wing, violet-magenta on right
    teal_col = mix(hex_to_linear("#0b3b5c"), hex_to_linear("#1c8da0"), np.clip(neb_q, 0.0, 1.0)[..., None])
    violet_col = mix(hex_to_linear("#3b1c63"), hex_to_linear("#883882"), np.clip(neb_r * 0.85, 0.0, 1.0)[..., None])
    ion_col = hex_to_linear("#c4698a")

    img = base.copy()
    img += teal_col * (teal_mask * dust_carve * 0.82)[..., None]
    img += violet_col * (violet_mask * dust_carve * 0.74)[..., None]
    img += ion_col * (edge_ion * dust_carve * 0.24)[..., None]

    knot1 = np.exp(-(((x - 0.14) / 0.19) ** 2 + ((y - 0.76) / 0.20) ** 2)) * smoothstep(0.42, 0.85, neb_a)
    knot2 = np.exp(-(((x - 0.86) / 0.20) ** 2 + ((y - 0.24) / 0.22) ** 2)) * smoothstep(0.42, 0.85, neb_b)
    img += knot1[..., None] * hex_to_linear("#2ec0d4") * 0.26
    img += knot2[..., None] * hex_to_linear("#b35cae") * 0.26

    img *= (0.44 + 0.56 * outer_frame)[..., None]

    img = scatter_stars(img, rng, count=900, y_max=1.0, center_avoid=0.76,
                        tint_palette=["#e2eeff", "#ffffff", "#ffe8cf", "#bfd8ff", "#f3dcff"],
                        halo_count=14)

    img = apply_vignette(img, x, y, strength=0.30, power=2.0)
    return add_dither_and_save(img, path, rng, use_aces=True, exposure=1.20, srgb_grain=0.7)


# ---------------------------------------------------------------------------
# 3. sunbeam-mist.png
# ---------------------------------------------------------------------------

def gen_sunbeam_mist(path: Path) -> dict:
    rng = np.random.default_rng(303)
    x, y, ax, ay = make_grid()

    base = soft_gradient_vertical(y, [
        (0.00, "#0b191d"),
        (0.32, "#112529"),
        (0.64, "#0d1f21"),
        (1.00, "#081416"),
    ])

    hx, hy, hax, hay = make_grid(WIDTH // 2, HEIGHT // 2)
    mist_a_h, _, _ = domain_warp_fbm(hax * 2.1 + 0.8, hay * 2.6 + 1.1, warp1=0.88, warp2=0.52, octaves=5, seed=311)
    mist_b_h, _, _ = domain_warp_fbm(hax * 3.4 - 2.0, hay * 2.0 + 4.3, warp1=0.72, warp2=0.45, octaves=4, seed=337)
    canopy_h, _, _ = domain_warp_fbm(hax * 2.8 + 3.2, hay * 2.5 - 0.7, warp1=0.92, warp2=0.58, octaves=4, seed=353)

    mist_a = upscale_cubic(mist_a_h)
    mist_b = upscale_cubic(mist_b_h)
    canopy = upscale_cubic(canopy_h)

    # Rich drifting emerald-slate mist strata
    low_mist = smoothstep(0.50, 1.0, y) * smoothstep(0.24, 0.78, mist_a)
    mid_mist = np.exp(-((y - 0.50) / 0.34) ** 2) * smoothstep(0.26, 0.86, mist_b)
    base = mix(base, hex_to_linear("#1d3d3f"), (mid_mist * 0.48)[..., None])
    base = mix(base, hex_to_linear("#214746"), (low_mist * 0.70)[..., None])

    # Volumetric diagonal god-rays slicing organically through mist depth
    ox, oy = -0.22, -0.30
    vx = ax - ox
    vy = ay - oy
    dist = np.sqrt(vx * vx + vy * vy + 1e-6)
    ang = np.arctan2(vy, vx)

    # Broad + fine angular noise for soft varied shafts (no rigid spotlight stripes!)
    ray_warp = fbm2d(ax * 1.4, ay * 1.4, octaves=2, seed=367) * 0.045
    ang_w = ang + ray_warp
    ray_prof = (
        fbm01(ang_w * 8.5, np.full_like(ang_w, 0.4), octaves=4, seed=373) * 0.62
        + fbm01(ang_w * 16.0 + 4.1, np.full_like(ang_w, 1.9), octaves=3, seed=389) * 0.38
    )
    ray_n = smoothstep(0.42, 0.78, ray_prof)
    dir_focus = np.exp(-((ang - 0.54) / 0.50) ** 2)
    dist_fade = smoothstep(0.08, 0.30, dist) * np.exp(-dist * 1.05)

    # Crucial realism: mist density BREAKS UP the shafts organically in depth!
    scatter_medium = 0.18 + 0.82 * np.power(np.clip(mist_a * 0.58 + mist_b * 0.42, 0.0, 1.0), 1.25)
    god_rays = ray_n * dir_focus * dist_fade * scatter_medium

    ray_prof2 = fbm01(ang_w * 6.0 + 9.0, np.full_like(ang_w, 3.2), octaves=3, seed=401)
    god_rays2 = smoothstep(0.44, 0.80, ray_prof2) * np.exp(-((ang - 0.72) / 0.46) ** 2) * np.exp(-dist * 0.92) * scatter_medium
    total_rays = np.clip(god_rays * 1.15 + god_rays2 * 0.48, 0.0, 1.25)
    total_rays = gaussian_blur(total_rays, 4.5) * 0.75 + total_rays * 0.25

    center_mask = center_lyric_mask(x, y, rx=0.45, ry=0.17, soft=0.34)
    total_rays *= (1.0 - center_mask * 0.46)

    warm_gold = hex_to_linear("#ecd093")
    pale_sage = hex_to_linear("#b4dcd0")
    ray_col = mix(pale_sage, warm_gold, smoothstep(0.14, 0.65, total_rays)[..., None])
    img = base + ray_col * (total_rays * 0.68)[..., None]

    # Ambient glowing mist corner at upper-left
    src_glow = np.exp(-(((x - 0.02) / 0.30) ** 2 + ((y - 0.00) / 0.34) ** 2))
    img += src_glow[..., None] * hex_to_linear("#e8c88c") * 0.26

    # Soft forest canopy / cathedral arch shadows along outer edges
    top_shadow = (1.0 - smoothstep(0.0, 0.34, y)) * smoothstep(0.32, 0.76, canopy)
    side_shadow = smoothstep(0.32, 0.54, np.abs(x - 0.5)) * smoothstep(0.32, 0.78, canopy)
    img *= (1.0 - np.clip(top_shadow * 0.56 + side_shadow * 0.48, 0.0, 0.72))[..., None]

    # Very soft glowing dust motes (pure Gaussian halos so they never look stamped!)
    img = scatter_bokeh(
        img, rng, count=36,
        color_fn=lambda r: hex_to_linear("#f5dfa8") if r.random() < 0.72 else hex_to_linear("#c5e8dc"),
        pos_fn=lambda r: (
            float(r.uniform(0.04, 0.90)),
            float(r.choice([r.uniform(0.04, 0.34), r.uniform(0.66, 0.94)])) if r.random() < 0.78 else float(r.uniform(0.04, 0.94))
        ),
        r_range=(2.0, 7.5),
        alpha_range=(0.06, 0.18),
        gaussian_mode=True,
    )

    img = apply_vignette(img, x, y, strength=0.38, power=1.9)
    # Silky fine cinema grain in sRGB (no harsh noise!)
    return add_dither_and_save(img, path, rng, use_aces=True, exposure=1.15, srgb_grain=1.1)


# ---------------------------------------------------------------------------
# 4. aurora-clouds.png
# ---------------------------------------------------------------------------

def gen_aurora_clouds(path: Path) -> dict:
    rng = np.random.default_rng(404)
    x, y, ax, ay = make_grid()

    sky = soft_gradient_vertical(y, [
        (0.00, "#040814"),
        (0.36, "#081426"),
        (0.68, "#0b1e30"),
        (1.00, "#081522"),
    ])

    horiz = np.exp(-((y - 0.80) / 0.24) ** 2)
    sky += horiz[..., None] * hex_to_linear("#16505c") * 0.14

    sky = scatter_stars(sky, rng, count=420, y_max=0.66, center_avoid=0.82,
                        tint_palette=["#e6f4ff", "#d4ecff", "#ffffff", "#d9e8ff"],
                        halo_count=10)

    warp_x = fbm2d(ax * 1.4 + 0.5, ay * 1.1 + 0.2, octaves=3, seed=419)
    warp_x2 = fbm2d(ax * 2.1 + 4.1, ay * 1.4 - 1.3, octaves=3, seed=433)

    striation1 = fbm01(ax * 24.0 + warp_x * 2.6, ay * 1.1, octaves=4, seed=449)
    striation2 = fbm01(ax * 42.0 + warp_x2 * 3.1, ay * 1.5, octaves=3, seed=461)
    rays = np.clip(0.55 * smoothstep(0.28, 0.82, striation1) + 0.45 * smoothstep(0.30, 0.86, striation2), 0.0, 1.0)

    def aurora_ribbon(y_center_curve: np.ndarray, thickness_up: float,
                      intensity_mod: np.ndarray) -> tuple[np.ndarray, np.ndarray]:
        dy = y_center_curve - y
        above = np.maximum(dy, 0.0)
        below = np.maximum(-dy, 0.0)
        lower_edge = np.exp(-(below / 0.020) ** 2) * np.exp(-(above / (thickness_up * 0.22)) ** 2)
        veil = np.exp(-((above / thickness_up) ** 1.45)) * smoothstep(-0.025, 0.008, dy)
        alt = np.clip(above / (thickness_up * 1.15), 0.0, 1.0)
        strength = (veil * 0.72 + lower_edge * 0.55) * intensity_mod
        return strength, alt

    # Primary graceful S-curve sitting clear above the y=0.35 lyric band, fading softly before y=0!
    arc1 = 0.295 - 0.055 * np.cos((x - 0.42) * 3.3) + 0.045 * np.sin(x * 5.0 - 0.6) + 0.038 * warp_x
    mod1 = smoothstep(0.00, 0.22, x) * (1.0 - smoothstep(0.84, 1.02, x)) * (0.48 + 0.52 * rays)
    s1, alt1 = aurora_ribbon(arc1, thickness_up=0.145, intensity_mod=mod1)

    # Secondary higher softer distant ribbon fading out cleanly below top border
    arc2 = 0.225 + 0.048 * np.sin((x - 0.14) * 4.1) + 0.036 * warp_x2
    mod2 = smoothstep(0.22, 0.48, x) * (1.0 - smoothstep(0.76, 0.98, x)) * (0.35 + 0.65 * rays)
    s2, alt2 = aurora_ribbon(arc2, thickness_up=0.115, intensity_mod=mod2 * 0.65)

    # Smooth natural fade right near the top edge so nothing ever gets hard-clipped at y=0
    top_soft_fade = smoothstep(0.0, 0.10, y)
    s1 *= top_soft_fade
    s2 *= top_soft_fade

    c_emerald = hex_to_linear("#32f2a8")
    c_cyan = hex_to_linear("#22b8cf")
    c_violet = hex_to_linear("#704ad9")
    c_magenta = hex_to_linear("#a645a8")

    def aurora_color(alt: np.ndarray) -> np.ndarray:
        low_mid = mix(c_emerald, c_cyan, smoothstep(0.05, 0.42, alt)[..., None])
        mid_hi = mix(c_violet, c_magenta, smoothstep(0.56, 0.94, alt)[..., None])
        return mix(low_mid, mid_hi, smoothstep(0.32, 0.78, alt)[..., None])

    aurora_light = aurora_color(alt1) * s1[..., None] * 0.80 + aurora_color(alt2) * s2[..., None] * 0.62
    aurora_glow = gaussian_blur(aurora_light, 18.0)
    img = sky + aurora_light * 0.72 + aurora_glow * 0.56

    # Visible sculpted dark arctic clouds along the lower 30% catching aurora cyan/emerald reflection
    hx, hy, hax, hay = make_grid(WIDTH // 2, HEIGHT // 2)
    cloud_h, _, _ = domain_warp_fbm(hax * 2.5 + 1.2, hay * 3.8 + 0.7, warp1=0.80, warp2=0.46, octaves=5, seed=479)
    cloud = upscale_cubic(cloud_h)
    bot_env = smoothstep(0.60, 0.92, y + (cloud - 0.5) * 0.09)
    cloud_d = smoothstep(0.30, 0.74, cloud) * bot_env

    c_smooth = gaussian_blur(cloud * bot_env, 2.0)
    gy = np.gradient(c_smooth, axis=0)
    c_rim = np.clip(-gy * 32.0, 0.0, 1.0) * smoothstep(0.56, 0.90, y)
    c_crest = smoothstep(0.34, 0.54, cloud) * (1.0 - smoothstep(0.58, 0.78, cloud)) * bot_env
    cloud_col = mix(hex_to_linear("#091321"), hex_to_linear("#163142"), smoothstep(0.36, 0.80, cloud)[..., None])
    cloud_col += (c_rim * 0.34 + c_crest * 0.16)[..., None] * hex_to_linear("#35cfa8")

    img = mix(img, cloud_col, np.clip(cloud_d * 0.92, 0.0, 0.94)[..., None])

    cm = center_lyric_mask(x, y, rx=0.46, ry=0.16, soft=0.28)
    img *= (1.0 - cm * 0.30)[..., None]

    img = apply_vignette(img, x, y, strength=0.34, power=2.0)
    return add_dither_and_save(img, path, rng, use_aces=True, exposure=1.14, srgb_grain=0.8)


# ---------------------------------------------------------------------------
# 5. ember-haze.png
# ---------------------------------------------------------------------------

def gen_ember_haze(path: Path) -> dict:
    rng = np.random.default_rng(505)
    x, y, ax, ay = make_grid()

    base = soft_gradient_vertical(y, [
        (0.00, "#070406"),
        (0.34, "#0e0608"),
        (0.64, "#1a0809"),
        (1.00, "#290b08"),
    ])

    heat_b = np.exp(-(((y - 1.02) / 0.32) ** 2)) * (0.60 + 0.40 * np.cos((x - 0.5) * 2.6))
    heat_l = np.exp(-(((x - 0.14) / 0.34) ** 2 + ((y - 0.88) / 0.36) ** 2))
    heat_r = np.exp(-(((x - 0.86) / 0.34) ** 2 + ((y - 0.86) / 0.36) ** 2))
    base += heat_b[..., None] * hex_to_linear("#8c2112") * 0.34
    base += (heat_l + heat_r)[..., None] * hex_to_linear("#c74718") * 0.22

    # Sculpted, unmistakably visible double domain-warped billowing smoke plumes
    hx, hy, hax, hay = make_grid(WIDTH // 2, HEIGHT // 2)
    smoke_h, q_s, r_s = domain_warp_fbm(hax * 2.3 + 1.5, hay * 2.0 + 2.8, warp1=1.22, warp2=0.76, octaves=5, seed=521)
    wisps_h, _, _ = domain_warp_fbm(hax * 3.8 - 1.1, hay * 2.9 + 0.4, warp1=0.98, warp2=0.58, octaves=4, seed=547)
    smoke = upscale_cubic(smoke_h)
    wisps = upscale_cubic(wisps_h)
    smoke_r = upscale_cubic(r_s)

    side_env = smoothstep(0.16, 0.52, np.abs(x - 0.5)) * 0.96
    bot_env = smoothstep(0.42, 0.96, y)
    smoke_env = np.clip(np.maximum(side_env * 0.85, bot_env), 0.0, 1.0)
    smoke_val = np.clip(smoke * 0.68 + wisps * 0.32, 0.0, 1.0)
    smoke_d = smoothstep(0.24, 0.72, smoke_val) * smoke_env

    # Strong sculpted subsurface crimson/rust/amber scattering inside smoke folds!
    heat_zone = np.clip(smoothstep(0.44, 1.0, y) * 1.18 + side_env * 0.48, 0.0, 1.3)
    fold_light = smoothstep(0.28, 0.62, smoke_val) * (1.0 - smoothstep(0.64, 0.86, smoke_val))
    rim_heat = np.clip(fold_light * 1.15 + smoothstep(0.32, 0.78, smoke_r) * 0.55, 0.0, 1.2) * heat_zone

    dark_smoke = hex_to_linear("#1c0b0e")
    crimson_smoke = hex_to_linear("#8c1e16")
    amber_smoke = hex_to_linear("#e36822")

    s_col = mix(dark_smoke, crimson_smoke, np.clip(rim_heat * 0.78, 0.0, 1.0)[..., None])
    s_col = mix(s_col, amber_smoke, smoothstep(0.54, 1.05, rim_heat * smoothstep(0.56, 1.0, y))[..., None])

    img = mix(base, s_col, np.clip(smoke_d * 0.92, 0.0, 0.94)[..., None])
    vein = smoothstep(0.54, 0.80, wisps) * (1.0 - smoothstep(0.80, 0.94, wisps)) * smoke_env * heat_zone
    img += vein[..., None] * hex_to_linear("#eb6f26") * 0.24

    cm = center_lyric_mask(x, y, rx=0.45, ry=0.18, soft=0.28)
    img *= (1.0 - cm * 0.42)[..., None]

    # Organic depth-of-field embers: dreamy large Gaussian glows + sparse crisp sparks (no polka dots!)
    def edge_ember_pos(r: np.random.Generator) -> tuple[float, float]:
        mode = r.random()
        if mode < 0.62:
            return float(r.uniform(0.02, 0.98)), float(r.uniform(0.68, 0.99))
        elif mode < 0.81:
            return float(r.uniform(0.01, 0.26)), float(r.uniform(0.22, 0.92))
        else:
            return float(r.uniform(0.74, 0.99)), float(r.uniform(0.22, 0.92))

    # Ultra-soft background out-of-focus heat glows
    img = scatter_bokeh(
        img, rng, count=22,
        color_fn=lambda r: mix(hex_to_linear("#e84e1d"), hex_to_linear("#ffa940"), float(r.random())),
        pos_fn=edge_ember_pos,
        r_range=(10.0, 28.0),
        alpha_range=(0.06, 0.16),
        gaussian_mode=True,
    )
    # Soft mid-depth glowing embers
    img = scatter_bokeh(
        img, rng, count=30,
        color_fn=lambda r: mix(hex_to_linear("#f26824"), hex_to_linear("#ffcf70"), float(r.random())),
        pos_fn=edge_ember_pos,
        r_range=(3.0, 8.0),
        alpha_range=(0.14, 0.34),
        gaussian_mode=True,
    )
    # Crisp tiny hot sparks drifting upward along smoke
    img = scatter_bokeh(
        img, rng, count=110,
        color_fn=lambda r: mix(hex_to_linear("#ff7b2b"), hex_to_linear("#ffe8b0"), float(r.random())),
        pos_fn=edge_ember_pos,
        r_range=(0.9, 2.3),
        alpha_range=(0.38, 0.95),
        gaussian_mode=True,
    )

    img = apply_vignette(img, x, y, strength=0.38, power=2.0)
    return add_dither_and_save(img, path, rng, use_aces=True, exposure=1.18, srgb_grain=1.0)


# ---------------------------------------------------------------------------
# 6. water-caustic-dark.png
# ---------------------------------------------------------------------------

def gen_water_caustic_dark(path: Path) -> dict:
    rng = np.random.default_rng(606)
    x, y, ax, ay = make_grid()

    base = soft_gradient_vertical(y, [
        (0.00, "#0b283f"),
        (0.32, "#071c30"),
        (0.68, "#051222"),
        (1.00, "#030b16"),
    ])

    top_pool = np.exp(-(((x - 0.50) / 0.56) ** 2 + ((y - 0.02) / 0.36) ** 2))
    base += top_pool[..., None] * hex_to_linear("#1e7694") * 0.36

    # Anisotropic liquid wave-domain-warped caustics (NO geometric spiderweb!)
    hx, hy, hax, hay = make_grid(WIDTH // 2, HEIGHT // 2)
    # First advection stage: slow rolling swell
    sx1 = fbm2d(hax * 1.8 + 0.4, hay * 2.8 + 1.1, octaves=4, seed=613)
    sy1 = fbm2d(hax * 1.8 + 5.7, hay * 2.8 - 0.8, octaves=4, seed=619)
    # Second advection stage: fine rippling refraction
    sx2 = fbm2d(hax * 3.0 + sx1 * 0.85 - 2.3, hay * 4.4 + sy1 * 0.85 + 3.4, octaves=4, seed=631)
    sy2 = fbm2d(hax * 3.0 + sx1 * 0.85 + 1.8, hay * 4.4 + sy1 * 0.85 + 6.2, octaves=4, seed=641)

    # Strong warp stretches Worley ridges into silky organic ocean light ribbons!
    e1 = worley_edges(hx + sx1 * 0.14 + sx2 * 0.06, (hy + sy1 * 0.15 + sy2 * 0.07) * 1.25,
                      period_x=7, period_y=5, jitter=0.92, seed=647)
    e2 = worley_edges(hx + sx2 * 0.11 + 0.19, (hy + sy2 * 0.12 + 0.27) * 1.15,
                      period_x=10, period_y=6, jitter=0.90, seed=659)

    # Also blend fluid ridged interference noise so caustics shimmer organically between ribbons
    wave_int = ridged_fbm(hax * 2.6 + sx1 * 1.15, hay * 4.2 + sy1 * 1.15, octaves=4, seed=667)
    wave_c = np.power(wave_int, 3.2)

    c1_h = np.exp(-e1 * 6.5)
    c2_h = np.exp(-e2 * 8.0)
    c_mix_h = np.clip(c1_h * 0.50 + c2_h * 0.34 + wave_c * 0.55, 0.0, 1.3)
    c_soft_h = gaussian_blur(c_mix_h, 2.4) * 0.55 + gaussian_blur(c_mix_h, 7.0) * 0.45

    caustic_sharp = upscale_cubic(c_mix_h)
    caustic_soft = upscale_cubic(c_soft_h)

    # Concentrate surface refraction toward top & side currents; calm middle lyric band
    top_caustic_env = np.exp(-((y - 0.05) / 0.30) ** 2) * (0.48 + 0.52 * np.cos((x - 0.5) * 2.1))
    side_env = smoothstep(0.20, 0.55, np.abs(x - 0.5)) * 0.44
    bot_env = smoothstep(0.64, 1.0, y) * 0.40
    caustic_env = np.clip(top_caustic_env * 1.15 + side_env + bot_env, 0.0, 1.2)

    center_mask = center_lyric_mask(x, y, rx=0.46, ry=0.19, soft=0.32)
    caustic_env *= (1.0 - center_mask * 0.74)

    aqua_col = hex_to_linear("#3dc4d8")
    ice_col = hex_to_linear("#96e8f2")
    deep_cyan = hex_to_linear("#166785")

    img = base.copy()
    img += deep_cyan * (caustic_soft * caustic_env * 0.72)[..., None]
    img += aqua_col * (caustic_sharp * caustic_env * 0.32)[..., None]
    img += ice_col * (np.power(np.clip(caustic_sharp * caustic_env, 0.0, 1.0), 2.4) * 0.30)[..., None]

    # Subtle slanted underwater shafts from top-right
    ray_ang = np.arctan2(ay + 0.25, ax - 0.78)
    ray_p = fbm01(ray_ang * 9.5, np.full_like(ray_ang, 1.1), octaves=3, seed=673)
    rays = smoothstep(0.42, 0.78, ray_p) * np.exp(-(y / 0.56) ** 1.35) * (1.0 - center_mask * 0.55)
    rays = gaussian_blur(rays, 6.0)
    img += rays[..., None] * hex_to_linear("#42b0c9") * 0.20

    # Gentle dreamy marine bokeh reflections
    def edge_water_pos(r: np.random.Generator) -> tuple[float, float]:
        for _ in range(10):
            xn = float(r.uniform(0.03, 0.97))
            yn = float(r.uniform(0.04, 0.96))
            if abs(yn - 0.50) > 0.19 or abs(xn - 0.50) > 0.36:
                return xn, yn
        return float(r.uniform(0.03, 0.22)), float(r.uniform(0.05, 0.95))

    img = scatter_bokeh(
        img, rng, count=26,
        color_fn=lambda r: mix(hex_to_linear("#3ca6c4"), hex_to_linear("#a6edf5"), float(r.random())),
        pos_fn=edge_water_pos,
        r_range=(5.0, 18.0),
        alpha_range=(0.04, 0.12),
        gaussian_mode=True,
    )

    img = apply_vignette(img, x, y, strength=0.36, power=2.0)
    return add_dither_and_save(img, path, rng, use_aces=True, exposure=1.05, srgb_grain=0.7)


# ---------------------------------------------------------------------------
# 7. sakura-dusk-mist.png
# ---------------------------------------------------------------------------

def gen_sakura_dusk_mist(path: Path) -> dict:
    rng = np.random.default_rng(707)
    x, y, ax, ay = make_grid()

    sky = soft_gradient_vertical(y, [
        (0.00, "#1d1d36"),
        (0.28, "#2c2642"),
        (0.54, "#3d2d44"),
        (0.78, "#593d4d"),
        (1.00, "#704d58"),
    ])

    glow_l = np.exp(-(((x - 0.18) / 0.42) ** 2 + ((y - 0.92) / 0.26) ** 2))
    glow_r = np.exp(-(((x - 0.84) / 0.40) ** 2 + ((y - 0.90) / 0.25) ** 2))
    sky += glow_l[..., None] * hex_to_linear("#e3919c") * 0.22
    sky += glow_r[..., None] * hex_to_linear("#cfa0b2") * 0.18

    sky = scatter_stars(sky, rng, count=140, y_max=0.38, center_avoid=0.95,
                        tint_palette=["#fff0f5", "#e8e4ff", "#ffe8dc"],
                        halo_count=4)

    # Expressive painted wispy anime-OP dusk clouds (layered streaks!)
    hx, hy, hax, hay = make_grid(WIDTH // 2, HEIGHT // 2)
    c_low_h, q_l, _ = domain_warp_fbm(hax * 2.1 + 0.3, hay * 4.4 + 2.1, warp1=0.82, warp2=0.48, octaves=5, seed=719)
    c_top_h, _, _ = domain_warp_fbm(hax * 2.5 - 1.5, hay * 5.6 + 0.7, warp1=0.76, warp2=0.46, octaves=4, seed=733)
    c_low = upscale_cubic(c_low_h)
    c_top = upscale_cubic(c_top_h)
    c_ql = upscale_cubic(q_l)

    center_mask = center_lyric_mask(x, y, rx=0.46, ry=0.17, soft=0.30)

    # Lower rose-silver cloud bank with soft peach-pink crests
    bot_env = smoothstep(0.55, 0.94, y + (c_ql - 0.5) * 0.08)
    low_d = smoothstep(0.30, 0.72, c_low) * bot_env
    l_smooth = gaussian_blur(c_low * bot_env, 2.0)
    gy = np.gradient(l_smooth, axis=0)
    low_rim = np.clip(-gy * 32.0, 0.0, 1.0) * smoothstep(0.50, 0.90, y)
    low_crest = smoothstep(0.32, 0.52, c_low) * (1.0 - smoothstep(0.56, 0.78, c_low)) * bot_env
    low_col = mix(hex_to_linear("#38283e"), hex_to_linear("#644356"), smoothstep(0.36, 0.78, c_low)[..., None])
    low_col = mix(low_col, hex_to_linear("#e8a8b4"), (np.clip(low_rim * 0.65 + low_crest * 0.45, 0.0, 1.0) * 0.58)[..., None])

    # Upper delicate lavender-rose wispy cirrus streaks
    top_env = (1.0 - smoothstep(0.06, 0.42, y - (c_top - 0.5) * 0.08)) * 0.85 * (1.0 - center_mask * 0.68)
    top_d = smoothstep(0.38, 0.76, c_top) * top_env
    top_col = mix(hex_to_linear("#302849"), hex_to_linear("#8d6580"), smoothstep(0.10, 0.42, y)[..., None])
    top_rim = smoothstep(0.40, 0.60, c_top) * (1.0 - smoothstep(0.62, 0.80, c_top)) * top_env
    top_col += top_rim[..., None] * hex_to_linear("#dfa5b5") * 0.24

    img = mix(sky, top_col, (top_d * 0.72)[..., None])
    img = mix(img, low_col, np.clip(low_d * 0.92, 0.0, 0.94)[..., None])

    mist_veil = np.exp(-((y - 0.70) / 0.19) ** 2) * (0.35 + 0.65 * c_low) * (1.0 - center_mask * 0.45)
    img = mix(img, hex_to_linear("#ad8192"), (mist_veil * 0.16)[..., None])

    # Restrained, asymmetrical dreamy bokeh wisps (NOT a polka-dot border!)
    def corner_sakura_pos(r: np.random.Generator) -> tuple[float, float]:
        cluster = r.random()
        if cluster < 0.36:
            return float(np.clip(r.normal(0.14, 0.10), 0.02, 0.42)), float(np.clip(r.normal(0.82, 0.10), 0.62, 0.97))
        elif cluster < 0.70:
            return float(np.clip(r.normal(0.86, 0.10), 0.58, 0.98)), float(np.clip(r.normal(0.78, 0.11), 0.58, 0.96))
        else:
            return float(np.clip(r.normal(0.82, 0.12), 0.56, 0.98)), float(np.clip(r.normal(0.18, 0.10), 0.03, 0.36))

    img = scatter_bokeh(
        img, rng, count=18,
        color_fn=lambda r: mix(hex_to_linear("#f2b6c6"), hex_to_linear("#fce2ea"), float(r.random())),
        pos_fn=corner_sakura_pos,
        r_range=(10.0, 32.0),
        alpha_range=(0.04, 0.11),
        gaussian_mode=True,
    )
    img = scatter_bokeh(
        img, rng, count=14,
        color_fn=lambda r: mix(hex_to_linear("#ffd6e1"), hex_to_linear("#e5d6f2"), float(r.random())),
        pos_fn=corner_sakura_pos,
        r_range=(2.0, 5.5),
        alpha_range=(0.08, 0.22),
        gaussian_mode=True,
    )

    img *= (1.0 - center_mask * 0.28)[..., None]

    img = apply_vignette(img, x, y, strength=0.30, power=2.0)
    return add_dither_and_save(img, path, rng, use_aces=False, exposure=0.97, srgb_grain=0.8)


# ---------------------------------------------------------------------------
# 8. ink-wash-paper.png  (Light/Bright Editorial Washi + Sumi-e)
# ---------------------------------------------------------------------------

def gen_ink_wash_paper(path: Path) -> dict:
    rng = np.random.default_rng(808)
    x, y, ax, ay = make_grid()

    # Warm luminous rice-paper cream base
    paper_base = soft_gradient_vertical(y, [
        (0.00, "#efeae0"),
        (0.45, "#f3efe6"),
        (1.00, "#ebe4d6"),
    ])

    # Tactile multi-octave handmade kozo / washi tooth & grain
    macro = fbm2d(ax * 2.6, ay * 2.6, octaves=3, seed=811) * 0.022
    mid = fbm2d(ax * 15.0, ay * 15.0, octaves=3, seed=823) * 0.018
    fine = rng.standard_normal((HEIGHT, WIDTH), dtype=np.float32)
    fine_s = gaussian_blur(fine, 0.55) * 0.018
    paper_tint = (macro + mid + fine_s)[..., None]
    paper = np.clip(paper_base + paper_tint * np.array([0.96, 0.92, 0.84], dtype=np.float32), 0.0, 1.0)

    # Fine delicate long handmade paper fibers
    def fiber_layer(angle_deg: float, freq_x: float, freq_y: float, seed: int) -> np.ndarray:
        rad = math.radians(angle_deg)
        ca, sa = math.cos(rad), math.sin(rad)
        fx = ax * ca - ay * sa
        fy = ax * sa + ay * ca
        n = ridged_fbm(fx * freq_x, fy * freq_y, octaves=2, seed=seed)
        return smoothstep(0.84, 0.985, n)

    fibers = (
        fiber_layer(14.0, 5.2, 42.0, 829) * 0.55
        + fiber_layer(-28.0, 5.8, 38.0, 839) * 0.50
        + fiber_layer(72.0, 6.8, 32.0, 853) * 0.35
    )
    fibers = gaussian_blur(fibers, 0.45)
    paper = mix(paper, hex_to_linear("#fdfbf6"), (fibers * 0.34)[..., None])
    # Tiny natural bark/pulp flecks (extremely restrained)
    specks = smoothstep(3.35, 4.15, rng.standard_normal((HEIGHT, WIDTH), dtype=np.float32))
    paper = mix(paper, hex_to_linear("#a69a86"), (specks * 0.24)[..., None])

    # Layered wet-on-wet watercolor / sumi-e corner washes with capillary pigment edges!
    hx, hy, hax, hay = make_grid(WIDTH // 2, HEIGHT // 2)
    wash_a_h, q_w, _ = domain_warp_fbm(hax * 2.2 + 0.6, hay * 2.4 + 1.4, warp1=0.98, warp2=0.62, octaves=5, seed=863)
    wash_b_h, _, _ = domain_warp_fbm(hax * 2.8 - 1.8, hay * 2.7 + 0.5, warp1=0.92, warp2=0.58, octaves=5, seed=877)
    wash_c_h, _, _ = domain_warp_fbm(hax * 3.8 + 3.1, hay * 3.6 - 1.2, warp1=0.82, warp2=0.50, octaves=4, seed=887)
    wash_a = upscale_cubic(wash_a_h)
    wash_b = upscale_cubic(wash_b_h)
    wash_c = upscale_cubic(wash_c_h)
    wash_q = upscale_cubic(q_w)

    tl_bloom = np.exp(-(((x - 0.04) / 0.36) ** 2 + ((y - 0.06) / 0.38) ** 2))
    br_bloom = np.exp(-(((x - 0.96) / 0.36) ** 2 + ((y - 0.94) / 0.38) ** 2))
    tr_bloom = np.exp(-(((x - 0.93) / 0.26) ** 2 + ((y - 0.08) / 0.28) ** 2)) * 0.65
    bl_bloom = np.exp(-(((x - 0.07) / 0.26) ** 2 + ((y - 0.90) / 0.28) ** 2)) * 0.62

    center_clean = center_lyric_mask(x, y, rx=0.45, ry=0.22, soft=0.28)
    protect = 1.0 - center_clean * 0.94

    def ink_alpha_with_capillary_edge(field: np.ndarray, thresh: float) -> tuple[np.ndarray, np.ndarray]:
        body = smoothstep(thresh, thresh + 0.38, field)
        edge = smoothstep(thresh - 0.025, thresh + 0.055, field) * (1.0 - smoothstep(thresh + 0.075, thresh + 0.20, field))
        return body, edge

    field_a = np.clip((tl_bloom * 1.18 + bl_bloom * 0.98) * (0.45 + 0.90 * wash_a), 0.0, 1.35)
    field_b = np.clip((br_bloom * 1.18 + tr_bloom * 0.92) * (0.45 + 0.90 * wash_b), 0.0, 1.35)
    # Second inner concentrated sumi pooling pass near extreme corners
    field_c = np.clip((tl_bloom * 0.95 + br_bloom * 0.98) * (0.38 + 0.95 * wash_c), 0.0, 1.35)

    body_a, edge_a = ink_alpha_with_capillary_edge(field_a, 0.28)
    body_b, edge_b = ink_alpha_with_capillary_edge(field_b, 0.30)
    body_c, edge_c = ink_alpha_with_capillary_edge(field_c, 0.44)

    body_a *= protect; edge_a *= protect
    body_b *= protect; edge_b *= protect
    body_c *= protect; edge_c *= protect

    col_blue_wash = mix(hex_to_linear("#90a3b5"), hex_to_linear("#506478"), np.clip(wash_a * 1.1, 0.0, 1.0)[..., None])
    col_sumi_wash = mix(hex_to_linear("#9c9a96"), hex_to_linear("#54575c"), np.clip(wash_b * 1.1, 0.0, 1.0)[..., None])
    col_deep_sumi = hex_to_linear("#4b535e")
    col_edge_blue = hex_to_linear("#3e5166")
    col_edge_sumi = hex_to_linear("#494847")

    img = paper.copy()
    img = mix(img, img * col_blue_wash, (body_a * 0.68)[..., None])
    img = mix(img, img * col_edge_blue, (edge_a * 0.38)[..., None])
    img = mix(img, img * col_sumi_wash, (body_b * 0.62)[..., None])
    img = mix(img, img * col_edge_sumi, (edge_b * 0.34)[..., None])
    # Deeper corner sumi accent with crisp capillary ring
    img = mix(img, img * col_deep_sumi, (body_c * 0.36)[..., None])
    img = mix(img, img * col_edge_sumi, (edge_c * 0.26)[..., None])

    top_veil = np.exp(-((y - 0.0) / 0.16) ** 2) * smoothstep(0.45, 0.85, wash_q) * protect * 0.14
    img = mix(img, img * hex_to_linear("#a6b3bd"), top_veil[..., None])

    img = apply_vignette(img, x, y, strength=0.06, power=2.2)
    return add_dither_and_save(img, path, rng, use_aces=False, exposure=1.0, dither_amp=0.65)


# ---------------------------------------------------------------------------
# Entry point
# ---------------------------------------------------------------------------

GENERATORS: list[tuple[str, Callable[[Path], dict]]] = [
    ("cloud-twilight.png", gen_cloud_twilight),
    ("nebula-deep.png", gen_nebula_deep),
    ("sunbeam-mist.png", gen_sunbeam_mist),
    ("aurora-clouds.png", gen_aurora_clouds),
    ("ember-haze.png", gen_ember_haze),
    ("water-caustic-dark.png", gen_water_caustic_dark),
    ("sakura-dusk-mist.png", gen_sakura_dusk_mist),
    ("ink-wash-paper.png", gen_ink_wash_paper),
]


def main() -> None:
    OUT_DIR.mkdir(parents=True, exist_ok=True)
    t0 = time.perf_counter()
    print(f"Generating {len(GENERATORS)} backgrounds into {OUT_DIR} ...")
    for filename, fn in GENERATORS:
        ts = time.perf_counter()
        metrics = fn(OUT_DIR / filename)
        dt = time.perf_counter() - ts
        print(
            f"  [ok] {filename:24s} {metrics['size']}  "
            f"centerLum={metrics['center_lum_01']:.3f} ({metrics['center_lum_255']:5.1f}/255)  "
            f"std={metrics['center_std_255']:4.1f}  p95={metrics['center_p95_255']:5.1f}  "
            f"overall={metrics['overall_lum_255']:5.1f}  ({dt:.2f}s)"
        )
    print(f"Done in {time.perf_counter() - t0:.2f}s.")


if __name__ == "__main__":
    main()
