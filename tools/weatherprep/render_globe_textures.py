"""Build globe textures (geographic relief + political) as 4 x 2 tiles of 90 x 90 degrees,
in plain latitude/longitude (equirectangular), ready to wrap onto a sphere.
Sources: Natural Earth HYP_HR_SR_OB_DR raster and 1:10m vectors (public domain).
Usage: python render_globe.py <relief.tif> <geojson dir> <out dir> [tile_px]"""
import json
import sys
from pathlib import Path

import numpy as np
import rasterio
from rasterio.enums import Resampling
from rasterio.windows import from_bounds as window_from_bounds
from PIL import Image, ImageFilter

import matplotlib
matplotlib.use("Agg")
import matplotlib.pyplot as plt
from matplotlib.collections import LineCollection
from matplotlib.patches import PathPatch
from matplotlib.path import Path as MplPath
import shapely
from shapely.geometry import shape

relief_tif, src, out = Path(sys.argv[1]), Path(sys.argv[2]), Path(sys.argv[3])
TILE = int(sys.argv[4]) if len(sys.argv) > 4 else 5400
out.mkdir(parents=True, exist_ok=True)
Image.MAX_IMAGE_PIXELS = None
DPI, PT = 100, 72 / 100


def load(name, keep=lambda p: True):
    items = []
    for f in json.loads((src / f"{name}.geojson").read_text(encoding="utf-8"))["features"]:
        if f["geometry"] is None or not keep(f["properties"]):
            continue
        g = shape(f["geometry"])
        items.append((f["properties"], g if g.is_valid else g.buffer(0)))
    return items


land = [g for _, g in load("ne_10m_land")] + [g for _, g in load("ne_10m_minor_islands")]
lakes = [g for _, g in load("ne_10m_lakes", lambda p: (p.get("scalerank") or 0) <= 8)]
countries = load("ne_10m_admin_0_countries")


def segments(geoms):
    segs = []
    for g in geoms:
        for part in shapely.get_parts(g.boundary):
            segs += [list(q.coords) for q in shapely.get_parts(part)]
    return segs


coast_segs = segments(land + lakes)
border_segs = segments([g for _, g in countries])

SEA = (198, 219, 232)
PALETTE = {1: "#efc9a6", 2: "#cfe0b0", 3: "#f3e2a6", 4: "#cdc8e6", 5: "#efbccb",
           6: "#b2dad1", 7: "#e3cfaa", 8: "#d8b4a0", 9: "#e6c3e0"}


def figure(bounds, transparent):
    w, s, e, n = bounds
    fig = plt.figure(figsize=(TILE / DPI, TILE / DPI), dpi=DPI)
    ax = fig.add_axes([0, 0, 1, 1])
    ax.set_xlim(w, e); ax.set_ylim(s, n); ax.axis("off")
    if transparent:
        fig.patch.set_alpha(0); ax.patch.set_alpha(0)
    else:
        c = tuple(v / 255 for v in SEA)
        fig.patch.set_facecolor(c); ax.set_facecolor(c)
    return fig, ax


def to_array(fig):
    fig.canvas.draw()
    a = np.asarray(fig.canvas.buffer_rgba()).copy()
    plt.close(fig)
    return a


def lines_layer(bounds, layers):
    fig, ax = figure(bounds, transparent=True)
    for segs, colour, width_px in layers:
        ax.add_collection(LineCollection(segs, colors=colour, linewidths=width_px * PT,
                                         capstyle="round", joinstyle="round"))
    return to_array(fig)


def fill(ax, g, colour):
    verts, codes = [], []
    for p in shapely.get_parts(g):
        if p.geom_type != "Polygon":
            continue
        for ring in [p.exterior, *p.interiors]:
            c = list(ring.coords)
            verts += c
            codes += [MplPath.MOVETO] + [MplPath.LINETO] * (len(c) - 2) + [MplPath.CLOSEPOLY]
    if verts:
        ax.add_patch(PathPatch(MplPath(verts, codes), facecolor=colour, edgecolor="none"))


def composite(base, rgba):
    a = rgba[..., 3:4].astype(np.float32) / 255
    return base.astype(np.float32) * (1 - a) + rgba[..., :3].astype(np.float32) * a


with rasterio.open(relief_tif) as srcr:
    for row in range(2):
        for col in range(4):
            w, e = -180 + 90 * col, -90 + 90 * col
            n, s = 90 - 90 * row, -90 * row
            bounds = (w, s, e, n)
            win = window_from_bounds(w, s, e, n, srcr.transform)
            relief = srcr.read(window=win, out_shape=(3, TILE, TILE), resampling=Resampling.lanczos,
                               boundless=True, fill_value=0)
            relief = np.moveaxis(relief, 0, -1)

            geo = composite(relief, lines_layer(bounds, [
                (border_segs, (0.30, 0.22, 0.18, 0.55), 1.1),
                (coast_segs, (0.22, 0.33, 0.42, 0.85), 0.9),
            ]))

            fig, ax = figure(bounds, transparent=False)
            for props, g in countries:
                fill(ax, g, PALETTE.get(props.get("MAPCOLOR9"), "#dddddd"))
            for g in lakes:
                fill(ax, g, tuple(v / 255 for v in SEA))
            flat = to_array(fig)[..., :3].astype(np.float32)
            sea = np.abs(flat - np.array(SEA)).sum(axis=2) < 12

            lum = relief.astype(np.float32).mean(axis=2)
            blur = np.asarray(Image.fromarray(lum.astype(np.uint8)).filter(ImageFilter.BoxBlur(48))).astype(np.float32)
            shade = np.clip(lum / np.maximum(blur, 1), 0.6, 1.25)
            strength = np.where(sea, 0.0, 0.55)[..., None]
            pol = flat * (1 - strength + strength * shade[..., None])
            pol = composite(pol, lines_layer(bounds, [
                (border_segs, (0.35, 0.35, 0.35, 0.9), 1.1),
                (coast_segs, (0.22, 0.33, 0.42, 0.85), 0.9),
            ]))

            name = f"r{row}_c{col}"
            Image.fromarray(np.clip(geo, 0, 255).round().astype(np.uint8)).save(out / f"globe_geo_{name}.jpg", quality=90)
            Image.fromarray(np.clip(pol, 0, 255).round().astype(np.uint8)).save(out / f"globe_pol_{name}.jpg", quality=90)
            print("tile", name, bounds, flush=True)
