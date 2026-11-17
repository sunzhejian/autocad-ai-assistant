import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import threading
import unittest
from http.server import BaseHTTPRequestHandler, HTTPServer

import fitz

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / 'tools'))
import prepare_large_drawing as prep

CASE = json.loads((ROOT / 'tests/large_drawing_cases.json').read_text(encoding='utf-8'))['cases'][0]


def inventory():
    return dict(drawing_title='进水口结构图', **CASE['reviewed_globals'],
                views=[{'label': v['label'], 'kind': 'section'} for v in CASE['views']],
                requires_3d=True, uncertainties=[])


class PreparationTests(unittest.TestCase):
    def test_crops_reject_empty_nonfinite_and_outside(self):
        for crop in [[0, 0, 1, 1], [.1, .2, .3, .4]]:
            self.assertEqual(prep.check_crop(crop), crop)
        for crop in [[0, 0, 0, 1], [-.1, 0, 1, 1], [0, 0, float('nan'), 1], [False, 0, 1, 1], [0, 1, 2]]:
            with self.assertRaises(ValueError):
                prep.check_crop(crop)

    def test_source_pin_and_root_boundary(self):
        with tempfile.TemporaryDirectory() as folder:
            p = Path(folder) / 'source.pdf'
            p.write_bytes(b'original source bytes')
            case = {'source': p.name, 'source_sha256': prep.digest(p)}
            self.assertEqual(prep.source_path(folder, case), p.resolve())
            p.write_bytes(b'changed source')
            with self.assertRaises(ValueError):
                prep.source_path(folder, case)
            with self.assertRaises(ValueError):
                prep.source_path(folder, {'source': '../outside.pdf', 'source_sha256': 'irrelevant'})

    def test_analysis_has_no_commands_and_complete_schema(self):
        value = inventory()
        self.assertEqual(prep.parse_review('```source_review\n' + json.dumps(value) + '\n```'), value)
        for bad in [dict(value, commands=[]), {k: v for k, v in value.items() if k != 'views'}, dict(value, scale_denominator=True)]:
            with self.assertRaises(ValueError):
                prep.parse_review(json.dumps(bad))
        with self.assertRaises(ValueError):
            prep.parse_review('```json\n{}\n```\n```json\n{}\n```')

    def test_unit_mismatch_is_not_silently_corrected(self):
        value = inventory()
        self.assertTrue(prep.check_review(value, CASE)['passed'])
        value['source_unit'] = 'mm'
        self.assertFalse(prep.check_review(value, CASE)['passed'])
        self.assertEqual(value['source_unit'], 'mm')

    def test_duplicate_or_missing_views_fail(self):
        value = inventory()
        value['views'][-1] = value['views'][0]
        self.assertFalse(prep.check_review(value, CASE)['passed'])
        value = inventory()
        value['views'].pop()
        self.assertFalse(prep.check_review(value, CASE)['passed'])

    def test_ambiguous_view_labels_fail(self):
        value = inventory()
        value['views'][0]['label'] = '1-1和2-2'
        self.assertFalse(prep.check_review(value, CASE)['passed'])
        self.assertEqual(prep.view_token('１－１剖面图'), '1-1')

    def test_wrong_title_does_not_pass_source_inventory(self):
        value = inventory()
        value['drawing_title'] = '其他图纸'
        self.assertFalse(prep.check_review(value, CASE)['passed'])

    def test_duplicate_json_fields_rejected(self):
        with self.assertRaisesRegex(ValueError, 'Duplicate'):
            prep.parse_review('{"drawing_title":"a","drawing_title":"b"}')

    def test_prepared_input_mutation_is_detected(self):
        with tempfile.TemporaryDirectory() as folder:
            p = Path(folder)
            for name in ['source.pdf', 'page.png', 'notes.png', 'view.png', 'prompt.txt']:
                (p / name).write_bytes(name.encode())
            manifest = {'source': str(p / 'source.pdf'), 'source_sha256': prep.digest(p / 'source.pdf'),
                'fullpage': {'path': 'page.png', 'sha256': prep.digest(p / 'page.png')},
                'notes_image': {'path': 'notes.png', 'sha256': prep.digest(p / 'notes.png')},
                'tasks': [{'id': 'view', 'image': 'view.png', 'image_sha256': prep.digest(p / 'view.png'),
                           'prompt': 'prompt.txt', 'prompt_sha256': prep.digest(p / 'prompt.txt')}]}
            prep.verify_inputs(p, manifest)
            (p / 'prompt.txt').write_bytes(b'different task')
            with self.assertRaises(ValueError):
                prep.verify_inputs(p, manifest)

    def test_prepared_image_cannot_escape_project(self):
        with tempfile.TemporaryDirectory() as folder:
            p = Path(folder)
            source = p / 'source.pdf'
            source.write_bytes(b'source')
            root = p / 'project'
            root.mkdir()
            manifest = {'source': str(source), 'source_sha256': prep.digest(source),
                        'fullpage': {'path': '../source.pdf', 'sha256': prep.digest(source)},
                        'notes_image': {'path': '../source.pdf', 'sha256': prep.digest(source)}, 'tasks': []}
            with self.assertRaisesRegex(ValueError, 'leaves project'):
                prep.verify_inputs(root, manifest)


PLUGIN = ROOT / 'bin/Release/AutoCAD.AI.Assistant.dll'
COMPILER = Path(os.environ.get('WINDIR', 'not-windows')) / 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'


@unittest.skipUnless(PLUGIN.is_file() and COMPILER.is_file(), 'Built plugin and Windows compiler required for local HTTP helper verification')
class SourceReviewHelperTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.temp = tempfile.TemporaryDirectory()
        cls.folder = Path(cls.temp.name)
        cls.helper = cls.folder / 'ModelBenchmark.exe'
        subprocess.run([str(COMPILER), '/nologo', '/r:System.Web.Extensions.dll', '/out:' + str(cls.helper), str(ROOT / 'tools/ModelBenchmark.cs')], check=True, capture_output=True)
        image = fitz.Pixmap(fitz.csRGB, fitz.IRect(0, 0, 32, 32), False)
        image.clear_with(255)
        cls.image = cls.folder / 'source.png'
        image.save(cls.image)

    @classmethod
    def tearDownClass(cls):
        cls.temp.cleanup()

    def run_helper(self, answer, name):
        class Handler(BaseHTTPRequestHandler):
            def do_POST(self):
                self.rfile.read(int(self.headers['Content-Length']))
                body = json.dumps({'choices': [{'message': {'content': answer}, 'finish_reason': 'stop'}]}).encode()
                self.send_response(200)
                self.send_header('Content-Type', 'application/json')
                self.send_header('Content-Length', str(len(body)))
                self.end_headers()
                self.wfile.write(body)

            def log_message(self, *_):
                pass

        server = HTTPServer(('127.0.0.1', 0), Handler)
        thread = threading.Thread(target=server.serve_forever, daemon=True)
        thread.start()
        data = self.folder / name
        data.mkdir()
        (data / 'models.json').write_text(json.dumps([{'Id': 'fake-review', 'ModelId': 'test-review',
            'RequestUrl': f'http://127.0.0.1:{server.server_port}/v1', 'UseFullUrl': False, 'ApiKeyProtected': None}]), encoding='utf-8')
        report = data / 'result.json'
        env = {k: v for k, v in os.environ.items() if not k.lower().startswith('cadai_bench_')}
        env.update(CADAI_DATA_DIR=str(data), CADAI_BENCH_MODEL='test-review', CADAI_BENCH_REVIEW_ONLY='1')
        try:
            process = subprocess.run([str(self.helper), str(PLUGIN), str(self.image), str(report), 'Source review only.'], env=env, capture_output=True, timeout=40)
        finally:
            server.shutdown()
            server.server_close()
            thread.join(timeout=2)
        return process.returncode, json.loads(report.read_text(encoding='utf-8-sig')), report

    def test_source_review_success_never_creates_plan(self):
        code, result, report = self.run_helper('```source_review\n' + json.dumps(inventory()) + '\n```', 'analysis')
        self.assertEqual(code, 0, result)
        self.assertEqual(result['request_mode'], 'source_review_only')
        self.assertIsNone(result['plan'])
        self.assertFalse(report.with_suffix('.plan.json').exists())

    def test_accidental_drawing_rejected_in_analysis_mode(self):
        answer = '```cad\n' + json.dumps({'sourceUnit': 'mm', 'coordinateUnit': 'source', 'views': ['section'],
            'commands': [{'type': 'circle', 'center': [0, 0], 'radius': 2}]}) + '\n```'
        code, result, report = self.run_helper(answer, 'drawing')
        self.assertNotEqual(code, 0)
        self.assertFalse(result['success'])
        self.assertIn('Analysis-only', result['error'])
        self.assertFalse(report.with_suffix('.plan.json').exists())


if __name__ == '__main__':
    unittest.main()
