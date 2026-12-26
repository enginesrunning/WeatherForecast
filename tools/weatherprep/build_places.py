"""Make the places where the game can drop its pin, and the picture with the country flags.

Output:
  Assets/_Project/Resources/Game/places.json   every country with its flag and 60 random points inside it, and the
                                               UTC offsets of all their time zones from 2000 to 2030 (summer time included)
  Assets/_Project/Resources/UI/flags.png       all flag emojis in one picture

Both files are already in the project, so this only needs to run again to change them (another number of points,
other countries). It needs three packages that the weatherreport-tools environment doesn't have:
  pip install timezonefinder cairosvg tzdata
and the Twemoji pictures, unpacked from https://registry.npmjs.org/@twemoji/svg/-/svg-15.0.0.tgz

Run from the repository folder:
  python tools/weatherprep/build_places.py --twemoji FOLDER_WITH_THE_SVG_FILES

Sources: Natural Earth 1:10m countries and lakes (public domain), Twemoji flags (CC-BY 4.0),
time zone borders from timezonefinder, time zone rules from the IANA tz database.
"""
import argparse
import datetime as dt
import io
import json
import math
import random
from pathlib import Path
from zoneinfo import ZoneInfo

from shapely import STRtree
from shapely.geometry import Point, box, shape
from shapely.prepared import prep

REPO = Path(__file__).resolve().parents[2]
GEO = REPO / "tools" / "data_raw" / "naturalearth" / "geojson"
RESOURCES = REPO / "Assets" / "_Project" / "Resources"

SEED = 2002
MIN_AREA_KM2 = 2000          # smaller countries fit inside one ERA5 grid cell, which would mostly show the sea
MARGIN_DEGREES = 0.3         # keep pins this far from the border where the country is big enough
KM_PER_DEGREE = 111.2

TYPES = {"Sovereign country", "Country", "Sovereignty"}
ALSO = {"IL", "PS", "XK"}    # marked as disputed or indeterminate by Natural Earth
NAMES = {"TZ": "Tanzania", "RS": "Serbia", "US": "United States", "SZ": "Eswatini", "CD": "DR Congo"}
# Natural Earth draws Crimea as part of Russia; no pins there, so the game doesn't take a side.
SKIP_AREAS = [box(32.4, 44.3, 36.7, 46.25)]

# Flag picture: 1024 x 1024 px, cells of 73 x 56 px, each with a 72 x 52 px flag in its top-left corner.
SHEET, CELL_W, CELL_H, FLAG_W, FLAG_H = 1024, 73, 56, 72, 52
COLUMNS = SHEET // CELL_W


def area_km2(geometry):
    """Area with longitudes shrunk at each part's own latitude: good to a few percent, enough for a size limit."""
    parts = getattr(geometry, "geoms", [geometry])
    return sum(p.area * math.cos(math.radians(p.centroid.y)) for p in parts) * KM_PER_DEGREE ** 2


def random_points(geometry, avoid, count, rng):
    inner = geometry
    for margin in (MARGIN_DEGREES, MARGIN_DEGREES / 3):
        smaller = geometry.buffer(-margin)
        if not smaller.is_empty and smaller.area > 0.3 * geometry.area:
            inner = smaller
            break
    # Pick a part by its size, then a point inside its box: quick even for countries spread over many islands.
    parts = [p for p in getattr(inner, "geoms", [inner]) if p.area > 0]
    weights = [area_km2(p) for p in parts]
    prepared = [prep(p) for p in parts]
    points = []
    while len(points) < count:
        i = rng.choices(range(len(parts)), weights)[0]
        west, south, east, north = parts[i].bounds
        lon = rng.uniform(west, east)
        # Evenly spread by area: a degree of longitude covers less ground further north.
        lat = math.degrees(math.asin(rng.uniform(math.sin(math.radians(south)), math.sin(math.radians(north)))))
        p = Point(lon, lat)
        if prepared[i].contains(p) and not avoid(p):
            points.append((round(lat, 3), round(lon, 3)))
    return points


def zone_offsets(name):
    """Times (minutes since 1970, UTC) when the zone's offset changes, and the offset in minutes from then on."""
    zone = ZoneInfo(name)

    def offset(minute):
        t = dt.datetime.fromtimestamp(minute * 60, dt.timezone.utc)
        return round(t.astimezone(zone).utcoffset().total_seconds() / 60)

    start = int(dt.datetime(2000, 1, 1, tzinfo=dt.timezone.utc).timestamp() // 60)
    end = int(dt.datetime(2031, 1, 1, tzinfo=dt.timezone.utc).timestamp() // 60)
    starts, offsets = [start], [offset(start)]
    step = 24 * 60
    for t in range(start, end, step):
        if offset(t + step) == offsets[-1]:
            continue
        low, high = t, t + step
        while high - low > 1:
            middle = (low + high) // 2
            if offset(middle) == offsets[-1]:
                low = middle
            else:
                high = middle
        starts.append(high)
        offsets.append(offset(high))
    return starts, offsets


def flag_picture(twemoji, iso):
    import cairosvg
    from PIL import Image
    name = "-".join(f"{0x1F1E6 + ord(c) - ord('A'):x}" for c in iso)      # RO -> 1f1f7-1f1f4
    svg = (twemoji / f"{name}.svg").read_bytes()
    # The emoji is 36 x 36 units; the flag itself fills rows 5 to 31.
    image = Image.open(io.BytesIO(cairosvg.svg2png(svg, output_width=72, output_height=72))).convert("RGBA")
    return image.crop((0, 10, FLAG_W, 10 + FLAG_H))


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--twemoji", type=Path, required=True, help="folder with the Twemoji .svg files")
    parser.add_argument("--points", type=int, default=60, help="points per country (default %(default)s)")
    args = parser.parse_args()

    from PIL import Image
    from timezonefinder import TimezoneFinder

    lakes = [shape(f["geometry"]) for f in json.loads((GEO / "ne_10m_lakes.geojson").read_text("utf-8"))["features"]]
    tree = STRtree(lakes)

    def avoid(p):
        return any(a.contains(p) for a in SKIP_AREAS) or any(lakes[i].contains(p) for i in tree.query(p))

    rng = random.Random(SEED)
    finder = TimezoneFinder()
    zones, countries = {}, []
    sheet = Image.new("RGBA", (SHEET, SHEET))
    features = json.loads((GEO / "ne_10m_admin_0_countries.geojson").read_text("utf-8"))["features"]
    for feature in sorted(features, key=lambda f: f["properties"]["ADMIN"]):
        info = feature["properties"]
        iso = info["ISO_A2_EH"]
        geometry = shape(feature["geometry"]).buffer(0)
        if (info["TYPE"] not in TYPES and iso not in ALSO) or len(iso) != 2 or area_km2(geometry) < MIN_AREA_KM2:
            continue

        points = random_points(geometry, avoid, args.points, rng)
        numbers = [zones.setdefault(finder.timezone_at(lng=lon, lat=lat), len(zones)) for lat, lon in points]
        flag = len(countries)
        cell = (flag % COLUMNS * CELL_W, flag // COLUMNS * CELL_H)
        sheet.paste(flag_picture(args.twemoji, iso), cell)
        countries.append({
            "name": NAMES.get(iso, info["ADMIN"]), "iso": iso, "flag": flag,
            "latitudes": [p[0] for p in points], "longitudes": [p[1] for p in points], "zones": numbers,
        })

    zone_list = []
    for name in zones:
        starts, offsets = zone_offsets(name)
        zone_list.append({"name": name, "starts": starts, "offsets": offsets})

    for folder in ("Game", "UI"):
        (RESOURCES / folder).mkdir(parents=True, exist_ok=True)
    places = {"countries": countries, "zones": zone_list}
    (RESOURCES / "Game" / "places.json").write_text(json.dumps(places, ensure_ascii=False, separators=(",", ":")), "utf-8")
    sheet.save(RESOURCES / "UI" / "flags.png")
    print(f"{len(countries)} countries, {len(countries) * args.points} points, {len(zone_list)} time zones")


if __name__ == "__main__":
    main()
