"""The size units of a source file, with the evidence a structural review binds.

Requires: Python 3.10+ (standard library only); any OS and shell. Imported by the ratchet's entry points.
"""
import collections
import re

import spec_cslex as lex
import spec_members
import spec_reviews as reviews
from spec_file_identity import safe_key

METHOD_LIMIT = 40
SIZE_LIMIT = 300


def local_functions(masked, member):
    """Named local functions need their own keys even when the outer method shrinks."""
    if masked[member.body_start] != '{':
        return
    body = masked[member.body_start + 1:member.end - 1]
    header = re.compile(r'(?m)(?:^|(?<=[;{}]))\s*((?:(?:static|async|unsafe)\s+)*'
                        r'[\w.<>?,\[\]]+\s+@?\w+(?:<[^(){};]+>)?\s*\()')
    for match in header.finditer(body):
        first = match.start(1)
        if body[first:].split(None, 1)[0] in ('return', 'throw', 'await', 'new', 'yield', 'else'):
            continue
        close = lex.match_close(body, match.end() - 1, '(', ')')
        opening = close + 1
        while opening < len(body) and body[opening].isspace():
            opening += 1
        if body[opening:opening + 5] == 'where':
            opening = body.find('{', opening)
        if opening < 0 or opening >= len(body) or body[opening] != '{':
            continue
        end = lex.match_close(body, opening, '{', '}')
        info = spec_members.parse_header(body[first:opening])
        generic = '<' + str(info['arity']) + '>' if info['arity'] else ''
        signature = info['name'] + generic + '(' + ','.join(info['params']) + ')'
        size = body.count('\n', first, end + 1) + 1
        yield signature, size, member.body_start + 1 + first, member.body_start + 2 + end


def declared_members(masked, owner, kind, opening, closing, members):
    """Inventory declarations, including enum values and comma-separated fields."""
    if kind == 'enum':
        for part in spec_members.split_top(masked[opening + 1:closing], angles=False):
            head = re.sub(r'^\s*(?:\[[^\]]*\]\s*)*', '', part)
            name = re.match(r'@?\w+', head)
            if name:
                yield opening + 1, owner + ':enum:' + name[0]
    for member in members:
        if member.kind not in ('field', 'const', 'event'):
            yield member.start, owner + ':' + member.key()
            continue
        for part in spec_members.split_top(masked[member.start:member.end].rstrip(';'), angles=False):
            head = spec_members.split_top(part, '=', angles=False)[0].strip()
            name = re.search(r'@?\w+$', head)
            if name:
                yield member.start, owner + ':field:' + name[0]


def members_in_spans(members, spans):
    return [key for pos, key in members if any(a < pos < b for a, b in spans)]


def type_reason_start(masked, start):
    """Include leading attribute lists in the type's reason anchor."""
    first = masked.rfind('\n', 0, start) + 1
    prefix = masked[:first].rstrip()
    while prefix.endswith(']'):
        depth = 1
        opening = len(prefix) - 2
        while opening >= 0 and depth:
            depth += (prefix[opening] == ']') - (prefix[opening] == '[')
            opening -= 1
        if depth:
            break
        first = opening + 1
        prefix = masked[:first].rstrip()
    attribute = masked[first:start].find('[')
    return first + attribute if attribute >= 0 else first


# One function over 40 lines on purpose: one parsed inventory supplies member, partial-class and file evidence
# without reparsing.
def collect_review_units(source, masked, declarations):
    """Assemble size-review evidence from this file's parsed declarations."""
    def make(category, owner, signature, size, start, end, members, reason_start=None, parts=None):
        unit = reviews.describe(source, start, end, members, lex, reason_start, parts)
        unit['size'] = size
        unit['members'] = [safe_key(member) for member in unit['members']]
        return category, owner, signature, size, unit

    class_sizes = collections.Counter()
    class_spans = {}
    all_members = []
    for name, kind, start, opening, closing in declarations:
        owner = '.'.join([p[0] for p in declarations if p[3] < start < p[4]] + [name])
        all_members.append((start, 'type:' + owner))
        size = source.count('\n', start, closing + 1) + 1
        if kind in ('class', 'record', 'record class'):
            class_sizes[owner] += size
            class_spans.setdefault(owner, []).append((start, closing + 1))
        members = (spec_members.parse_members(masked, name, opening, closing)
                   if opening != closing and kind not in ('enum', 'delegate') else [])
        all_members.extend(declared_members(masked, owner, kind, opening, closing, members))
        for member in members:
            if member.kind in ('type', 'field', 'const', 'event') or member.body_start is None:
                continue
            first = member.start
            while masked[first] == '[':
                first = lex.match_close(masked, first, '[', ']') + 1
                while masked[first].isspace():
                    first += 1
            size = source.count('\n', first, member.end) + 1
            locals_ = list(local_functions(masked, member))
            if size > METHOD_LIMIT:
                yield make('long-member', owner, member.key(), size, first, member.end,
                           [v[0] for v in locals_], member.start)
            for signature, size, local_start, local_end in locals_:
                if size > METHOD_LIMIT:
                    yield make('long-member', owner, member.key() + '::' + signature, size,
                               local_start, local_end,
                               [v[0] for v in locals_ if local_start < v[2] < local_end])
    for owner, size in sorted(class_sizes.items()):
        if size > SIZE_LIMIT:
            spans_ = class_spans[owner]
            first, last = spans_[0][0], spans_[-1][1]
            yield make('class-size', owner, '', size, first, last,
                       members_in_spans(all_members, spans_), type_reason_start(masked, first), spans_)
    size = len(source.splitlines())
    if size > SIZE_LIMIT:
        first = type_reason_start(masked, declarations[0][2]) if declarations else 0
        yield make('file-size', '', '', size, 0, len(source), [key for _, key in all_members], first)
