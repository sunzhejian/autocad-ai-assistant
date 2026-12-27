import json
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest


SCRIPT = Path(__file__).resolve().parents[1] / "tools" / "canal_section_plan.py"
HEADER = "station_m,elevation_m\n"


class CanalSectionPlanTests(unittest.TestCase):
    def run_cli(self, rows, level=None, existing_output=False):
        with tempfile.TemporaryDirectory() as directory:
            input_path = Path(directory) / "synthetic section.csv"
            output_path = Path(directory) / "section plan.json"
            input_path.write_text(rows, encoding="utf-8-sig")
            input_content = input_path.read_bytes()
            if existing_output:
                output_path.write_text("keep", encoding="utf-8")
            args = [sys.executable, str(SCRIPT), str(input_path), "--output", str(output_path)]
            if level is not None:
                args += ["--water-level-m", str(level)]
            result = subprocess.run(args, capture_output=True, text=True, encoding="utf-8", timeout=15)
            self.assertEqual(input_path.read_bytes(), input_content)
            value = output_path.read_text(encoding="utf-8") if output_path.exists() else None
            return result, value

    def test_profile_preserves_units_and_datum(self):
        run, value = self.run_cli(HEADER + "-2,-3\n0,1\n3,5\n")
        self.assertEqual(run.returncode, 0, run.stderr)
        plan = json.loads(value)
        self.assertEqual((plan["sourceUnit"], plan["coordinateUnit"]), ("m", "source"))
        self.assertEqual([c["type"] for c in plan["commands"]], ["layer", "polyline"])
        self.assertEqual(plan["commands"][1]["points"], [[-2, -3], [0, 1], [3, 5]])
        self.assertFalse(plan["commands"][1]["closed"])

    def test_water_is_interpolated_in_separate_pools(self):
        run, value = self.run_cli(HEADER + "0,4\n2,0\n4,4\n6,0\n8,4\n", level=2)
        self.assertEqual(run.returncode, 0, run.stderr)
        lines = [c["points"] for c in json.loads(value)["commands"] if c["type"] == "line"]
        self.assertEqual(lines, [[[1, 2], [3, 2]], [[5, 2], [7, 2]]])

    def test_readme_csv_reproduces_the_downloadable_plan(self):
        examples = SCRIPT.parents[1] / "examples"
        survey = (examples / "canal-section.csv").read_text(encoding="utf-8-sig")
        plan = json.loads((examples / "canal-section.json").read_text(encoding="utf-8"))
        run, value = self.run_cli(survey, level=2.5)
        self.assertEqual(run.returncode, 0, run.stderr)
        self.assertEqual(json.loads(value), plan)
        lines = [c["points"] for c in plan["commands"] if c["type"] == "line"]
        self.assertEqual(lines, [[[1, 2.5], [9, 2.5]], [[11, 2.5], [15, 2.5]]])

    def test_contiguous_water_is_merged_and_clipped_to_survey(self):
        run, value = self.run_cli(HEADER + "0,1\n2,0\n4,1\n6,3\n", level=2)
        self.assertEqual(run.returncode, 0, run.stderr)
        lines = [c["points"] for c in json.loads(value)["commands"] if c["type"] == "line"]
        self.assertEqual(lines, [[[0, 2], [5, 2]]])

    def test_zero_depth_contact_is_not_a_wetted_segment(self):
        run, value = self.run_cli(HEADER + "0,2\n2,2\n4,3\n", level=2)
        self.assertEqual(run.returncode, 0, run.stderr)
        self.assertEqual(len(json.loads(value)["commands"]), 2)

    def test_water_keeps_exact_surveyed_station_at_level(self):
        # Subtracting two widely separated stations before adding the offset back
        # used to put the endpoint just short of the second survey point.
        run, value = self.run_cli(HEADER + "-12345.678,0\n0.0123456789,1\n2,2\n", level=1)
        self.assertEqual(run.returncode, 0, run.stderr)
        commands = json.loads(value)["commands"]
        self.assertEqual(commands[-1]["points"][-1], commands[1]["points"][1])

    def test_stdout_is_same_plan_as_file_mode(self):
        rows = HEADER + "0,2\n1,-3\n2,1\n"
        _, expected = self.run_cli(rows, level=-1)
        with tempfile.TemporaryDirectory() as directory:
            source = Path(directory) / "渠道 survey.csv"
            source.write_text(rows, encoding="utf-8-sig")
            args = [sys.executable, "-I", "-S", "-X", "utf8", str(SCRIPT), "--stdout",
                    "--water-level-m=-1", "--", str(source)]
            result = subprocess.run(args, capture_output=True, text=True, encoding="utf-8", timeout=15)
            self.assertEqual(result.returncode, 0, result.stderr)
            self.assertEqual(json.loads(result.stdout), json.loads(expected))
            self.assertEqual(list(source.parent.iterdir()), [source])

    def test_rejects_bad_csv_without_creating_output(self):
        for rows in ("x,y\n0,1\n2,3\n", HEADER + "0,1\n0,2\n",
                     HEADER + "2,1\n1,2\n", HEADER + "0,NaN\n1,2\n",
                     HEADER + "0,1\n100001,2\n", HEADER + "0,1\n1\n",
                     HEADER + "0,1\n1,2,3\n", HEADER + "0,1\n"):
            with self.subTest(rows=rows):
                run, value = self.run_cli(rows)
                self.assertEqual(run.returncode, 2)
                self.assertIsNone(value)
                self.assertIn("error:", run.stderr)

    def test_rejects_invalid_water_level_and_preserves_existing_output(self):
        rows = HEADER + "0,0\n1,1\n"
        rejected, value = self.run_cli(rows, level="inf")
        self.assertEqual(rejected.returncode, 2)
        self.assertIsNone(value)
        existing, value = self.run_cli(rows, existing_output=True)
        self.assertEqual(existing.returncode, 2)
        self.assertEqual(value, "keep")

    def test_rejects_water_intervals_over_cad_command_budget(self):
        rows = HEADER + "".join(f"{i},{i % 2}\n" for i in range(800))
        run, value = self.run_cli(rows, level=.5)
        self.assertEqual(run.returncode, 2)
        self.assertIn("too many wetted intervals", run.stderr)
        self.assertIsNone(value)


if __name__ == "__main__":
    unittest.main()
