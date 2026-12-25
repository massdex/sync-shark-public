"""History-free, conservative one-to-one identity matching for snapshot CI.

The manifest describes the measured release, not private Git history. Source text
is never stored. Digests are split into short pieces for the
privacy guard. A missing file can transfer its existing ceilings only to a new
path: never a copy, never two destinations. Ambiguous best matches fail closed.
"""
import hashlib
import json
import re

import spec_cslex as lex
from spec_members import type_declarations
from spec_reviews import SOURCE_ROOTS


def safe_key(text):
    """Injective splitting: escape existing separators first, then split long runs."""
    text = text.replace('~', '~~')
    return re.sub(r'[A-Za-z0-9_-]{33,}|[0-9a-fA-F]{16,}',
                  lambda m: '~'.join(m[0][i:i + 12] for i in range(0, len(m[0]), 12)), text)


def type_prefix(relative, masked):
    namespace = re.search(r'\bnamespace\s+([\w.]+)\s*[;{]', masked)
    project = relative.split('/')[1] if len(relative.split('/')) > 2 else ''
    return project + ':' + (namespace[1] + '.' if namespace else '')


def describe(relative, source):
    masked = lex.mask(source)
    types = sorted(type_declarations(masked), key=lambda t: t[2])
    prefix = type_prefix(relative, masked)
    owners = sorted({prefix + t[0] for t in types
                     if not any(p[3] < t[2] < p[4] for p in types)})
    lines = {re.sub(r'\s+', '', line) for line in masked.splitlines()}
    # Drop brace-only and other trivial lines which make unrelated files alike.
    features = sorted({hashlib.sha256(line.encode()).hexdigest()[:12]
                       for line in lines if len(line) >= 8})
    digest = hashlib.sha256(re.sub(r'\s+', '', masked).encode()).hexdigest()
    return {'path': relative, 'types': owners,
            'fingerprint': [digest[i:i + 12] for i in range(0, len(digest), 12)],
            'features': features}


def data_owner(relative):
    parts = relative.split('/')
    return parts[:3] == ['core', 'SyncShark.Core', 'Store']


def source_files(root, source_roots=SOURCE_ROOTS, suffixes=('.cs',)):
    def walk(folder, folder_root):
        for child in sorted(folder.iterdir(), key=lambda p: p.name + ('/' if p.is_dir() else '')):
            if child.is_symlink():
                raise ValueError('symlink in source tree')
            if child.is_dir() and child.name not in ('bin', 'obj', '.git', '.worktrees'):
                if not (folder == folder_root and folder.name == 'core' and child.name.endswith(('.Tests', '.Export'))):
                    yield from walk(child, folder_root)
            elif child.is_file() and child.suffix in suffixes:
                yield child
    for folder_root in (root / name for name in source_roots):
        # A release before a source root existed has no inventory there; the candidate check requires each root.
        if folder_root.exists():
            yield from walk(folder_root, folder_root)


def write_manifest(root, path, source_roots=SOURCE_ROOTS):
    """Describe every source file of a measured tree."""
    with path.open('w', encoding='utf-8', newline='\n') as stream:
        for file in source_files(root, source_roots):
            row = describe(file.relative_to(root).as_posix(), file.read_text(encoding='utf-8-sig'))
            write_identity(stream, row)


def write_identity(stream, row):
    row = dict(row)
    row['path'] = safe_key(row['path'])
    row['types'] = [safe_key(owner) for owner in row['types']]
    stream.write(json.dumps(row, ensure_ascii=True) + '\n')


# One function over 40 lines on purpose: every statement reads the temporary tables the statements before it filled.
def match_paths(root, manifest, connection, source_roots=SOURCE_ROOTS):
    for table in ('baseline_files', 'present_files'):
        connection.execute('CREATE TABLE ' + table +
                           ' (path TEXT PRIMARY KEY, types TEXT, fingerprint TEXT, features TEXT)')
    with manifest.open(encoding='utf-8') as stream:
        for line in stream:
            row = json.loads(line)
            connection.execute('INSERT INTO baseline_files VALUES (?, ?, ?, ?)',
                               (row['path'], json.dumps(row['types']), json.dumps(row['fingerprint']),
                                json.dumps(row['features'])))
    for file in source_files(root, source_roots):
        path = safe_key(file.relative_to(root).as_posix())
        if connection.execute('SELECT 1 FROM baseline_files WHERE path=?', (path,)).fetchone():
            connection.execute('INSERT INTO present_files(path) VALUES (?)', (path,))
            continue
        row = describe(file.relative_to(root).as_posix(), file.read_text(encoding='utf-8-sig'))
        connection.execute('INSERT INTO present_files VALUES (?, ?, ?, ?)',
                           (path, json.dumps([safe_key(t) for t in row['types']]),
                            json.dumps(row['fingerprint']), json.dumps(row['features'])))
    connection.execute('CREATE TABLE candidates (old TEXT, new TEXT, score REAL)')
    missing = 'SELECT * FROM baseline_files WHERE path NOT IN (SELECT path FROM present_files)'
    appeared = 'SELECT * FROM present_files WHERE fingerprint IS NOT NULL'
    connection.execute('CREATE TEMP TABLE appeared_keys (kind TEXT, value TEXT, path TEXT, PRIMARY KEY(kind,value,path))')
    for path, types, digest, features in connection.execute(appeared):
        keys = [('hash', digest), *(('feature', feature) for feature in set(json.loads(features)))]
        if types != '[]':
            keys.append(('type', types))
        connection.executemany('INSERT INTO appeared_keys VALUES (?,?,?)', ((k,v,path) for k,v in keys))
    for old_path, old_types, old_digest, old_features in connection.execute(missing):
        old_set = set(json.loads(old_features))
        neighbors = connection.execute(
            "SELECT DISTINCT p.* FROM present_files p JOIN appeared_keys k ON p.path=k.path "
            "WHERE (k.kind='hash' AND k.value=?) OR (k.kind='type' AND k.value=?) OR "
            "(k.kind='feature' AND k.value IN (SELECT value FROM json_each(?)))",
            (old_digest, old_types, old_features))
        for new_path, new_types, new_digest, new_features in neighbors:
            if old_digest == new_digest:
                score = 3.0
            else:
                new_set = set(json.loads(new_features))
                overlap = len(old_set & new_set) / max(1, len(old_set | new_set))
                if old_types != '[]' and old_types == new_types:
                    score = 1.0 + overlap
                elif overlap >= 0.5:  # at least as many shared lines as differing ones; below, it is another file
                    score = overlap
                else:
                    continue
            connection.execute('INSERT INTO candidates VALUES (?, ?, ?)', (old_path, new_path, score))
    connection.execute('CREATE INDEX candidates_old ON candidates(old, score)')
    connection.execute('CREATE INDEX candidates_new ON candidates(new, score)')
    # Mutual unique best matches; ties are not resolved by filename or iteration order.
    result = {}
    for old_path, new_path in connection.execute(
            'SELECT a.old, a.new FROM candidates a WHERE NOT EXISTS ('
            'SELECT 1 FROM candidates b WHERE '
            '((b.old=a.old AND b.new!=a.new) OR (b.new=a.new AND b.old!=a.old)) '
            'AND b.score>=a.score) ORDER BY a.new'):
        result[new_path] = old_path
    return result
