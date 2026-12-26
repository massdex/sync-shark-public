"""Reviewed exact-site receipts of the verdict ledger: which counted literals a reviewer cleared, and where.

Requires: Python 3.10+ (standard library only); any OS and shell. Imported by the ratchet's entry points.
"""
import collections
import hashlib
import json
from os import walk
from pathlib import Path
import re

import spec_cslex as lex
import spec_literals as literals
import spec_members as members
import spec_reviews as reviews

DIRECTIVE = re.compile(r'(?m)^[ \t]*#')  # any preprocessor line; content_hash skips directives


def ledger_rows(root):
    path = root / reviews.LEDGER
    return json.loads(path.read_text(encoding='utf-8-sig'))['verdicts'] if path.is_file() else []


def split_digest(value):
    digest = hashlib.sha256(json.dumps(value).encode()).hexdigest()
    return '~'.join(digest[i:i + 12] for i in range(0, len(digest), 12))


def reader_files(root):
    for folder, dirs, files in walk(root):
        dirs[:] = sorted(set(dirs) - {'.worktrees', '.git', 'bin', 'obj'})
        for name in sorted(files):
            path = Path(folder) / name
            if name.endswith('.cs') and not path.is_symlink():
                yield path


def const_readers(root):
    """readers(name, declaring path) -> the sorted [path, content_hash] of every other repo .cs file
    that names that identifier inside a string literal or a nameof, the way a reflection consumer (GetField("Name"))
    reads a private const from outside its file. A private const receipt binds these files too (site_identities)."""
    files = collections.defaultdict(list)
    for path in reader_files(root):
        source = path.read_text(encoding='utf-8-sig')
        spans = []
        masked = lex.mask(source, spans)
        words = {w for a, b in spans for w in re.findall(r'\w+', source[a:b])}
        words.update(re.findall(r'\bnameof\s*\(\s*(?:[\w.]+\.)?(\w+)\s*\)', masked))
        for word in words:
            files[word].append(path)
    hashes = {}

    def readers(name, declaring):
        found = []
        for path in files.get(name, ()):
            relative = path.relative_to(root).as_posix()
            if relative != declaring:
                if relative not in hashes:
                    hashes[relative] = reviews.content_hash(path.read_text(encoding='utf-8-sig'), lex)
                found.append([relative, hashes[relative]])
        return sorted(found)
    return readers


def reviewed_findings(root):
    """Exact-site reviewed false positives for a counted literal category: a FALSE-POSITIVE row of the
    verdict ledger keyed [path, category, owner type, Member.key()], with hash = the site's content_hash, occurrence =
    its ordinal among the same site text in that member, use = the content_hash of the whole enclosing member (of the
    whole file for a private const, site_identities), and a written reason. Read without validation so a release ledger loads
    too; compare() validates the candidate ledger."""
    return {tuple(row['key']) + (row['hash'], row['occurrence'], row['use']) for row in ledger_rows(root)
            if row['key'][1] in reviews.RECEIPT_CATEGORIES and row['verdict'] == 'FALSE-POSITIVE' and
            row.get('reason', '').strip() and type(row.get('occurrence')) is int and isinstance(row.get('use'), str)}


def site_identities(source, masked, relative, category, sites, readers=None):
    """Each site's receipt identity, in source order: (path, category, owner, Member.key(), hash, occurrence, use).
    A member holding a preprocessor directive has none; a field has none and a const has one only when it
    is private in a file with no partial type and no directive, its use being the whole file's hash. When another repo
    file names the const (const_readers), its use binds those files' hashes as well; a caller with no
    readers (None) gets no const identity, so it clears no const receipt."""
    declared, _ = members.member_index(masked)
    whole = None if re.search(r'\bpartial\b', masked) or DIRECTIVE.search(source) else reviews.content_hash(source, lex)
    seen = collections.Counter()
    for start, end in sorted(sites):
        member = members.enclosing(declared, start)
        if member is None or member.kind == 'field' or DIRECTIVE.search(source[member.start:member.end]):
            continue
        if member.kind == 'const':
            if member.access != 'private' or whole is None or readers is None:
                continue
            others = readers(member.name, relative)
            use = split_digest([whole, others]) if others else whole
        else:
            use = reviews.content_hash(source[member.start:member.end], lex)
        digest = reviews.content_hash(source[start:end], lex)
        occurrence = seen[(member.start, digest)]
        seen[(member.start, digest)] += 1
        yield start, (relative, category, member.owner, member.key(), digest, occurrence, use)


def reviewed_starts(receipts, source, masked, spans, relative, category, permitted=(), readers=None):
    """Starts of the counted sites that match exactly one receipt; a receipt matching no site or several clears none, and
    a copied literal, any edit to its member or a renamed member counts."""
    mine = {receipt for receipt in receipts if receipt[:2] == (relative, category)}
    if not mine:
        return set()
    sites = []
    if category == 'user-strings':
        literals.text_count(source, masked, spans, Path(relative), lambda a, b: sites.append((a, b)), permitted)
    else:
        literals.tunable_count(masked, Path(relative), lambda a, b: sites.append((a, b)))
    matched = collections.defaultdict(list)
    for start, identity_ in site_identities(source, masked, relative, category, sites, readers):
        if identity_ in mine:
            matched[identity_].append(start)
    return {starts[0] for starts in matched.values() if len(starts) == 1}
