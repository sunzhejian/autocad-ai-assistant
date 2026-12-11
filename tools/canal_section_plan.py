"""Create an offline AIPLAN JSON plan from a metre-based canal section CSV."""
import argparse
import csv
import json
import math
from pathlib import Path
import sys


MAX_POINTS = 10_000
MAX_COMMANDS = 400
MAX_ABS_METRES = 100_000  # CAD limit is 1e8 after conversion to millimetres.
FIELDS = {"station_m", "elevation_m"}


def metre(value):
    try:
        result = float(value)
    except (TypeError, ValueError):
        raise ValueError("expected a numeric value in metres") from None
    if not math.isfinite(result) or abs(result) > MAX_ABS_METRES:
        raise ValueError("coordinate must be finite and between -100000 and 100000 m")
    return result


def read_points(stream):
    reader = csv.DictReader(stream, strict=True)
    columns = reader.fieldnames or []
    if len(columns) != len(FIELDS) or set(columns) != FIELDS:
        raise ValueError("CSV header must contain station_m,elevation_m")
    points = []
    for row in reader:
        try:
            if None in row:
                raise ValueError("too many columns")
            x, y = metre(row["station_m"]), metre(row["elevation_m"])
            if points and x * 1000 <= points[-1][0] * 1000:
                raise ValueError("stations must strictly increase in CAD units; do not sort or deduplicate survey points")
            if len(points) >= MAX_POINTS:
                raise ValueError(f"section exceeds {MAX_POINTS} points")
        except ValueError as exc:
            raise ValueError(f"CSV line {reader.line_num}: {exc}") from None
        points.append([x, y])
    if len(points) < 2:
        raise ValueError("at least two survey points are required")
    return points


def water_intervals(points, level):
    intervals = []
    for (x0, z0), (x1, z1) in zip(points, points[1:]):
        wet0, wet1 = z0 < level, z1 < level
        if not (wet0 or wet1):
            continue
        start, end = x0, x1
        if wet0 != wet1:
            # Interpolate from the nearer endpoint. This also preserves a surveyed
            # station exactly when its elevation equals the supplied water level.
            if abs(level - z0) <= abs(level - z1):
                crossing = x0 + (x1 - x0) * ((level - z0) / (z1 - z0))
            else:
                crossing = x1 + (x0 - x1) * ((level - z1) / (z0 - z1))
            crossing = min(x1, max(x0, crossing))
            if wet0:
                end = crossing
            else:
                start = crossing
        if end * 1000 <= start * 1000:
            continue
        if intervals and intervals[-1][1] == start:
            intervals[-1][1] = end
        else:
            intervals.append([start, end])
    return intervals


def make_plan(points, level=None):
    profile = "CADAI_SECTION_PROFILE"
    water = "CADAI_SECTION_WATER"
    commands = [
        {"type": "layer", "name": profile, "color": 7},
        {"type": "polyline", "points": points, "closed": False, "layer": profile},
    ]
    if level is not None:
        intervals = water_intervals(points, level)
        if len(commands) + 1 + len(intervals) > MAX_COMMANDS:
            raise ValueError("too many wetted intervals for one CAD plan; split the section")
        if intervals:
            commands.append({"type": "layer", "name": water, "color": 4})
        for left, right in intervals:
            commands.append({"type": "line", "points": [[left, level], [right, level]], "layer": water})
    return {"sourceUnit": "m", "coordinateUnit": "source", "commands": commands}


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("csv", type=Path, help="UTF-8 CSV with station_m,elevation_m")
    destination = parser.add_mutually_exclusive_group(required=True)
    destination.add_argument("--output", type=Path, help="new UTF-8 JSON file for AIPLAN")
    destination.add_argument("--stdout", action="store_true", help="write just the plan to standard output")
    parser.add_argument("--water-level-m", help="optional horizontal water surface in the section's elevation datum")
    args = parser.parse_args(argv)
    try:
        level = metre(args.water_level_m) if args.water_level_m is not None else None
        with args.csv.open(encoding="utf-8-sig", newline="") as stream:
            plan = make_plan(read_points(stream), level)
        if args.stdout:
            json.dump(plan, sys.stdout, allow_nan=False, separators=(",", ":"))
            return 0
        result = json.dumps(plan, ensure_ascii=False, allow_nan=False, indent=2)
        with args.output.open("x", encoding="utf-8") as stream:
            stream.write(result + "\n")
    except (OSError, ValueError, csv.Error) as exc:
        parser.exit(2, f"error: {exc}\n")
    print(f"Saved {args.output.name}: {len(plan['commands'])} CAD commands.")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
