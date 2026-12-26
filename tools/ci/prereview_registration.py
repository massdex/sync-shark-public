"""Are the test check methods and the control witnesses registered in CheckRegistry?

Requires: Python 3.10+ (standard library only); any OS and shell. Imported by prereview_checks.py.
"""
import collections
import json
from pathlib import Path
import re

from prereview_git import changed_entries
import spec_cslex as lex
from spec_file_identity import type_prefix
from spec_members import type_declarations
from spec_receipts import reader_files

CHECK_REGISTRY = 'core/SyncShark.Core.Tests/CheckRegistry.cs'
PUBLIC_STATIC_CHECK = re.compile(r'public\s+static\s+(?:async\s+)?(?:void|(?:System\.Threading\.Tasks\.)?Task)\s+([A-Za-z_]\w*)\s*\(\s*\)')


def _type_regions(masked):
    """Top-level type regions from the shared declaration finder."""
    return [{'name': name, 'opening': opening, 'closing': closing}
            for name, _kind, _start, opening, closing in type_declarations(masked)]


def _innermost(regions, position):
    best = None
    for region in regions:
        if region['opening'] < position < region['closing']:
            if best is None or (region['closing'] - region['opening']) < (best['closing'] - best['opening']):
                best = region
    return best


def _namespace_last(masked):
    return type_prefix('', masked).partition(':')[2].rstrip('.').split('.')[-1]


def _by_class_method(methods):
    index = collections.defaultdict(list)
    for token in methods:
        parts = token.split('.')
        if len(parts) >= 2:
            index[(parts[-2], parts[-1])].append(token)
    return index


def _is_wired(by_cm, namespace_last, owner, name):
    """Only a real CheckRegistry token counts; namespace disambiguates same names."""
    for token in by_cm.get((owner, name), []):
        parts = token.split('.')
        if parts[-2:] != [owner, name]:
            continue
        if len(parts) == 2 or parts[-3] == namespace_last:
            return True
    return False


def _method_body(masked, method):
    """The body text of a method: its block, or an expression-bodied statement."""
    match = re.search(r'static[^;{}()]*\b' + re.escape(method) + r'\s*\(', masked)
    if match is None:
        return None
    opening = masked.index('(', match.start())
    closing = lex.match_close(masked, opening, '(', ')')
    index = closing + 1
    while index < len(masked) and masked[index].isspace():
        index += 1
    if index < len(masked) and masked[index] == '{':
        end = lex.match_close(masked, index, '{', '}')
        return masked[index:end + 1]
    if masked[index:index + 2] == '=>':
        end = masked.find(';', index)
        return masked[index:end if end >= 0 else len(masked)]
    return None


def _witness_groups(by_cm, methods, witness):
    # shortcut: a witness wired only through an action list (e.g. OfflineCases)
    # reports "not registered"; model action-list members if a control ever targets one.
    parts = witness.split('.')
    if len(parts) < 2:
        return set()
    owner, method = parts[-2], parts[-1]
    namespace_last = parts[-3] if len(parts) >= 3 else None
    groups = set()
    for token in by_cm.get((owner, method), []):
        token_parts = token.split('.')
        if namespace_last and len(token_parts) >= 3 and token_parts[-3] != namespace_last:
            continue
        groups.update(methods.get(token, []))
    return groups


def check_witness(by_cm, methods, controls_path):
    findings = []
    controls = json.loads(Path(controls_path).read_text(encoding='utf-8-sig'))
    for name, spec in controls.items():
        witness = spec.get('witness', '')
        submitted = spec.get('groups') or ([spec['group']] if spec.get('group') else [])
        groups = _witness_groups(by_cm, methods, witness)
        if not groups:
            findings.append('FAIL witness ' + name + ' -> ' + str(witness)
                            + ' is not registered in CheckRegistry (register the witness)')
        elif not (groups & set(submitted)):
            findings.append('FAIL witness ' + name + ' -> ' + str(witness) + ' is in group(s) '
                            + ', '.join(sorted(groups)) + '; the control is submitted to '
                            + (', '.join(submitted) if submitted else 'no group')
                            + ' (submit the control to the witness group)')
    return findings


def _scan_files(repo, base, head):
    root = repo / 'core/SyncShark.Core.Tests'
    if base and head:
        entries = changed_entries(repo, base, head)
        if any(entry['path'] == CHECK_REGISTRY for entry in entries):
            candidates = [path for path in reader_files(root) if 'Checks' in path.name]
        else:
            candidates = [repo / entry['path'] for entry in entries
                          if entry['status'] != 'D'
                          and entry['path'].startswith('core/SyncShark.Core.Tests/')
                          and entry['path'].endswith('.cs') and 'Checks' in entry['path'].rsplit('/', 1)[-1]]
    else:
        candidates = [path for path in reader_files(root) if 'Checks' in path.name]
    return [path for path in candidates if '/bin/' not in path.as_posix() and '/obj/' not in path.as_posix()]


def registration_inventory(repo, methods):
    """Declarations and direct calls from registered entry points, parsed once."""
    declarations, calls = [], collections.defaultdict(set)
    by_cm = _by_class_method(methods)
    for path in _scan_files(repo, None, None):
        text = path.read_text(encoding='utf-8-sig')
        masked = lex.mask(text)
        regions = _type_regions(masked)
        namespace = _namespace_last(masked)
        for match in PUBLIC_STATIC_CHECK.finditer(masked):
            region = _innermost(regions, match.start())
            if region is None or not region['name'].endswith('Checks'):
                continue
            owner, name = region['name'], match.group(1)
            declarations.append((path, namespace, owner, name, text.count('\n', 0, match.start()) + 1))
            if not _is_wired(by_cm, namespace, owner, name):
                continue
            body = _method_body(masked[match.start():region['closing']], name) or ''
            groups = _witness_groups(by_cm, methods, namespace + '.' + owner + '.' + name)
            # shortcut: one direct static call from a registered entry point, not arbitrary call graphs.
            for token in re.findall(r'(?<![\w.])((?:[A-Za-z_]\w*\.)*[A-Za-z_]\w*Checks\.[A-Za-z_]\w*)\s*\(\s*\)', body):
                if token.count('.') == 1:
                    token = namespace + '.' + token
                calls[token].update(groups)
    return declarations, calls


def check_tests(repo, base, head, registry_path, controls_path=None):
    findings = []
    methods = json.loads((Path(registry_path) if Path(registry_path).is_absolute()
                          else repo / registry_path).read_text(encoding='utf-8-sig'))
    selected = set(_scan_files(repo, base, head))
    declarations, calls = registration_inventory(repo, methods)
    for token, groups in calls.items():
        methods[token] = sorted(set(methods.get(token, [])) | groups)
    by_cm = _by_class_method(methods)
    for path, namespace, owner, name, line in declarations:
        if path not in selected:
            continue
        if _is_wired(by_cm, namespace, owner, name):
            continue
        findings.append('FAIL register ' + path.relative_to(repo).as_posix() + ':' + str(line) + ' ' + owner + '.' + name
                        + '() is not registered in CheckRegistry (add it to ' + CHECK_REGISTRY
                        + ' as ' + owner + '.' + name + ', unless it is wired through an action list)')
    if controls_path:
        findings.extend(check_witness(by_cm, methods, controls_path))
    return findings
