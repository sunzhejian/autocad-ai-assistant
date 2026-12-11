"""Exercise the real AICANALSECTION command in an isolated AutoCAD 2024 document."""
import argparse
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile


ROOT = Path(__file__).resolve().parents[1]


def verify(cad, output):
    bundle = ROOT / 'dist/AutoCAD.AI.Assistant.bundle/Contents'
    output.mkdir(parents=True, exist_ok=False)
    survey = output / 'survey example.csv'
    survey.write_text('station_m,elevation_m\n0,4\n2,0\n4,4\n6,0\n8,4\n', encoding='utf-8-sig')
    with tempfile.TemporaryDirectory(prefix='cadai-section-') as directory:
        scratch = Path(directory)
        for name in ('AutoCAD.AI.Assistant.v2.dll', 'canal_section_plan.py'):
            shutil.copy2(bundle / name, scratch / name)
        bad = scratch / 'invalid.csv'
        bad.write_text('station_m,elevation_m\n0,1\n0,4\n', encoding='utf-8')
        env = {**os.environ, 'CADAI_DATA_DIR': str(scratch/'data'), 'CADAI_PYTHON': sys.executable,
               'CADAI_SECTION_TRUST': scratch.as_posix(), 'CADAI_SECTION_DLL': (scratch/'AutoCAD.AI.Assistant.v2.dll').as_posix(),
               'CADAI_SECTION_CSV': survey.resolve().as_posix(), 'CADAI_SECTION_BAD': bad.as_posix(),
               'CADAI_SECTION_DWG': (output/'section.dwg').resolve().as_posix()}
        script = scratch/'section.scr'
        # Use native DXF group codes from entget for both polyline vertices and line endpoints.
        script.write_text('\n'.join([
            'FILEDIA', '0', 'CMDECHO', '0',
            '(setvar "TRUSTEDPATHS" (getenv "CADAI_SECTION_TRUST"))',
            '(command "_.NETLOAD" (getenv "CADAI_SECTION_DLL"))',
            '(defun layer-items (n) (ssget "_X" (list (cons 8 n) (cons 410 "Model"))))',
            '(defun n-items (s) (if s (sslength s) 0))',
            '(defun result (n ok) (princ (strcat "\\nSECTION_CHECK " n (if ok " PASS" " FAIL"))) (princ))',
            '(defun profile-ok (/ s e pts) (setq s (layer-items "CADAI_SECTION_PROFILE")) '
            '(and (= (n-items s) 1) (setq e (entget (ssname s 0))) (= (cdr (assoc 0 e)) "LWPOLYLINE") '
            '(zerop (logand 1 (cdr (assoc 70 e)))) '
            '(setq pts (mapcar \'cdr (vl-remove-if-not \'(lambda (v) (= (car v) 10)) e))) '
            '(equal pts \'((0 4000) (2000 0) (4000 4000) (6000 0) (8000 4000)) 0.000001)))',
            '(defun water-line (s a b / i d found) (setq i 0) (repeat (n-items s) (setq d (entget (ssname s i)) i (1+ i)) '
            '(if (and (= (cdr (assoc 0 d)) "LINE") (equal (cdr (assoc 10 d)) a 0.000001) '
            '(equal (cdr (assoc 11 d)) b 0.000001)) (setq found T))) found)',
            '(command "AICANALSECTION" (getenv "CADAI_SECTION_BAD") "2")',
            '(result "invalid-csv" (and (null (layer-items "CADAI_SECTION_PROFILE")) (null (layer-items "CADAI_SECTION_WATER"))))',
            '(command "AICANALSECTION" (getenv "CADAI_SECTION_CSV") "")',
            '(result "profile-only" (and (profile-ok) (null (layer-items "CADAI_SECTION_WATER"))))',
            '_.U',
            '(result "undo" (null (layer-items "CADAI_SECTION_PROFILE")))',
            '(command "AICANALSECTION" (getenv "CADAI_SECTION_CSV") "2")',
            '(setq waters (layer-items "CADAI_SECTION_WATER"))',
            '(result "native-geometry" (and (profile-ok) (= (getvar "INSUNITS") 4) (= (n-items waters) 2) '
            '(water-line waters \'(1000 2000 0) \'(3000 2000 0)) (water-line waters \'(5000 2000 0) \'(7000 2000 0))))',
            '(command "_.SAVEAS" "" (getenv "CADAI_SECTION_DWG"))',
            '(setvar "INSUNITS" 6)',
            'AICANALSECTION',
            '(result "existing-units" (and (= (getvar "INSUNITS") 6) (profile-ok) (= (n-items (layer-items "CADAI_SECTION_WATER")) 2)))',
            '_.QUIT', '_N', ''
        ]), encoding='ascii')
        log = output/'console.log'
        subprocess.run([sys.executable, str(ROOT/'tools/run_console.py'), str(cad), str(script), str(log)],
                       env=env, check=True)
        rows = {line.strip() for line in log.read_text(encoding='utf-8').splitlines()}
        if 'CSV line 3' not in log.read_text(encoding='utf-8'):
            raise RuntimeError(f'Missing CSV line error; see {log}')
        for check in ('invalid-csv', 'profile-only', 'undo', 'native-geometry', 'existing-units'):
            if f'SECTION_CHECK {check} PASS' not in rows:
                raise RuntimeError(f'{check} failed; see {log}')
        if (output/'section.dwg').stat().st_size < 1000:
            raise RuntimeError('Missing native drawing')
        print(f'PASS five native command checks. Drawing: {output/"section.dwg"}')


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--cad', type=Path, default=Path(r'D:\AutoCAD 2024\accoreconsole.exe'))
    parser.add_argument('--output', type=Path, required=True, help='A new local folder for native results')
    args = parser.parse_args()
    verify(args.cad, args.output)
