"""Download real air temperatures from Copernicus (ERA5) and prepare them for the globe's Temperature map mode.

Source: ERA5 hourly data on single levels, variable 2m_temperature (air temperature 2 m above the ground),
from the Copernicus Climate Change Service, through the Climate Data Store (CDS) API.
Contains modified Copernicus Climate Change Service information.

Output: Assets/StreamingAssets/Weather/t2m/
  YYYY-MM-DD.bin  one file per day: 24 hourly frames (00:00 to 23:00 UTC), each a grid of 16-bit unsigned
                  little-endian values, row 0 = latitude -90 (south), column 0 = longitude -180 (west).
                  Temperature in degrees C = value * 0.01 - 100.
  index.json      the grid and the list of days available; the game reads this first.

Before the first run (once):
  1. Make a free account at https://cds.climate.copernicus.eu and log in.
  2. Open https://cds.climate.copernicus.eu/datasets/reanalysis-era5-single-levels, go to "Download",
     and accept the licence at the bottom of the form.
  3. Copy your Personal Access Token from https://cds.climate.copernicus.eu/profile and save a text file
     C:\\Users\\<you>\\.cdsapirc with these two lines:
         url: https://cds.climate.copernicus.eu/api
         key: <your token>

Run from the repository folder, inside the conda environment:
  conda activate weatherreport-tools
  python tools/weatherprep/build_temperature.py                      # 30 Dec 2002 to 31 Jan 2003
  python tools/weatherprep/build_temperature.py --end 2003-03-31     # add more days later

Copernicus queues requests: each month can take from a few minutes to an hour to be prepared.
Downloads are kept in tools/data_raw/era5/, so a second run only converts.
"""
import argparse
import datetime as dt
import json
import sys
import time
import zipfile
from pathlib import Path

import numpy as np

REPO = Path(__file__).resolve().parents[2]
RAW = REPO / "tools" / "data_raw" / "era5"
OUT = REPO / "Assets" / "StreamingAssets" / "Weather" / "t2m"
DATASET = "reanalysis-era5-single-levels"
SCALE, OFFSET = 0.01, -100.0           # degrees C = value * SCALE + OFFSET
CHECK_PLACE = ("Bucharest", 44.43, 26.10)


def parse_date(text):
    return dt.date.fromisoformat(text)


def months(start, end):
    """(year, month, [days]) for every month touching start..end, inclusive."""
    d = start.replace(day=1)
    while d <= end:
        nxt = (d.replace(day=28) + dt.timedelta(days=4)).replace(day=1)
        days = [x for x in range(1, (nxt - d).days + 1) if start <= d.replace(day=x) <= end]
        yield d.year, d.month, days
        d = nxt


def has_credentials():
    import os
    return (Path.home() / ".cdsapirc").exists() or os.environ.get("CDSAPI_KEY")


def ask_for_token():
    """First run: ask for the Copernicus token and save it in the user's home folder as .cdsapirc."""
    print()
    print("Copernicus needs your personal token once.")
    print("  1. Open https://cds.climate.copernicus.eu/profile (log in if asked).")
    print("  2. Copy the token shown as 'API Token' (or 'Personal Access Token').")
    print("  3. Paste it here (right-click pastes in this window) and press Enter.")
    token = input("Token: ").strip().strip('"').strip("'")
    if token.lower().startswith("key:"):
        token = token[4:].strip()
    if ":" in token:                       # old format "<user id>:<token>": only the token part is used now
        token = token.split(":")[-1].strip()
    if len(token) < 20 or " " in token:
        sys.exit("That doesn't look like a token. Run the script again and paste only the token.")
    rc = Path.home() / ".cdsapirc"
    rc.write_text(f"url: https://cds.climate.copernicus.eu/api\nkey: {token}\n", encoding="utf-8")
    print(f"Saved in {rc}. You won't be asked again.\n")


def download(year, month, days, grid, path):
    import cdsapi
    path.parent.mkdir(parents=True, exist_ok=True)
    part = path.with_suffix(".part")
    request = {
        "product_type": ["reanalysis"],
        "variable": ["2m_temperature"],
        "year": [f"{year}"],
        "month": [f"{month:02d}"],
        "day": [f"{d:02d}" for d in days],
        "time": [f"{h:02d}:00" for h in range(24)],
        "grid": [grid, grid],
        "data_format": "netcdf",
        "download_format": "unarchived",
    }
    print(f"asking Copernicus for {year}-{month:02d}, days {days[0]}-{days[-1]} (24 hours each, {grid} degree grid)")
    t0 = time.time()
    cdsapi.Client().retrieve(DATASET, request).download(str(part))
    # The CDS sometimes answers with a zip even when asked not to: take the NetCDF out of it.
    if part.read_bytes()[:2] == b"PK":
        with zipfile.ZipFile(part) as z:
            name = next(n for n in z.namelist() if n.endswith(".nc"))
            path.write_bytes(z.read(name))
        part.unlink()
    else:
        part.replace(path)
    print(f"  downloaded {path.name} ({path.stat().st_size / 1e6:.0f} MB) in {(time.time() - t0) / 60:.1f} min")


def open_temperature(path):
    """The NetCDF as an array (time, latitude, longitude) in kelvin: latitude south to north,
    longitude from -180 east to 180, plus the UTC time of each frame."""
    import xarray as xr
    ds = xr.open_dataset(path)
    da = ds["t2m"] if "t2m" in ds else ds[list(ds.data_vars)[0]]
    tname = "valid_time" if "valid_time" in da.dims else "time"
    for d in list(da.dims):
        if d in (tname, "latitude", "longitude"):
            continue
        # e.g. 'expver' when final ERA5 and the early release ERA5T are mixed: keep whichever has data.
        da = da.squeeze(d, drop=True) if da.sizes[d] == 1 else da.max(d, skipna=True)
    da = da.transpose(tname, "latitude", "longitude").sortby("latitude")
    lon = da["longitude"].values
    da = da.assign_coords(longitude=np.where(lon >= 180, lon - 360, lon)).sortby("longitude")
    times = [np.datetime64(t, "s").astype(dt.datetime) for t in da[tname].values]
    return da, times


def check_grid(da, step):
    lat, lon = da["latitude"].values, da["longitude"].values
    ok = (np.allclose(np.diff(lat), step) and np.isclose(lat[0], -90) and np.isclose(lat[-1], 90)
          and np.allclose(np.diff(lon), step) and np.isclose(lon[0], -180) and len(lon) == round(360 / step))
    if not ok:
        sys.exit(f"Unexpected grid: latitude {lat[0]}..{lat[-1]} ({len(lat)}), longitude {lon[0]}..{lon[-1]} "
                 f"({len(lon)}); expected a whole-world {step} degree grid.")
    return len(lon), len(lat)


def convert(path, start, end, step):
    da, times = open_temperature(path)
    width, height = check_grid(da, step)
    by_day = {}
    for i, t in enumerate(times):
        by_day.setdefault(t.date(), {})[t.hour] = i
    OUT.mkdir(parents=True, exist_ok=True)
    written = 0
    for day in sorted(by_day):
        if not start <= day <= end:
            continue
        hours = by_day[day]
        if sorted(hours) != list(range(24)):
            print(f"  {day}: only {len(hours)} of 24 hours in {path.name}, skipped")
            continue
        celsius = da.isel({da.dims[0]: [hours[h] for h in range(24)]}).values.astype(np.float32) - 273.15
        if np.isnan(celsius).any():
            print(f"  {day}: has missing values, skipped")
            continue
        raw = np.clip(np.round((celsius - OFFSET) / SCALE), 0, 65535).astype("<u2")
        (OUT / f"{day.isoformat()}.bin").write_bytes(raw.tobytes())
        name, plat, plon = CHECK_PLACE
        r, c = round((plat + 90) / step), round((plon + 180) / step) % width
        print(f"  {day}: {celsius.min():6.1f} to {celsius.max():5.1f} C, world mean {celsius.mean():5.1f} C, "
              f"{name} at 12:00 UTC {celsius[12, r, c]:5.1f} C")
        written += 1
    return width, height, written


def write_index(width, height, step):
    frame_bytes = width * height * 2
    days = []
    for f in sorted(OUT.glob("*.bin")):
        if f.stat().st_size == 24 * frame_bytes:
            days.append(f.stem)
        else:
            print(f"  ignoring {f.name}: made with a different grid (delete it, or rebuild with that --grid)")
    index = {
        "variable": "2m_temperature",
        "source": "ERA5 hourly data on single levels, Copernicus Climate Change Service",
        "units": "degC", "scale": SCALE, "offset": OFFSET,
        "step": step, "width": width, "height": height, "west": -180.0, "south": -90.0,
        "framesPerDay": 24, "days": days,
    }
    (OUT / "index.json").write_text(json.dumps(index, indent=1), encoding="utf-8")
    return days


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--start", type=parse_date, default=dt.date(2002, 12, 30), help="first day, default %(default)s")
    parser.add_argument("--end", type=parse_date, default=dt.date(2003, 1, 31), help="last day, default %(default)s")
    parser.add_argument("--grid", type=float, default=0.5, choices=[0.25, 0.5, 1.0],
                        help="degrees between grid points (default %(default)s; 0.25 = ERA5's own, 4x the size)")
    args = parser.parse_args()
    if args.end < args.start:
        sys.exit("--end is before --start.")

    width = height = None
    for year, month, days in months(args.start, args.end):
        path = RAW / f"t2m_{year}-{month:02d}_{days[0]:02d}-{days[-1]:02d}_{args.grid}deg.nc"
        if not path.exists():
            if not has_credentials():
                ask_for_token()
            download(year, month, days, args.grid, path)
        print(f"converting {path.name}")
        width, height, n = convert(path, args.start, args.end, args.grid)

    days = write_index(width, height, args.grid)
    if not days:
        sys.exit("No complete days were converted.")
    size = sum((OUT / f"{d}.bin").stat().st_size for d in days) / 1e6
    print(f"Done: {len(days)} days from {days[0]} to {days[-1]} in {OUT.relative_to(REPO)} ({size:.0f} MB).")


if __name__ == "__main__":
    main()
