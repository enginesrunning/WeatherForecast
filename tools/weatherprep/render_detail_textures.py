"""Build the high-detail Europe layer for the globe: 5 x 3 tiles of 15 x 15 degrees (lon -30..45, lat 30..75),
3600 x 3600 px each (15 arc-seconds, about 460 m per pixel), in plain latitude/longitude.

Detail comes from our own multi-directional hillshade of ETOPO 2022; colours from Natural Earth's
HYP_HR_SR_OB_DR (blurred, so its coarse shading doesn't show) blended with elevation-based tints;
crisp Natural Earth 1:10m coastlines, borders, Europe rivers and lakes are drawn on top.
The outer 3 degrees fade into the base globe textures so no seam shows.

Usage: python render_detail.py <etopo dir> <HYP_HR_SR_OB_DR.tif> <geojson dir> <base globe tile dir> <out dir>
"""
import json
import sys
from pathlib import Path

import numpy as np
import rasterio
from rasterio import features
from rasterio.transform import from_origin
from rasterio.windows import from_bounds as window_from_bounds
from PIL import Image, ImageFilter
import matplotlib
matplotlib.use("Agg")
import matplotlib.pyplot as plt
from matplotlib.collections import LineCollection
import shapely
from shapely.geometry import box, shape

etopo_dir, ne_tif, src, base_dir, out = map(Path, sys.argv[1:6])
out.mkdir(parents=True, exist_ok=True)
Image.MAX_IMAGE_PIXELS = None

PX = 240                       # pixels per degree (15 arc-seconds)
W0, N0, COLS, ROWS = -30, 75, 5, 3
T = 15 * PX                    # tile size in pixels
WIDTH, HEIGHT = COLS * T, ROWS * T
region = box(W0, N0 - 15 * ROWS, W0 + 15 * COLS, N0)
full_transform = from_origin(W0, N0, 1 / PX, 1 / PX)
FEATHER_DEG = 3.0

# ---------- 1. Elevation mosaic (memory-mapped) ----------
elev = np.lib.format.open_memmap(out / "_elev.npy", mode="w+", dtype=np.float32, shape=(HEIGHT, WIDTH))
for r in range(ROWS):
    for c in range(COLS):
        lat, lon = N0 - 15 * r, W0 + 15 * c
        name = f"ETOPO_2022_v1_15s_N{lat:02d}{'W' if lon < 0 else 'E'}{abs(lon):03d}_surface.tif"
        with rasterio.open(etopo_dir / name) as s:
            a = s.read(1)
            a[a < -20000] = 0
            elev[r * T:(r + 1) * T, c * T:(c + 1) * T] = a
print("elevation mosaic ready", flush=True)

# ---------- 2. Vector data ----------
def load(name, keep=lambda p: True):
    items = []
    p = src / f"{name}.geojson"
    if not p.exists():
        return items
    for f in json.loads(p.read_text(encoding="utf-8"))["features"]:
        if f["geometry"] is None or not keep(f["properties"]):
            continue
        g = shape(f["geometry"])
        g = g if g.is_valid else g.buffer(0)
        g = g.intersection(region.buffer(0.5))
        if not g.is_empty:
            items.append((f["properties"], g))
    return items


land = [g for _, g in load("ne_10m_land")] + [g for _, g in load("ne_10m_minor_islands")]
lakes = [g for _, g in load("ne_10m_lakes")] + [g for _, g in load("ne_10m_lakes_europe")]
countries = load("ne_10m_admin_0_countries")
rivers_major = [g for p, g in load("ne_10m_rivers_lake_centerlines", lambda p: p.get("featurecla") == "River")]
rivers_eu = [g for _, g in load("ne_10m_rivers_europe")]

land_mask = features.rasterize(((g, 1) for g in land), out_shape=(HEIGHT, WIDTH), transform=full_transform, dtype=np.uint8)
lake_mask = features.rasterize(((g, 1) for g in lakes), out_shape=(HEIGHT, WIDTH), transform=full_transform, dtype=np.uint8)
country_col = features.rasterize(((g, int(p.get("MAPCOLOR9") or 0)) for p, g in countries),
                                 out_shape=(HEIGHT, WIDTH), transform=full_transform, dtype=np.uint8)
print("masks ready", flush=True)

# ---------- 3. Colour sources at 60 px/deg, upsampled per tile ----------
with rasterio.open(ne_tif) as s:
    win = window_from_bounds(W0, N0 - 15 * ROWS, W0 + 15 * COLS, N0, s.transform).round_offsets().round_lengths()
    ne = np.moveaxis(s.read(window=win), 0, -1)
ne_blur = np.asarray(Image.fromarray(ne).filter(ImageFilter.GaussianBlur(1.6)))


def base_region(kind):
    """Crop lon -30..45, lat 30..75 out of the existing 60 px/deg globe tiles r0_c1 and r0_c2."""
    a = np.asarray(Image.open(base_dir / f"globe_{kind}_r0_c1.jpg").convert("RGB"))[900:3600, 3600:5400]
    b = np.asarray(Image.open(base_dir / f"globe_{kind}_r0_c2.jpg").convert("RGB"))[900:3600, 0:2700]
    return np.concatenate([a, b], axis=1)


base_geo, base_pol = base_region("geo"), base_region("pol")


def up(img60, r, c):
    q = 15 * 60
    crop = img60[r * q:(r + 1) * q, c * q:(c + 1) * q]
    return np.asarray(Image.fromarray(crop).resize((T, T), Image.BICUBIC)).astype(np.float32)


# ---------- 4. Shading and tints ----------
def hillshade(z, lat_top, exaggeration):
    rows = z.shape[0]
    lats = lat_top - (np.arange(rows) + 0.5) / PX
    dy = 111_320.0 / PX
    dx = (dy * np.cos(np.radians(lats)))[:, None]
    gy, gx = np.gradient(z * exaggeration)
    gx = gx / dx
    gy = -gy / dy                                   # rows run north -> south
    slope = np.arctan(np.hypot(gx, gy))
    aspect = np.arctan2(-gx, -gy)                    # direction the slope faces (0 = north, clockwise)
    total = np.zeros_like(z)
    alt = np.radians(45)
    for az_deg, weight in ((315, 0.5), (270, 0.2), (0, 0.2), (225, 0.1)):
        az = np.radians(az_deg)
        total += weight * (np.sin(alt) * np.cos(slope) + np.cos(alt) * np.sin(slope) * np.cos(az - aspect))
    return np.clip(total, 0, 1) / np.sin(alt)       # flat ground = 1.0


HYPSO = np.array([
    (-50, (150, 182, 140)), (0, (156, 188, 142)), (150, (170, 196, 150)), (400, (196, 206, 160)),
    (800, (212, 202, 162)), (1200, (200, 178, 140)), (1800, (180, 158, 128)), (2400, (170, 160, 150)),
    (3000, (214, 210, 206)), (4000, (246, 246, 246))], dtype=object)
H_ELEV = np.array([h[0] for h in HYPSO], dtype=np.float32)
H_RGB = np.array([h[1] for h in HYPSO], dtype=np.float32)


def hypso(z):
    return np.stack([np.interp(z, H_ELEV, H_RGB[:, k]) for k in range(3)], axis=-1)


PALETTE = {1: (239, 201, 166), 2: (207, 224, 176), 3: (243, 226, 166), 4: (205, 200, 230), 5: (239, 188, 203),
           6: (178, 218, 209), 7: (227, 207, 170), 8: (216, 180, 160), 9: (230, 195, 224)}
SEA_POL = np.array((198, 219, 232), dtype=np.float32)
LAKE = np.array((168, 200, 222), dtype=np.float32)
LUT = np.zeros((256, 3), dtype=np.float32)
for k, v in PALETTE.items():
    LUT[k] = v


# ---------- 5. Crisp lines ----------
def segs(geoms, boundary):
    result = []
    for g in geoms:
        for part in shapely.get_parts(g.boundary if boundary else g):
            result += [list(q.coords) for q in shapely.get_parts(part) if not q.is_empty]
    return result


coast_segs = segs(land + lakes, boundary=True)
border_segs = segs([g for _, g in countries], boundary=True)
river_major_segs = segs(rivers_major, boundary=False)
river_eu_segs = segs(rivers_eu, boundary=False)
DPI, PT = 100, 72 / 100


def line_layer(bounds, layers):
    w, s, e, n = bounds
    fig = plt.figure(figsize=(T / DPI, T / DPI), dpi=DPI)
    ax = fig.add_axes([0, 0, 1, 1])
    ax.set_xlim(w, e); ax.set_ylim(s, n); ax.axis("off")
    fig.patch.set_alpha(0); ax.patch.set_alpha(0)
    for segments, colour, width in layers:
        ax.add_collection(LineCollection(segments, colors=[colour], linewidths=width * PT,
                                         capstyle="round", joinstyle="round"))
    fig.canvas.draw()
    rgba = np.asarray(fig.canvas.buffer_rgba()).astype(np.float32)
    plt.close(fig)
    return rgba


def over(base, rgba):
    a = rgba[..., 3:4] / 255
    return base * (1 - a) + rgba[..., :3] * a


# ---------- 6. Tiles ----------
for r in range(ROWS):
    for c in range(COLS):
        lat_top, lon_left = N0 - 15 * r, W0 + 15 * c
        y0, x0 = r * T, c * T
        py0, py1 = max(y0 - 1, 0), min(y0 + T + 1, HEIGHT)
        px0, px1 = max(x0 - 1, 0), min(x0 + T + 1, WIDTH)
        z = np.array(elev[py0:py1, px0:px1])
        sl = (slice(y0 - py0, y0 - py0 + T), slice(x0 - px0, x0 - px0 + T))
        top_lat = lat_top + (y0 - py0) / PX
        shade_land = hillshade(z, top_lat, 2.2)[sl][..., None]
        shade_sea = hillshade(z, top_lat, 0.6)[sl][..., None]
        z = z[sl]

        lm = land_mask[y0:y0 + T, x0:x0 + T][..., None].astype(np.float32)
        km = lake_mask[y0:y0 + T, x0:x0 + T][..., None].astype(np.float32)
        ne_col = up(ne_blur, r, c)

        # Geographic
        land_col = 0.82 * ne_col + 0.18 * hypso(z)
        land_rgb = land_col * (0.45 + 0.55 * shade_land)
        sea_rgb = ne_col * (0.86 + 0.14 * shade_sea)
        lake_rgb = LAKE * (0.92 + 0.08 * shade_sea)
        geo = sea_rgb * (1 - lm) + land_rgb * lm
        geo = geo * (1 - km) + lake_rgb * km

        bounds = (lon_left, lat_top - 15, lon_left + 15, lat_top)
        geo = over(geo, line_layer(bounds, [
            (river_eu_segs, (0.36, 0.55, 0.72, 0.9), 0.9),
            (river_major_segs, (0.30, 0.50, 0.70, 1.0), 1.4),
            (border_segs, (0.32, 0.22, 0.16, 0.6), 1.3),
            (coast_segs, (0.20, 0.32, 0.42, 0.9), 1.0),
        ]))

        # Political
        cc = country_col[y0:y0 + T, x0:x0 + T]
        fill = LUT[cc]
        has_country = (cc > 0)[..., None].astype(np.float32) * lm
        pol_land = fill * np.clip(0.60 + 0.40 * shade_land, 0, 1.2)
        pol = SEA_POL * (1 - has_country) + pol_land * has_country
        pol = pol * (1 - km) + SEA_POL * km
        pol = over(pol, line_layer(bounds, [
            (border_segs, (0.33, 0.33, 0.33, 0.95), 1.4),
            (coast_segs, (0.20, 0.32, 0.42, 0.9), 1.0),
        ]))

        # Feather into the base globe near the outer edge of the detail region.
        lats = lat_top - (np.arange(T) + 0.5) / PX
        lons = lon_left + (np.arange(T) + 0.5) / PX
        d_lat = np.minimum(lats - (N0 - 15 * ROWS), N0 - lats)[:, None]
        d_lon = np.minimum(lons - W0, W0 + 15 * COLS - lons)[None, :]
        wgt = np.clip(np.minimum(d_lat, d_lon) / FEATHER_DEG, 0, 1)
        wgt = (wgt * wgt * (3 - 2 * wgt))[..., None]
        if wgt.min() < 1:
            geo = wgt * geo + (1 - wgt) * up(base_geo, r, c)
            pol = wgt * pol + (1 - wgt) * up(base_pol, r, c)

        name = f"N{lat_top:02d}{'W' if lon_left < 0 else 'E'}{abs(lon_left):03d}"
        Image.fromarray(np.clip(geo, 0, 255).round().astype(np.uint8)).save(out / f"detail_geo_{name}.jpg", quality=92)
        Image.fromarray(np.clip(pol, 0, 255).round().astype(np.uint8)).save(out / f"detail_pol_{name}.jpg", quality=92)
        print("tile", name, flush=True)

del elev
(out / "_elev.npy").unlink()
