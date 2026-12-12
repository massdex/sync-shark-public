"""Compare compiler or jscpd evidence to a non-increasing, per-identity baseline.
Requires: Python 3.10+, git; any OS/shell. Run with python -I.
"""
import argparse
from collections import Counter
import json
from pathlib import Path
import runpy
import subprocess
import tempfile

HERE = Path(__file__).resolve().parent
ROOT = HERE.parent.parent
spec = runpy.run_path(str(HERE / 'check-spec-ratchet.py'))


def clone_rows(report, cwd, root=ROOT):
    from itertools import accumulate

    root = root.resolve()
    if not report.is_file() or not report.stat().st_size:
        raise ValueError(f'missing or empty clone report: {report}')
    data = json.loads(report.read_bytes())
    if not data['statistics']['formats']['csharp']['sources']:
        raise ValueError('no C# files scanned')
    sites = {}
    for clone in data['duplicates']:
        for side in ('firstFile', 'secondFile'):
            site = clone[side]
            path = (cwd / site['name'].replace('\\', '/')).resolve()
            sites.setdefault(path, []).append(site)
    for path, endpoints in sites.items():
        relative = path.relative_to(root).as_posix()
        source = path.read_text(encoding='utf-8-sig')
        members, _ = spec['member_index'](spec['lex'].mask(source), path)
        offsets = list(accumulate(map(len, source.splitlines(keepends=True)), initial=0))
        for site in endpoints:
            member = spec['enclosing'](members, offsets[site['start'] - 1] + site['startLoc']['column'] - 1)
            site['identity'] = relative, spec['safe_key'](member.owner + '.' + member.key()) if member else '@file'
    rows = Counter()
    for clone in data['duplicates']:
        left, right = sorted(clone[side]['identity'] for side in ('firstFile', 'secondFile'))
        digest = spec['reviews'].content_hash(clone['fragment'], spec['lex'])
        rows[(*left, right[0], right[1] + ':' + digest)] += 1
    return rows


def excess(left, right, label):
    difference = left - right
    for key, count in sorted(difference.items()):
        print(label, *key, count)
    return len(difference)


def compare(measured, allowed, label):
    return excess(measured, allowed, 'NEW ' + label) + excess(allowed, measured, 'MISSING ' + label)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('kind', choices=('doc', 'clone'))
    parser.add_argument('evidence', type=Path)
    parser.add_argument('--base', required=True, help='review base commit')
    parser.add_argument('--measured', type=Path, help='write measured rows for review, never update policy')
    args = parser.parse_args()
    baseline = HERE / (args.kind + '-baseline.jsonl')
    if args.kind == 'clone':
        current = clone_rows(args.evidence, Path.cwd())
    else:
        current = Counter({tuple(spec['safe_key'](part) for part in json.loads(line)): 1
                           for line in args.evidence.read_text(encoding='utf-8-sig').splitlines()})
    allowed = Counter(dict(spec['baseline_rows'](baseline)))
    failures = compare(current, allowed, args.kind)
    if args.measured:
        with args.measured.open('w', encoding='utf-8', newline='\n') as stream:
            for row in sorted(current.items(), key=spec['order_key']):
                spec['write_row'](stream, row)
    relative = baseline.relative_to(ROOT).as_posix()
    git = spec['trust'].git
    # An absent file in a verified base tree is first adoption, not a missing Git object.
    if git(ROOT, 'ls-tree', '--name-only', args.base, '--', relative):
        with tempfile.TemporaryDirectory() as folder:
            prior = Path(folder) / baseline.name
            prior.write_bytes(subprocess.check_output(['git', '-C', str(ROOT), 'show', args.base + ':' + relative]))
            failures += excess(allowed, Counter(dict(spec['baseline_rows'](prior))), 'NEW baseline')
    print('FAIL' if failures else 'PASS', args.kind, 'findings=', current.total(), 'regressions=', failures)
    return int(bool(failures))


if __name__ == '__main__':
    raise SystemExit(main())
