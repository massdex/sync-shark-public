"""Requires: Python 3.10+, any OS/shell. Exercise the same comparison used by both gates."""
from collections import Counter
from contextlib import redirect_stdout
import io
import json
from pathlib import Path
import runpy
import shutil
import subprocess
import sys
import tempfile
from unittest import TestCase

check = runpy.run_path(str(Path(__file__).with_name('check-quality-ratchet.py')))
compare = check['compare']
with tempfile.TemporaryDirectory() as folder:
    root = Path(folder)
    for name in ('core/a.cs', 'tests/b.cs', 'apps/c.cs'):
        path = root / name
        path.parent.mkdir()
        path.write_text('class C {\nvoid M() { }\nvoid N() { }\n}', encoding='utf-8')
    report = root / 'report.json'
    def scan(first='core/a.cs', second='tests/b.cs', fragment='return foo();', copies=1, line=2):
        clone = {'fragment': fragment, 'firstFile': {'name': first, 'start': line, 'startLoc': {'column': 1}},
                 'secondFile': {'name': second, 'start': 2, 'startLoc': {'column': 1}} }
        report.write_text(json.dumps({'statistics': {'formats': {'csharp': {'sources': {first: {}}}}},
                                      'duplicates': [clone] * copies}), encoding='utf-8')
        return check['clone_rows'](report, root, root / 'core' / '..')
    for empty_file in (False, True):
        if empty_file:
            report.touch()
        with TestCase().assertRaisesRegex(ValueError, 'missing or empty clone report'):
            check['clone_rows'](report, root, root)
    report.write_text(json.dumps({'statistics': {'formats': {'csharp': {'sources': {}}}}, 'duplicates': []}), encoding='utf-8')
    with TestCase().assertRaisesRegex(ValueError, 'no C# files scanned'):
        check['clone_rows'](report, root, root)
    assert not scan(copies=0)  # Scanned C# sources with no duplicates are valid.
    original = scan()
    assert compare(scan('tests/b.cs', 'core/a.cs'), original, 'clone') == 0
    assert compare(scan(line=3), original, 'clone') == 2
    assert compare(scan(copies=2), original, 'clone') == 1
    assert compare(scan(fragment='return bar();'), original, 'clone') == 2
    assert compare(scan(second='apps/c.cs'), original, 'clone') == 2
    with redirect_stdout(io.StringIO()) as text:
        assert compare(Counter(), original, 'doc') == 1
    assert 'MISSING doc' in text.getvalue()
    ci = root / 'tools/ci'
    ci.mkdir(parents=True)
    for script in Path(__file__).parent.glob('*.py'):
        shutil.copyfile(script, ci / script.name)
    baseline = ci / 'clone-baseline.jsonl'
    baseline.write_bytes(b'')
    subprocess.run(['git', 'init', '-q', str(root)], check=True)
    subprocess.run(['git', '-C', str(root), 'add', 'tools/ci/clone-baseline.jsonl'], check=True)
    base = subprocess.check_output(['git', '-C', str(root), 'write-tree'], text=True).strip()
    command = [sys.executable, '-I', str(ci / 'check-quality-ratchet.py'), 'clone', str(report), '--base', base]
    scan(copies=0)
    subprocess.run(command, cwd=root, check=True)
    with baseline.open('w', encoding='utf-8') as stream:
        for row in scan().items():
            check['comparison'].write_row(stream, row)
    result = subprocess.run(command, cwd=root, capture_output=True, text=True)
    assert result.returncode == 1 and 'NEW baseline' in result.stdout, result
print('PASS baseline comparisons')
