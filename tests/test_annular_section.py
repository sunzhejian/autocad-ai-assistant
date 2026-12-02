import math
import sys
import unittest
from pathlib import Path

import ezdxf

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "tools"))
from verify_annular_section import matches_annulus


def ring(cx, r, bulge):
    return [(cx+r, 0, bulge), (cx, r, bulge), (cx-r, 0, bulge), (cx, -r, bulge)]


class AnnularSectionTests(unittest.TestCase):
    def test_circle_loops_and_bore_survive_dxf_semantics(self):
        for inner_center, inner_radius, bulge, style, expected in [
            (0, 4000, math.tan(math.pi/8), 0, True),
            (0, 4000, math.tan(math.pi/8), 2, False),
            (0, 4000, 0, 0, False),
            (200, 4000, math.tan(math.pi/8), 0, False),
            (0, 3999, math.tan(math.pi/8), 0, False),
        ]:
            with self.subTest(inner_center=inner_center, inner_radius=inner_radius, bulge=bulge, style=style):
                hatch = ezdxf.new().modelspace().add_hatch()
                hatch.set_pattern_fill('ANSI31', style=style)
                hatch.paths.add_polyline_path(ring(0, 5000, math.tan(math.pi/8)), is_closed=True, flags=1)
                hatch.paths.add_polyline_path(ring(inner_center, inner_radius, bulge), is_closed=True, flags=0)
                self.assertEqual(matches_annulus(hatch, (0, 0)), expected)
