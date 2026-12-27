# Draw a canal section from survey points

[Project home](../README.en.md) · [简体中文](canal-section-plan.md) · **English**

## Try the seven-point profile

The sample has a raised ridge between two low areas. A water surface at elevation 2.5 m intersects the ground in four places. Open either the [survey CSV](../examples/canal-section.csv) or the [ready-to-run JSON plan](../examples/canal-section.json) and click **Download raw file**.

![The water level is 2.5 m. The two segments measure 8 m and 4 m.](assets/canal-section.svg)

1. In a blank millimeter drawing, enter `AIPLAN` and paste the full path to `canal-section.json`. This works with the v1.6.4 package and requires no model or Python installation.
2. With v1.6.12 or later and Python 3, try a second blank drawing. Enter `AICANALSECTION`, choose `canal-section.csv` and enter `2.5` for the water level. Pressing Enter without a level draws only the profile.
3. Both workflows at 2.5 m should create one open polyline with seven vertices and two horizontal lines. Measure them with `DIST` or press `U` once to undo the batch.

| Segment | Stations | Model space endpoints in mm | Model length |
| --- | --- | --- | --- |
| Left | 1–9 m | (1000, 2500) → (9000, 2500) | 8,000 mm |
| Right | 11–15 m | (11000, 2500) → (15000, 2500) | 4,000 mm |

At station 10 m, the ridge reaches 3.5 m, one meter above the water. Linear interpolation along its slopes gives crossings at 9 m and 11 m. The gap between those stations is dry. The shading, markers and labels in the diagram explain the geometry. All points in this example are synthetic.

## Use your own points

Save the data as UTF-8 CSV. The header must include `station_m` and `elevation_m`. Each station is the cumulative distance across the section in meters. Stations must increase strictly in file order. Elevation and water level must use the same vertical datum.

```csv
station_m,elevation_m
0,3
2,1
5,1
7,3
```

Save these four points as `survey.csv` in the repository root and run the converter there.

```powershell
python tools/canal_section_plan.py survey.csv --output section.json --water-level-m 2
```

This example produces one waterline from 1 m to 6 m. The converter does not extend a waterline past the first or last survey point. Omit `--water-level-m` for a profile alone. Use a new output filename each time.

The converter runs locally with the Python standard library. Python 3.9 or later is recommended. Set `CADAI_PYTHON` to the full path of `python.exe` if needed. If the current model already contains objects, check that the drawing uses millimeters before importing a CSV.

The results describe the section at the specified level. They do not establish hydraulic connectivity, flow rate or a design flood level.

## Reproduce the seven-point example

Run from the repository root.

```powershell
python tools/canal_section_plan.py examples/canal-section.csv --water-level-m 2.5 --output my-canal.json
python -m unittest discover -s tests -p test_canal_section_plan.py -v
```
