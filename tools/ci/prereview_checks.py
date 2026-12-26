#!/usr/bin/env python3
"""Deterministic pre-review checks that reuse the spec-ratchet code.

Requires: Python 3.10+ (standard library only) and git on PATH; any OS and shell.

Read-only: never edits a tracked file. Imports the ratchet's own register,
content-hash, type-declaration and unit-measurement code, and receives the
CheckRegistry index from the gate's parser. prereview_registration.py owns the
registration and witness analysis. Run with python -I.

Exit 0 when every selected check passes, 1 when any finding is printed, 2 on bad
input. Findings are one FAIL line each, with a precise file:line where one
exists, plus the exact action that clears it.
"""
import argparse
import collections
import json
import re
import sys
import tempfile
from pathlib import Path

sys.dont_write_bytecode = True
HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))  # python -I leaves the script folder out
import prereview_registration as registration
from prereview_git import changed_entries, head_text
import spec_comparison as comparison
import spec_cslex as lex
import spec_reviews as reviews

REFRESH_HINT = 'python -I tools/ci/check-spec-ratchet.py --refresh-register '


def product_source(path):
    parts = Path(path).parts
    return (any(path.startswith(root + '/') for root in reviews.SOURCE_ROOTS) and
            not (len(parts) > 1 and parts[0] == 'core' and parts[1].endswith(('.Tests', '.Export'))))


def section_lines(repo):
    path = repo / reviews.REGISTER
    if not path.exists():
        return {}, []
    text = path.read_text(encoding='utf-8-sig')
    lines = {}
    sections = list(reviews.register_sections(text))
    for relative, start, _end, _section in sections:
        lines[relative] = text.count('\n', 0, start) + 1
    return lines, sections


def check_receipt(repo, base, head):
    """Reuse the ratchet's check_register rule; report only changed register entries."""
    findings = []
    ledger = reviews.read_ledger(repo)
    sink = []
    reviews.check_register(repo, ledger, lex, sink)
    if not sink:
        return findings
    # A renamed source file's register section still names the old path; include it.
    changed = set()
    for entry in changed_entries(repo, base, head):
        if entry['status'] == 'D':
            continue
        # The register owns admissible paths, including historical sections.
        changed.add(entry['path'])
        if entry['old']:
            changed.add(entry['old'])
    lines, _sections = section_lines(repo)
    for relative, reason in sink:
        if relative not in changed:
            continue
        findings.append('FAIL receipt ' + reviews.REGISTER.as_posix() + ':' + str(lines.get(relative, 1))
                        + ' ' + relative + ': ' + reason)
        findings.append('  fix: ' + REFRESH_HINT + relative)
    return findings


def measure_units(relative, text):
    """Reuse the ratchet's unit measurement: the debt units a file declares."""
    if text is None:
        return {}
    units = {}
    with tempfile.NamedTemporaryFile('w', suffix='.cs', delete=False, encoding='utf-8', newline='') as handle:
        handle.write(text.replace('\r\n', '\n').replace('\r', '\n'))
        temp = handle.name
    try:
        def collect(key, unit):
            units[comparison.canonical_key(key)] = unit
        for _row in comparison.file_rows(Path(temp), relative, collect):
            pass
    finally:
        try:
            Path(temp).unlink()
        except OSError:
            pass
    return units


def _declaration_line(text, name):
    """The declaration line of a member or type, not a call site."""
    if text is None:
        return None
    pattern = re.compile(
        r'^\s*(?:\[[^\]]*\]\s*)*(?:(?:public|private|protected|internal|static|async|sealed|readonly|'
        r'override|virtual|new|unsafe|partial|extern)\s+)+[\w<>\[\],?\s\.]*?\b' + re.escape(name)
        + r'\s*(?:<[^>()]*>)?\s*\(')
    for index, line in enumerate(text.splitlines(), 1):
        if pattern.search(line):
            return index
    return None


def check_grown(repo, base, head):
    findings = []
    ledger = reviews.read_ledger(repo)
    verdicts = collections.defaultdict(list)
    for row in ledger['verdicts']:
        verdicts[comparison.canonical_key(row['key'])].append(row)
    for entry in changed_entries(repo, base, head):
        if entry['status'] == 'D' or not product_source(entry['path']):
            continue
        relative = entry['path']
        head_source = head_text(repo, head, relative)
        if head_source is None:
            continue
        head_units = measure_units(relative, head_source)
        if not head_units:
            continue  # No debt unit here; its base cannot grow one.
        base_source = head_text(repo, base, entry['old'] or relative)
        base_units = measure_units(relative, base_source)
        for identity, unit in head_units.items():
            old = base_units.get(identity)
            if old is not None and unit['size'] <= old['size']:
                continue
            if reviews.current_verdict(verdicts.get(identity, []), unit):
                continue
            grow = 'new' if old is None else str(old['size']) + ' -> ' + str(unit['size'])
            findings.append('FAIL grown ' + _grown_location(relative, identity, head_source)
                            + ' ' + identity[1] + ' (' + grow + ' lines) has no current spec-verdicts.json verdict')
            findings.append('  fix: record a spec-verdicts.json verdict for this unit (or split it); '
                            + 'python -I tools/ci/check-spec-ratchet.py shows the ratchet view')
    return findings


def _grown_location(relative, identity, text):
    category, owner = identity[1], identity[2]
    if category == 'file-size':
        return relative + ' (whole file)'
    name = owner.rsplit('.', 1)[-1] if category == 'class-size' else identity[3]
    name = re.sub(r'^static\s+', '', name)
    name = re.match(r'[A-Za-z_]\w*', name)
    line = _declaration_line(text, name.group(0)) if name else None
    owner_label = (owner + ' ') if owner else ''
    return relative + ((':' + str(line)) if line else '') + ' ' + owner_label + identity[3]


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--check', choices=('receipt', 'grown', 'tests'), required=True)
    parser.add_argument('--repo', type=Path, required=True)
    parser.add_argument('--base')
    parser.add_argument('--head', default='HEAD')
    parser.add_argument('--registry', help='JSON {Class.Method: [CheckRegistry group]} from the gate parser')
    parser.add_argument('--controls', help='JSON {control: {witness: Class.Method, groups: [...]}}')
    args = parser.parse_args()
    repo = args.repo.resolve()
    try:
        if args.check == 'tests':
            if not args.registry:
                raise ValueError('--registry is required for the tests check')
            findings = registration.check_tests(repo, args.base, args.head, args.registry, args.controls)
        else:
            if not args.base:
                raise ValueError('--base is required for the ' + args.check + ' check')
            findings = check_receipt(repo, args.base, args.head) if args.check == 'receipt' \
                else check_grown(repo, args.base, args.head)
    except (OSError, ValueError, KeyError, TypeError, IndexError, AttributeError) as error:
        print('ERROR:', error, file=sys.stderr)
        return 2
    for line in findings:
        print(line)
    return 1 if any(line.startswith('FAIL ') for line in findings) else 0


if __name__ == '__main__':
    sys.exit(main())
