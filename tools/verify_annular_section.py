"""Read an exported DXF and compare selected features of contest 6 section 4-4."""
import argparse
import json
import math
import re
from pathlib import Path

import ezdxf
from ezdxf.math import Vec2, bulge_to_arc


def same_center(a, b):
    return Vec2(a).isclose(Vec2(b), rel_tol=0, abs_tol=0.01)


def native_circle_loop(path):
    """Recognize a complete circular polyline boundary from its actual DXF arcs."""
    if not getattr(path, 'is_closed', False):
        return None
    vertices = list(path.vertices)
    if len(vertices) > 2 and same_center(vertices[0][:2], vertices[-1][:2]):
        vertices.pop()
    if len(vertices) < 2:
        return None
    sweep = 0
    center = radius = None
    sign = None
    for a, b in zip(vertices, vertices[1:] + vertices[:1]):
        bulge = a[2]
        if not math.isfinite(bulge) or abs(bulge) < 1e-10 or same_center(a[:2], b[:2]):
            return None
        if sign is None:
            sign = bulge > 0
        elif sign != (bulge > 0):
            return None
        c, _, _, r = bulge_to_arc(a[:2], b[:2], bulge)
        if center is None:
            center, radius = c, r
        elif not same_center(center, c) or abs(radius - r) > 0.01:
            return None
        sweep += 4 * math.atan(bulge)
    if abs(abs(sweep) - math.tau) > 1e-8:
        return None
    return center, radius


def matches_annulus(hatch, center):
    if hatch.dxf.solid_fill or hatch.dxf.hatch_style not in (0, 1):
        return False
    paths = list(hatch.paths)
    if len(paths) != 2 or not (paths[0].path_type_flags & 1) or (paths[1].path_type_flags & 1):
        return False
    for path, expected in zip(paths, (5000, 4000)):
        circle = native_circle_loop(path)
        if circle is None or not same_center(circle[0], center) or abs(circle[1] - expected) > 0.01:
            return False
    return True


def spans_axis(doc, line, center, axis):
    a, b = tuple(line.dxf.start), tuple(line.dxf.end)
    ab = sorted((a[axis], b[axis]))
    if (max(abs(v[1-axis] - center[1-axis]) for v in (a, b)) > 0.01
            or ab[0] >= center[axis] - 5000 or ab[1] <= center[axis] + 5000):
        return False
    name = line.dxf.linetype
    if name.upper() == 'BYLAYER':
        name = doc.layers.get(line.dxf.layer).dxf.linetype
    if not doc.linetypes.has_entry(name):
        return False
    dashes = [tag.value for tag in doc.linetypes.get(name).pattern_tags.tags if tag.code == 49]
    return any(v > 0 for v in dashes) and any(v < 0 for v in dashes)


def dimension_on_ring(dim, center, radius):
    if dim.dimtype != 3 or '<>' not in (dim.dxf.get('text', '') or '<>'):
        return False
    a, b = Vec2(dim.dxf.defpoint), Vec2(dim.dxf.defpoint4)
    return (same_center((a + b) * .5, center) and abs((a - b).magnitude - 2 * radius) <= 0.01
            and abs(float(dim.get_measurement()) * float(dim.override().get('dimlfac', 1)) - radius / 5) <= 0.01)


def verify(path):
    doc = ezdxf.readfile(path)
    model = doc.modelspace()
    circles = list(model.query('CIRCLE'))
    outer = next((c for c in circles if abs(c.dxf.radius - 5000) <= 0.01), None)
    center = Vec2(outer.dxf.center) if outer else None
    lines = list(model.query('LINE'))
    dims = list(model.query('DIMENSION'))
    hatches = [h for h in model.query('HATCH') if center is not None and matches_annulus(h, center)]
    patterns = {h.dxf.pattern_name.upper() for h in hatches}
    checks = []

    def record(criterion, passed):
        checks.append({'criterion': criterion, 'passed': bool(passed)})

    record('model units mm', doc.header.get('$INSUNITS') == 4)
    record('native outer circle diameter 1000 cm', outer is not None)
    record('native concentric inner circle diameter 800 cm', center is not None and any(
        abs(c.dxf.radius - 4000) <= 0.01 and same_center(c.dxf.center, center) for c in circles))
    record('diagonal texture with intact exact curved bore', 'ANSI31' in patterns)
    record('particle texture with intact exact curved bore', bool(patterns & {'DOTS', 'AR-SAND'}))
    record('no solid hatch, solid panel or wide-polyline substitute', not any(
        h.dxf.solid_fill for h in model.query('HATCH')) and not model.query('SOLID')
        and not any(e.has_width for e in model.query('LWPOLYLINE')))
    for radius in (5000, 4000):
        record(f'native diameter {radius/5:g} cm is attached to the circle geometrically',
               center is not None and any(dimension_on_ring(d, center, radius) for d in dims))
    for i, axis in enumerate(('horizontal', 'vertical')):
        record(f'{axis} patterned centerline extends beyond outer circle',
               center is not None and any(spans_axis(doc, line, center, i) for line in lines))
    titles = [(re.sub(r'\s+', '', e.plain_text()), e.dxf.insert) for e in model.query('TEXT MTEXT')]
    record('section title 4-4 is below the ring', center is not None and any(
        title.replace('－', '-').replace('—', '-') == '4-4' and pt.y < center.y - 5000 for title, pt in titles))
    return {'case': 'sixth-section44', 'checks': checks, 'passed': sum(c['passed'] for c in checks),
            'total': len(checks), 'scope': 'Selected native circles, diameter geometry, curved hatch and centerline checks.',
            'source_accuracy_verified': False, 'unverified': ['exact drawing layout', 'dimension text positions and font',
                'particle density and clipping appearance at plot scale', 'centerline dash phase', 'title underline']}


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('dxf', type=Path)
    parser.add_argument('--output', type=Path, required=True)
    args = parser.parse_args()
    report = verify(args.dxf)
    args.output.write_text(json.dumps(report, ensure_ascii=False, indent=2) + '\n', encoding='utf-8')
    print(f"{report['passed']}/{report['total']}")
