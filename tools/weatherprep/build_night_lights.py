"""Make the city-lights picture for the globe's night side.

Downloads NASA's Black Marble 2016 night-lights map (grayscale, 3 km per pixel, free to use, credit NASA Earth
Observatory) and writes Assets/_Project/Resources/Globe/NightLights.png: the whole world in one grayscale picture,
longitude -180 (left) to 180, latitude 90 (top) to -90. SunClock loads it and the globe shader shows it at night.

The faint glow of deserts, snow and ice in the source is removed, so mostly lights remain.

Run from the repository folder, inside the conda environment:
  conda activate weatherreport-tools
  python tools/weatherprep/build_night_lights.py

Options:
  --size N          width of the picture in pixels (default 16384, height is half; 8192 is lighter on memory)
  --source FILE     use a Black Marble file you downloaded yourself (GeoTIFF or JPEG) instead of downloading
  --keep-background don't remove the faint background glow
"""
import argparse
import sys
import time
import urllib.request
from pathlib import Path

import numpy as np
from PIL import Image
from scipy import ndimage

REPO = Path(__file__).resolve().parents[2]
RAW = REPO / "tools" / "data_raw" / "blackmarble"
OUT = REPO / "Assets" / "_Project" / "Resources" / "Globe" / "NightLights.png"
URL = ("https://assets.science.nasa.gov/content/dam/science/esd/eo/images/imagerecords/"
       "144000/144897/BlackMarble_2016_3km_gray_geo.tif")

BLOCK = 4               # background is estimated on 4 x 4 pixel blocks (about 12 km) ...
WINDOW = 9              # ... looking at 9 x 9 blocks around each one (about 110 km)
BACKGROUND_CAP = 50     # never treat anything brighter than this (0-255) as background: that's real light
NOISE = 3               # values this close to the background are noise


def download(path: Path):
    path.parent.mkdir(parents=True, exist_ok=True)
    part = path.with_suffix(path.suffix + ".part")
    print(f"downloading {URL}")
    last = [0.0]

    def progress(blocks, block_size, total):
        now = time.time()
        if now - last[0] < 1 and blocks * block_size < total:
            return
        last[0] = now
        done = blocks * block_size / 1e6
        print(f"  {done:.0f} MB" + (f" of {total / 1e6:.0f} MB" if total > 0 else ""), end="\r", flush=True)

    urllib.request.urlretrieve(URL, part, progress)
    part.replace(path)
    print(f"\nsaved {path}")


def read(path: Path) -> np.ndarray:
    """The source as a 2D uint8 array, checking that it covers the whole world."""
    if path.suffix.lower() in (".tif", ".tiff"):
        import rasterio
        with rasterio.open(path) as src:
            b = src.bounds
            if src.crs is not None and (abs(b.left + 180) > 0.1 or abs(b.right - 180) > 0.1
                                        or abs(b.top - 90) > 0.1 or abs(b.bottom + 90) > 0.1):
                sys.exit(f"{path.name} doesn't cover the whole world (bounds {tuple(b)}); expected -180, -90, 180, 90.")
            data = src.read(1) if src.count < 3 else src.read([1, 2, 3]).mean(axis=0)
    else:
        Image.MAX_IMAGE_PIXELS = None
        data = np.asarray(Image.open(path).convert("L"))
    if data.shape[1] != 2 * data.shape[0]:
        sys.exit(f"{path.name} is {data.shape[1]} x {data.shape[0]}; a whole-world map is twice as wide as tall.")
    if data.dtype != np.uint8:
        hi = float(np.percentile(data, 99.99)) or 1.0
        data = np.clip(data / hi * 255.0, 0, 255)
    return data.astype(np.uint8)


def remove_background(data: np.ndarray) -> np.ndarray:
    """Subtracts the smooth, faint glow (deserts, snow, ice, haze) and keeps the sharp points of light."""
    h, w = data.shape
    hb, wb = h // BLOCK, w // BLOCK
    blocks = data[:hb * BLOCK, :wb * BLOCK].reshape(hb, BLOCK, wb, BLOCK).min(axis=(1, 3)).astype(np.float32)
    # A low percentile over a wide window, so a lit city doesn't count as background; wrap round at the date line.
    bg = ndimage.percentile_filter(blocks, 20, size=WINDOW, mode="wrap")
    bg = ndimage.uniform_filter(bg, size=3, mode="wrap")
    bg = np.minimum(bg, BACKGROUND_CAP)
    bg = ndimage.zoom(bg, (h / hb, w / wb), order=1, mode="nearest", grid_mode=True)[:h, :w]

    lights = data.astype(np.float32) - bg - NOISE
    lights = np.clip(lights / np.maximum(255.0 - bg - NOISE, 1.0) * 255.0, 0, 255)
    return lights.astype(np.uint8)


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--size", type=int, default=16384, help="width in pixels (default %(default)s); height is half")
    parser.add_argument("--source", type=Path, help="a Black Marble file you downloaded yourself")
    parser.add_argument("--keep-background", action="store_true", help="don't remove the faint background glow")
    args = parser.parse_args()
    if args.size % 2 or not 1024 <= args.size <= 16384:
        sys.exit("--size must be an even number from 1024 to 16384 (Unity's largest texture).")

    source = args.source or RAW / Path(URL).name
    if not source.exists():
        if args.source:
            sys.exit(f"{source} not found.")
        download(source)

    t0 = time.time()
    data = read(source)
    print(f"read {source.name}: {data.shape[1]} x {data.shape[0]} px")

    if args.keep_background:
        lights = data
    else:
        lights = remove_background(data)
        print(f"background removed: {np.mean(data > 20) * 100:.1f}% of the source was brighter than 20, "
              f"{np.mean(lights > 20) * 100:.1f}% is now")

    size = (args.size, args.size // 2)
    image = Image.fromarray(lights, "L")
    if size != image.size:
        smaller = size[0] < image.size[0]
        image = image.resize(size, Image.Resampling.BOX if smaller else Image.Resampling.BILINEAR)

    OUT.parent.mkdir(parents=True, exist_ok=True)
    image.save(OUT, optimize=False)
    print(f"wrote {OUT.relative_to(REPO)} ({size[0]} x {size[1]} px, {OUT.stat().st_size / 1e6:.1f} MB) "
          f"in {time.time() - t0:.0f} s")
    print("Switch to Unity: it imports the picture (compressed to about 90 MB of video memory at 16384 px, 22 MB at 8192).")


if __name__ == "__main__":
    main()
