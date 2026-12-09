"""Build the streaming globe tile pyramid (geographic + political map modes) for the whole world.

Level 0 is the world in 4 x 2 tiles of 90 degrees; every level splits each tile into 4.
Each tile is 1024 x 1024 px in plain latitude/longitude, plus a 129 x 129 height grid for 3D terrain. Tiles with no land are skipped from level 3 on
(the globe shows the parent tile there). Level 5 is about 300 m per pixel at the equator.

Sources (all public domain or free for any use):
  - ETOPO 2022 15 arc-second surface elevation tiles (NOAA)     -> terrain shading
  - Natural Earth HYP_HR_SR_OB_DR raster                        -> base colours
  - Natural Earth 1:10m vectors                                 -> coastlines, borders, rivers, lakes, countries

Run from the repository folder, inside the conda environment:
  conda activate weatherreport-tools
  python tools/weatherprep/build_world_tiles.py

Options:
  --max-level N     deepest level to build (default 5; 3 is a quick preview)
  --workers N       parallel processes (default: CPU cores - 1, at most 8)
  --region W S E N  only build tiles inside this box (for testing), e.g. --region -30 30 45 75
  --only geo|pol|height   rebuild only one kind of file, e.g. --only height after changing --height-grid
  --height-grid N   heights per tile edge for 3D mountains (default 129; 65 is lighter for weak PCs)
  --geo-borders     draw country borders on the geographic map too (off by default; the political map has them)
"""
import argparse
import json
import os
import sys
import time
import urllib.request
from concurrent.futures import ProcessPoolExecutor, as_completed
from pathlib import Path

import numpy as np

REPO = Path(__file__).resolve().parents[2]
RAW = REPO / "tools" / "data_raw"
WORK = REPO / "tools" / "data_work"
ETOPO_DIR = RAW / "etopo15s"
NE_DIR = RAW / "naturalearth"
NE_RASTER = NE_DIR / "HYP_HR_SR_OB_DR.tif"
GEOJSON_DIR = NE_DIR / "geojson"
OUT = REPO / "Assets" / "StreamingAssets" / "GlobeTiles"

TILE = 1024
HEIGHT_GRID = 129         # default heights per tile edge for the 3D mesh (128 x 128 quads); see --height-grid
GEOJSON_URL = "https://raw.githubusercontent.com/nvkelso/natural-earth-vector/master/geojson/{}.geojson"
LAYERS = ["ne_10m_land", "ne_10m_minor_islands", "ne_10m_lakes", "ne_10m_lakes_europe",
          "ne_10m_admin_0_countries", "ne_10m_rivers_lake_centerlines", "ne_10m_rivers_europe",
          "ne_10m_rivers_north_america"]


# ----------------------------------------------------------------------------- setup (main process)

def download_geojson():
    GEOJSON_DIR.mkdir(parents=True, exist_ok=True)
    for name in LAYERS:
        path = GEOJSON_DIR / f"{name}.geojson"
        if not path.exists():
            print(f"downloading {name}.geojson")
            urllib.request.urlretrieve(GEOJSON_URL.format(name), path)


def build_vrt():
    """Write a GDAL VRT that mosaics all ETOPO tiles into one world grid (no GDAL Python bindings needed)."""
    files = sorted(ETOPO_DIR.glob("ETOPO_2022_v1_15s_*_surface.tif"))
    if not files:
        sys.exit(f"No ETOPO tiles found in {ETOPO_DIR}. Run tools/download_etopo.ps1 first.")
    width, height = 360 * 240, 180 * 240
    sources = []
    for f in files:
        code = f.name.split("_")[4]            # e.g. N60E015
        lat = int(code[1:3]) * (1 if code[0] == "N" else -1)
        lon = int(code[4:7]) * (1 if code[3] == "E" else -1)
        x_off, y_off = (lon + 180) * 240, (90 - lat) * 240
        sources.append(f"""    <ComplexSource>
      <SourceFilename relativeToVRT="0">{f.resolve()}</SourceFilename>
      <SourceBand>1</SourceBand>
      <SrcRect xOff="0" yOff="0" xSize="3600" ySize="3600"/>
      <DstRect xOff="{x_off}" yOff="{y_off}" xSize="3600" ySize="3600"/>
      <NODATA>-99999</NODATA>
    </ComplexSource>""")
    vrt = f"""<VRTDataset rasterXSize="{width}" rasterYSize="{height}">
  <SRS>EPSG:4326</SRS>
  <GeoTransform>-180, {1 / 240!r}, 0, 90, 0, {-1 / 240!r}</GeoTransform>
  <VRTRasterBand dataType="Float32" band="1">
    <NoDataValue>-99999</NoDataValue>
{chr(10).join(sources)}
  </VRTRasterBand>
</VRTDataset>
"""
    WORK.mkdir(parents=True, exist_ok=True)
    path = WORK / "etopo15s.vrt"
    path.write_text(vrt, encoding="utf-8")
    print(f"ETOPO mosaic: {len(files)} of 288 tiles")
    return path


def clean_natural_earth():
    """Copy of the Natural Earth raster with its printed rivers removed (median filter), used for colours only.
    Without this, the blurred colours show pale blue smudges along rivers when zoomed in."""
    import rasterio
    from PIL import Image, ImageFilter
    Image.MAX_IMAGE_PIXELS = None
    clean = WORK / "ne_colours_clean.tif"
    if clean.exists():
        return clean
    print("preparing Natural Earth colours (one time, a few minutes)")
    with rasterio.open(NE_RASTER) as src:
        profile = src.profile
        rgb = np.moveaxis(src.read([1, 2, 3]), 0, -1)
    rgb = np.asarray(Image.fromarray(rgb).filter(ImageFilter.MedianFilter(5)))
    profile.update(count=3, dtype="uint8", compress="deflate", tiled=True, blockxsize=512, blockysize=512,
                   photometric="RGB", BIGTIFF="IF_SAFER")
    WORK.mkdir(parents=True, exist_ok=True)
    with rasterio.open(clean, "w", **profile) as dst:
        dst.write(np.moveaxis(rgb, -1, 0))
    return clean


def tile_bounds(level, row, col):
    span = 90.0 / (2 ** level)
    west = -180.0 + col * span
    north = 90.0 - row * span
    return west, north - span, west + span, north


def plan_tiles(max_level, region, land_tree, land_geoms):
    from shapely.geometry import box
    tasks = []
    for level in range(max_level + 1):
        n = 2 ** level
        for row in range(2 * n):
            for col in range(4 * n):
                b = tile_bounds(level, row, col)
                if region and (b[2] <= region[0] or b[0] >= region[2] or b[3] <= region[1] or b[1] >= region[3]):
                    continue
                if level >= 3:
                    tb = box(*b)
                    if not any(land_geoms[i].intersects(tb) for i in land_tree.query(tb)):
                        continue
                tasks.append((level, row, col))
    return tasks


# ----------------------------------------------------------------------------- worker state

W = {}


def init_worker(vrt_path, ne_path, kinds, geo_borders, height_grid):
    import rasterio
    import shapely
    from shapely.geometry import shape
    from shapely.strtree import STRtree

    def load(name, keep=lambda p: True):
        path = GEOJSON_DIR / f"{name}.geojson"
        items = []
        if not path.exists():
            return items
        for f in json.loads(path.read_text(encoding="utf-8"))["features"]:
            if f["geometry"] is None or not keep(f["properties"]):
                continue
            g = shape(f["geometry"])
            items.append((f["properties"], g if g.is_valid else g.buffer(0)))
        return items

    def explode_lines(items, boundary):
        out = []
        for props, g in items:
            for part in shapely.get_parts(g.boundary if boundary else g):
                for line in shapely.get_parts(part):
                    if not line.is_empty:
                        out.append((props, line))
        return out

    land = [g for _, g in load("ne_10m_land") + load("ne_10m_minor_islands")]
    lakes = [(p, g) for p, g in load("ne_10m_lakes") + load("ne_10m_lakes_europe")]
    countries = load("ne_10m_admin_0_countries")
    rivers = load("ne_10m_rivers_lake_centerlines", lambda p: p.get("featurecla") == "River")
    rivers_extra = load("ne_10m_rivers_europe") + load("ne_10m_rivers_north_america")

    W["land"] = land
    W["land_tree"] = STRtree(land)
    W["lakes"] = [g for _, g in lakes]
    W["lake_rank"] = [p.get("scalerank") or 0 for p, _ in lakes]
    W["lake_tree"] = STRtree(W["lakes"])
    W["countries"] = [g for _, g in countries]
    W["country_colour"] = [int(p.get("MAPCOLOR9") or 0) for p, _ in countries]
    W["country_tree"] = STRtree(W["countries"])

    def line_index(items):
        geoms = [g for _, g in items]
        return {"geoms": geoms, "props": [p for p, _ in items], "tree": STRtree(geoms)}

    W["coast"] = line_index(explode_lines([({}, g) for g in land] + lakes, boundary=True))
    W["borders"] = line_index(explode_lines(countries, boundary=True))
    W["rivers"] = line_index(explode_lines(rivers, boundary=False))
    W["rivers_extra"] = line_index(explode_lines(rivers_extra, boundary=False))
    W["kinds"] = set(kinds)
    W["geo_borders"] = geo_borders
    W["height_grid"] = height_grid
    W["etopo"] = rasterio.open(vrt_path)
    W["ne"] = rasterio.open(ne_path)


# ----------------------------------------------------------------------------- per-tile rendering

HYPSO = [(-50, (150, 182, 140)), (0, (156, 188, 142)), (150, (170, 196, 150)), (400, (196, 206, 160)),
         (800, (212, 202, 162)), (1200, (200, 178, 140)), (1800, (180, 158, 128)), (2400, (170, 160, 150)),
         (3000, (214, 210, 206)), (4000, (246, 246, 246))]
PALETTE = {1: (239, 201, 166), 2: (207, 224, 176), 3: (243, 226, 166), 4: (205, 200, 230), 5: (239, 188, 203),
           6: (178, 218, 209), 7: (227, 207, 170), 8: (216, 180, 160), 9: (230, 195, 224)}
SEA_POL = np.array((198, 219, 232), np.float32)
LAKE = np.array((128, 172, 208), np.float32)
PAD = 3


def warp(src, bands, bounds_padded, size, resampling, src_nodata):
    """Resample part of a lat/lon raster onto a size x size grid covering bounds_padded.
    GDAL reads only the needed part of the source, in chunks, so large tiles stay memory-friendly."""
    import rasterio
    from rasterio.transform import from_bounds
    from rasterio.warp import reproject
    w, s, e, n = bounds_padded
    out = np.zeros((len(bands), size, size), np.float32)
    for k, b in enumerate(bands):
        reproject(source=rasterio.band(src, b), destination=out[k], src_nodata=src_nodata,
                  dst_transform=from_bounds(w, s, e, n, size, size), dst_crs=src.crs,
                  dst_nodata=0, resampling=resampling, warp_mem_limit=256)
    return out


def hillshade(z, north, ppd, exaggeration):
    rows = z.shape[0]
    lats = north - (np.arange(rows) + 0.5) / ppd
    dy = 111_320.0 / ppd
    dx = (dy * np.maximum(np.cos(np.radians(lats)), 0.02))[:, None]
    gy, gx = np.gradient(z * exaggeration)
    gx = gx / dx
    gy = -gy / dy
    slope = np.arctan(np.hypot(gx, gy))
    aspect = np.arctan2(-gx, -gy)
    alt = np.radians(45)
    total = np.zeros_like(z)
    for az_deg, weight in ((315, 0.5), (270, 0.2), (0, 0.2), (225, 0.1)):
        total += weight * (np.sin(alt) * np.cos(slope) + np.cos(alt) * np.sin(slope) * np.cos(np.radians(az_deg) - aspect))
    return np.clip(total, 0, 1) / np.sin(alt)


def render_tile(task):
    import matplotlib
    matplotlib.use("Agg")
    import matplotlib.pyplot as plt
    from matplotlib.collections import LineCollection
    from PIL import Image, ImageFilter
    from rasterio import features
    from rasterio.enums import Resampling
    from rasterio.transform import from_bounds
    from shapely.geometry import box

    level, row, col = task
    w, s, e, n = tile_bounds(level, row, col)
    span = e - w
    ppd = TILE / span                         # pixels per degree
    pad_deg = PAD / ppd
    padded = (w - pad_deg, s - pad_deg, e + pad_deg, n + pad_deg)
    size = TILE + 2 * PAD
    inner = (slice(PAD, PAD + TILE), slice(PAD, PAD + TILE))

    # Height grid for the 3D mesh: one height per mesh corner, each the average of the ground around it.
    # Grid cells are centred on the corners, so neighbouring tiles agree exactly along shared edges.
    grid = W["height_grid"]
    half = span / (grid - 1) / 2
    heights = warp(W["etopo"], [1], (w - half, s - half, e + half, n + half), grid,
                   Resampling.average, -99999)[0]
    hd = OUT / "height" / str(level)
    hd.mkdir(parents=True, exist_ok=True)
    # grid x grid little-endian 16-bit integers, metres above sea level, first row = northern edge.
    np.clip(np.round(heights), -32768, 32767).astype("<i2").tofile(hd / f"{row}_{col}.bytes")
    if not (W["kinds"] & {"geo", "pol"}):
        return task

    # Elevation and shading. ETOPO is 240 px/degree; shrink with averaging, grow with bilinear.
    z = warp(W["etopo"], [1], padded, size, Resampling.average if ppd < 240 else Resampling.bilinear, -99999)[0]
    cell_m = 111_320.0 / ppd
    exaggeration = 2.2 * max(1.0, cell_m / 463.0) ** 0.45
    shade_land = hillshade(z, padded[3], ppd, exaggeration)[inner][..., None]
    shade_sea = hillshade(z, padded[3], ppd, exaggeration * 0.27)[inner][..., None]
    z = z[inner]


    # Base colours: Natural Earth (60 px/degree), blurred by ~1.6 of its pixels so its own shading fades.
    ne = warp(W["ne"], [1, 2, 3], padded, size, Resampling.average if ppd < 60 else Resampling.bilinear, None)
    ne_img = Image.fromarray(np.moveaxis(ne, 0, -1).clip(0, 255).astype(np.uint8))
    ne_img = ne_img.filter(ImageFilter.GaussianBlur(max(0.8, 1.6 * ppd / 60)))
    ne_col = np.asarray(ne_img).astype(np.float32)[inner]

    # Masks from the vectors.
    tb = box(w, s, e, n)
    transform = from_bounds(w, s, e, n, TILE, TILE)

    def rasterize(geoms, values=None):
        shapes = [(g, 1 if values is None else v) for g, v in zip(geoms, values or [None] * len(geoms))]
        if not shapes:
            return np.zeros((TILE, TILE), np.uint8)
        return features.rasterize(shapes, out_shape=(TILE, TILE), transform=transform, dtype=np.uint8)

    li = W["land_tree"].query(tb)
    land_mask = rasterize([W["land"][i] for i in li])[..., None].astype(np.float32)
    ki = [i for i in W["lake_tree"].query(tb) if W["lake_rank"][i] <= 2 + 2 * level]
    lake_mask = rasterize([W["lakes"][i] for i in ki])[..., None].astype(np.float32)
    ci = W["country_tree"].query(tb)
    country = rasterize([W["countries"][i] for i in ci], [W["country_colour"][i] for i in ci])

    # Geographic colours.
    hy = np.stack([np.interp(z, [h[0] for h in HYPSO], [h[1][k] for h in HYPSO]) for k in range(3)], axis=-1)
    land_rgb = (0.82 * ne_col + 0.18 * hy) * (0.45 + 0.55 * shade_land)
    sea_rgb = ne_col * (0.86 + 0.14 * shade_sea)
    lake_rgb = LAKE * (0.92 + 0.08 * shade_sea)
    geo = sea_rgb * (1 - land_mask) + land_rgb * land_mask
    geo = geo * (1 - lake_mask) + lake_rgb * lake_mask

    # Political colours.
    lut = np.zeros((256, 3), np.float32)
    for k, v in PALETTE.items():
        lut[k] = v
    has_country = (country > 0)[..., None].astype(np.float32) * land_mask
    pol = SEA_POL * (1 - has_country) + lut[country] * np.clip(0.60 + 0.40 * shade_land, 0, 1.2) * has_country
    pol = pol * (1 - lake_mask) + SEA_POL * lake_mask

    # Lines, thinner and fewer when zoomed out.
    def segments(index, keep=lambda p: True):
        segs = []
        for i in index["tree"].query(tb):
            if keep(index["props"][i]):
                segs.append(np.asarray(index["geoms"][i].coords)[:, :2])
        return segs

    widths = {0: 0.7, 1: 0.8, 2: 0.9}.get(level, 1.0)
    river_rank = {0: 3, 1: 4, 2: 6, 3: 8}.get(level, 99)
    coast = segments(W["coast"], lambda p: (p.get("scalerank") or 0) <= 2 + 2 * level)
    borders = segments(W["borders"])
    rivers = segments(W["rivers"], lambda p: (p.get("scalerank") or 0) <= river_rank)
    rivers_extra = segments(W["rivers_extra"]) if level >= 3 else []

    dpi, pt = 100, 0.72

    def line_layer(layers):
        fig = plt.figure(figsize=(TILE / dpi, TILE / dpi), dpi=dpi)
        ax = fig.add_axes([0, 0, 1, 1])
        ax.set_xlim(w, e); ax.set_ylim(s, n); ax.axis("off")
        fig.patch.set_alpha(0); ax.patch.set_alpha(0)
        for segs, colour, width in layers:
            if segs:
                ax.add_collection(LineCollection(segs, colors=[colour], linewidths=width * widths * pt,
                                                 capstyle="round", joinstyle="round"))
        fig.canvas.draw()
        rgba = np.asarray(fig.canvas.buffer_rgba()).astype(np.float32)
        plt.close(fig)
        return rgba

    def over(base, rgba):
        a = rgba[..., 3:4] / 255
        return base * (1 - a) + rgba[..., :3] * a

    geo_layers = [
        (rivers_extra, (0.36, 0.55, 0.72, 0.9), 0.9),
        (rivers, (0.30, 0.50, 0.70, 1.0), 1.4),
    ]
    if W["geo_borders"]:
        geo_layers.append((borders, (0.32, 0.22, 0.16, 0.6), 1.3))
    geo_layers.append((coast, (0.20, 0.32, 0.42, 0.9), 1.0))
    geo = over(geo, line_layer(geo_layers))
    if "pol" in W["kinds"]:
        pol = over(pol, line_layer([
            (borders, (0.33, 0.33, 0.33, 0.95), 1.4),
            (coast, (0.20, 0.32, 0.42, 0.9), 1.0),
        ]))

    for kind, img in (("geo", geo), ("pol", pol)):
        if kind not in W["kinds"]:
            continue
        d = OUT / kind / str(level)
        d.mkdir(parents=True, exist_ok=True)
        Image.fromarray(np.clip(img, 0, 255).round().astype(np.uint8)).save(d / f"{row}_{col}.jpg", quality=88)
    return task


# ----------------------------------------------------------------------------- main

def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--max-level", type=int, default=5)
    parser.add_argument("--workers", type=int, default=max(1, min(8, (os.cpu_count() or 2) - 1)))
    parser.add_argument("--region", type=float, nargs=4, metavar=("W", "S", "E", "N"))
    parser.add_argument("--only", choices=["geo", "pol", "height"],
                        help="rebuild only one kind of file: geographic pictures, political pictures, or height maps "
                             "(height maps are written in every run)")
    parser.add_argument("--height-grid", type=int, default=HEIGHT_GRID,
                        help="heights per tile edge for the 3D mesh (default %(default)s)")
    parser.add_argument("--geo-borders", action="store_true",
                        help="draw country borders on the geographic map too (the political map always has them)")
    args = parser.parse_args()

    if not NE_RASTER.exists():
        sys.exit(f"Missing {NE_RASTER}. Extract HYP_HR_SR_OB_DR.zip into {NE_DIR}.")
    download_geojson()
    vrt = build_vrt()
    ne_clean = clean_natural_earth() if args.only != "height" else NE_RASTER

    import shapely
    from shapely.geometry import shape
    from shapely.strtree import STRtree
    land = []
    for name in ("ne_10m_land", "ne_10m_minor_islands"):
        for f in json.loads((GEOJSON_DIR / f"{name}.geojson").read_text(encoding="utf-8"))["features"]:
            land.append(shape(f["geometry"]))
    shapely.prepare(land)
    tasks = plan_tiles(args.max_level, args.region, STRtree(land), land)
    print(f"{len(tasks)} tiles to build with {args.workers} workers")

    start = time.time()
    done = 0
    with ProcessPoolExecutor(max_workers=args.workers, initializer=init_worker, initargs=(str(vrt), str(ne_clean), [args.only] if args.only else ["geo", "pol"], args.geo_borders, args.height_grid)) as pool:
        for fut in as_completed([pool.submit(render_tile, t) for t in tasks]):
            fut.result()
            done += 1
            if done % 25 == 0 or done == len(tasks):
                rate = done / (time.time() - start)
                print(f"  {done}/{len(tasks)} tiles, about {(len(tasks) - done) / max(rate, 1e-6) / 60:.0f} min left", flush=True)

    # Manifest: which tiles exist on each level, so the game knows where it can zoom further.
    levels = []
    for level in range(args.max_level + 1):
        d = OUT / ("height" if args.only == "height" else "geo") / str(level)
        levels.append({"tiles": sorted(p.stem for p in d.glob("*.bytes" if args.only == "height" else "*.jpg")) if d.exists() else []})
    (OUT / "tiles.json").write_text(json.dumps({"tileSize": TILE, "heightGrid": args.height_grid, "maxLevel": args.max_level, "levels": levels}),
                                    encoding="utf-8")
    print(f"Done in {(time.time() - start) / 60:.1f} min. Tiles are in {OUT}")


if __name__ == "__main__":
    main()
