"""Compare compiler or jscpd evidence to a non-increasing, per-identity baseline.
Requires: Python 3.10+, git; any OS/shell. Run with python -I.
"""
import argparse
from collections import Counter
import json
from pathlib import Path
import subprocess
import sys
import tempfile

HERE = Path(__file__).resolve().parent
ROOT = HERE.parent.parent
sys.dont_write_bytecode = True
sys.path.insert(0, str(HERE))  # python -I leaves the script folder out
import spec_comparison as comparison
import spec_cslex as lex
from spec_file_identity import safe_key
import spec_members as members
import spec_reviews as reviews
from spec_trust import git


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
        declared, _ = members.member_index(lex.mask(source))
        offsets = list(accumulate(map(len, source.splitlines(keepends=True)), initial=0))
        for site in endpoints:
            member = members.enclosing(declared, offsets[site['start'] - 1] + site['startLoc']['column'] - 1)
            site['identity'] = relative, safe_key(member.owner + '.' + member.key()) if member else '@file'
    rows = Counter()
    for clone in data['duplicates']:
        left, right = sorted(clone[side]['identity'] for side in ('firstFile', 'secondFile'))
        digest = reviews.content_hash(clone['fragment'], lex)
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
        current = Counter({tuple(safe_key(part) for part in json.loads(line)): 1
                           for line in args.evidence.read_text(encoding='utf-8-sig').splitlines()})
    allowed = Counter(dict(comparison.baseline_rows(baseline)))
    failures = compare(current, allowed, args.kind)
    if args.measured:
        with args.measured.open('w', encoding='utf-8', newline='\n') as stream:
            for row in sorted(current.items(), key=comparison.order_key):
                comparison.write_row(stream, row)
    relative = baseline.relative_to(ROOT).as_posix()
    # An absent file in a verified base tree is first adoption, not a missing Git object.
    if git(ROOT, 'ls-tree', '--name-only', args.base, '--', relative):
        with tempfile.TemporaryDirectory() as folder:
            prior = Path(folder) / baseline.name
            prior.write_bytes(subprocess.check_output(['git', '-C', str(ROOT), 'show', args.base + ':' + relative]))
            failures += excess(allowed, Counter(dict(comparison.baseline_rows(prior))), 'NEW baseline')
    print('FAIL' if failures else 'PASS', args.kind, 'findings=', current.total(), 'regressions=', failures)
    return int(bool(failures))


if __name__ == '__main__':
    raise SystemExit(main())
