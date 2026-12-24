"""Counts a tree's rows and compares them with the measured release.

Requires: Python 3.10+ (standard library only); any OS and shell. Imported by the ratchet's entry points.
"""
import collections
from contextlib import closing
import json
from pathlib import Path
import re
import sqlite3
import tempfile

import spec_cslex as lex
import spec_file_identity as identity
from spec_file_identity import safe_key
import spec_literals as literals
from spec_members import type_declarations
import spec_receipts as receipts
import spec_reviews as reviews
import spec_units as units

COUNTED = ('user-strings', 'magic-tunables', 'data-outside-storage')
COUNTED_SQL = '(' + ','.join("'" + category + "'" for category in COUNTED) + ')'


def file_rows(path, relative, review_unit=None, permissions=None, reviewed=(), readers=None):
    source = path.read_text(encoding='utf-8-sig')
    spans = []
    masked = lex.mask(source, spans)
    declarations = sorted(type_declarations(masked), key=lambda t: t[2])
    rows = {}
    type_prefix = identity.type_prefix(relative, masked)

    def add(category, owner, signature, value):
        if category in ('long-member', 'class-size'):
            owner = type_prefix + owner
        key = tuple(safe_key(x) for x in (relative, category, owner, signature))
        if key in rows:
            raise ValueError('ambiguous declaration key: ' + ' | '.join(key))
        rows[key] = value
        return key

    top = [t for t in declarations if not any(p[3] < t[2] < p[4] for p in declarations)]
    top_names = {t[0] for t in top}
    if len(top_names) > 1:
        add('top-level-types', '', '', len(top_names))
    for name in sorted(top_names):
        if path.stem.split('.')[0] != name.lstrip('@'):
            add('file-type-name', name, '', 1)
    for category, owner, signature, value, unit in units.collect_review_units(source, masked, declarations):
        key = add(category, owner, signature, value)
        if review_unit is not None:
            review_unit(key, unit)
    permitted = set(permissions(relative)) if permissions else set()
    permitted |= receipts.reviewed_starts(reviewed, source, masked, spans, relative, 'user-strings', permitted, readers)
    tunables = receipts.reviewed_starts(reviewed, source, masked, spans, relative, 'magic-tunables', readers=readers)
    for category, value in (('user-strings', literals.text_count(source, masked, spans, path, permitted=permitted)),
                            ('magic-tunables', literals.tunable_count(masked, Path(relative), reviewed=tunables))):
        if value:
            add(category, '', '', value)
    if not identity.data_owner(relative):
        count = len(re.findall(r'\bMicrosoft\s*\.\s*Data\s*\.', masked))
        if count:
            add('data-outside-storage', '', '', count)
    yield from sorted(rows.items(), key=order_key)


def scan(root, review_unit=None, permissions=None, source_roots=reviews.SOURCE_ROOTS):
    reviewed = receipts.reviewed_findings(root)
    readers = receipts.const_readers(root)
    for child in identity.source_files(root, source_roots):
        yield from file_rows(child, child.relative_to(root).as_posix(), review_unit, permissions, reviewed, readers)


def order_key(row):
    # '~' is escaped before insertion; decode split markers and literal escapes.
    return tuple(s.replace('~~', '\0').replace('~', '').replace('\0', '~') for s in row[0])


def baseline_rows(path):
    previous = None
    with path.open(encoding='utf-8') as stream:
        for line in stream:
            row = json.loads(line)
            key, value = tuple(row['key']), row['value']
            if len(key) != 4 or not all(isinstance(x, str) for x in key) or type(value) is not int or value < 1:
                raise ValueError('invalid baseline entry')
            item = (key, value)
            order = order_key(item)
            if previous is not None and order <= previous:
                raise ValueError('baseline is not unique and sorted')
            previous = order
            yield item


def write_row(stream, row):
    stream.write(json.dumps({'key': row[0], 'value': row[1]}, ensure_ascii=True) + '\n')


def identity_manifest(baseline):
    return baseline.with_name(baseline.stem + '-files.jsonl')


def canonical_rows(rows, connection, table, renames=None):
    """Disk-backed ordering: source files stream; no repository-sized Python maps.

    Class-size is a multiset of oversized declarations of the same type. Pair
    largest with largest, so partial moves cannot create or enlarge an allowance.
    Member identity is project/namespace/type/signature, independent of its file.
    Baseline file spelling is retained for diagnostics and rename lineage.
    """
    connection.execute('CREATE TABLE ' + table + ' (identity TEXT, value INTEGER, original TEXT, category TEXT)')
    for key, value in rows:
        category = key[1]
        identity = canonical_key(key, renames)
        connection.execute('INSERT INTO ' + table + ' VALUES (?, ?, ?, ?)',
                           (json.dumps(identity), value, json.dumps(key), category))
    connection.commit()
    previous = None
    rank = 0
    for identity, value, original in connection.execute(
            'SELECT identity, value, original FROM ' + table + ' WHERE category NOT IN ' + COUNTED_SQL +
            ' UNION ALL SELECT identity, SUM(value), MIN(original) FROM ' + table +
            ' WHERE category IN ' + COUNTED_SQL + ' GROUP BY identity ORDER BY identity, value DESC, original'):
        key = tuple(json.loads(identity))
        rank = rank + 1 if identity == previous else 0
        if rank and key[1] == 'long-member':
            raise ValueError('ambiguous type/member identity: ' + identity)
        previous = identity
        if key[1] == 'class-size':
            key = key[:3] + ('declaration-' + str(rank).zfill(6),)
        yield key, value, tuple(json.loads(original))


def compare(root, baseline, permissions=None, source_roots=reviews.SOURCE_ROOTS):
    ledger = reviews.read_ledger(root)
    register_failures = reviews.check_register(root, ledger, lex)
    with tempfile.TemporaryDirectory(prefix='spec-ratchet-index-') as directory:
        with closing(sqlite3.connect(str(Path(directory) / 'index.sqlite'))) as connection:
            renames = identity.match_paths(root, identity_manifest(baseline), connection, source_roots)
            verdicts = collections.defaultdict(list)
            for row in ledger['verdicts']:
                verdicts[canonical_key(row['key'], renames)].append(row)
            connection.execute('CREATE TABLE review_units (original TEXT PRIMARY KEY, unit TEXT)')
            def collect(key, unit):
                unit['identity'] = canonical_key(key, renames)
                connection.execute('INSERT INTO review_units VALUES (?, ?)', (json.dumps(key), json.dumps(unit)))
            current = iter(canonical_rows(scan(root, collect, permissions, source_roots), connection, 'current_rows', renames))
            old = iter(canonical_rows(baseline_rows(baseline), connection, 'old_rows'))
            return compare_rows(current, old, connection, verdicts, register_failures)


def canonical_key(key, renames=None):
    path, category, owner, signature = key
    if category in COUNTED:
        return '@total', category, '', ''
    if category in ('long-member', 'class-size'):
        return '@type', category, owner, signature
    return (renames or {}).get(path, path), category, owner, signature


def size_review(row, connection, verdicts, required):
    if row[0][1] not in reviews.SIZE_CATEGORIES:
        return int(required)
    unit = json.loads(connection.execute('SELECT unit FROM review_units WHERE original=?',
                                        (json.dumps(row[2]),)).fetchone()[0])
    records = verdicts.get(tuple(unit['identity']), [])
    if not required and not records:
        # Size that did not grow since the release does not fail, but no reader may take it for reviewed.
        print('UNREVIEWED', '|', ' | '.join(row[2]), '|', row[1])
        return 0
    verdict = reviews.current_verdict(records, unit)
    print('REVIEW', verdict or 'REQUIRED', '|', ' | '.join(row[2]), '|', unit['hash'])
    return int(verdict is None)


def compare_rows(current, old, connection, verdicts=None, register_failures=0):
    a, b = next(current, None), next(old, None)
    failures, improved = register_failures, 0
    verdicts = verdicts or {}
    totals = collections.Counter()
    for original, delta in connection.execute(
            'SELECT original, SUM(delta) FROM ('
            'SELECT original, value AS delta FROM current_rows WHERE category IN ' + COUNTED_SQL +
            ' UNION ALL SELECT original, -value AS delta FROM old_rows WHERE category IN ' + COUNTED_SQL +
            ') GROUP BY original HAVING SUM(delta) != 0 ORDER BY original'):
        print('INFO file delta', ' | '.join(json.loads(original)), '{:+d}'.format(delta))
    while a is not None or b is not None:
        if b is None or (a is not None and json.dumps(a[0]) < json.dumps(b[0])):
            print('NEW', ' | '.join(a[0]), a[1], '| candidate:', a[2][0])
            failures += size_review(a, connection, verdicts, True)
            totals[a[0][1]] += 1
            a = next(current, None)
        elif a is None or json.dumps(b[0]) < json.dumps(a[0]):
            print('improved', ' | '.join(b[0]), str(b[1]) + ' -> 0')
            improved += 1
            b = next(old, None)
        else:
            totals[a[0][1]] += 1
            if a[1] > b[1]:
                print('GROWN', ' | '.join(a[0]), str(b[1]) + ' -> ' + str(a[1]), '| candidate:', a[2][0])
            failures += size_review(a, connection, verdicts, a[1] > b[1])
            if a[1] < b[1]:
                print('improved', ' | '.join(a[0]), str(b[1]) + ' -> ' + str(a[1]))
                improved += 1
            a, b = next(current, None), next(old, None)
    for category, count in sorted(totals.items()):
        print(category, count, 'baseline sites/files')
    print('FAIL' if failures else 'PASS', 'regressions=' + str(failures), 'improved=' + str(improved))
    return 1 if failures else 0
