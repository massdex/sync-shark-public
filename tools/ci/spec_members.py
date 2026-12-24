"""C# type and member declarations of a masked source file.

Over 300 lines on purpose: one parser, whose steps from header text to member site share one vocabulary.

Requires: Python 3.10+ (standard library only); any OS and shell. Imported by the ratchet's entry points.
"""
from bisect import bisect_right
import collections
import re

import spec_cslex as lex

TYPE = re.compile(r'\b(class|struct|interface|enum|record(?:\s+(?:class|struct))?)\s+(@?[A-Za-z_]\w*)')
DELEGATE = re.compile(r'\bdelegate\s+[^;{}=]+?\b(@?[A-Za-z_]\w*)\s*(?:<[^;{}]*>)?\s*\(')
ASSIGNED = re.compile(r'\b(@?\w+)\s*=\s*(?![=>])')
MODIFIERS = {'public', 'private', 'protected', 'internal', 'static', 'readonly', 'const', 'sealed', 'override',
             'virtual', 'abstract', 'async', 'new', 'partial', 'extern', 'unsafe', 'volatile', 'required', 'file',
             'implicit', 'explicit'}
TYPE_KW = re.compile(r'\b(class|struct|interface|enum|record|delegate)\b')
ACCESS = ('public', 'private', 'protected', 'internal')


class Member:
    __slots__ = ('owner', 'kind', 'name', 'iface', 'static', 'access', 'arity', 'params',
                 'start', 'end', 'body_start')

    def key(self):
        q = (self.iface + '.') if self.iface else ''
        s = 'static ' if self.static else ''
        if self.kind in ('method', 'ctor'):
            ar = '<%d>' % self.arity if self.arity else ''
            return '%s%s%s%s(%s)' % (s, q, self.name, ar, ','.join(self.params))
        if self.kind == 'indexer':
            return '%s%sthis[%s]' % (s, q, ','.join(self.params))
        return '%s%s%s' % (s, q, self.name)


def split_top(s, sep=',', angles=True):
    parts, d, cur = [], 0, []
    opening, closing = ('<([{', '>)]}') if angles else ('([{', ')]}')
    angle_end = -1
    for index, c in enumerate(s):
        # Initializers allow comparisons/shifts; only matched angle lists nest.
        if not angles and c == '<' and index > angle_end:
            angle_end = lex.match_angle(s, index)
        if index <= angle_end:
            cur.append(c)
            continue
        if c in opening:
            d += 1
        elif c in closing:
            d -= 1
        if c == sep and d == 0:
            parts.append(''.join(cur))
            cur = []
        else:
            cur.append(c)
    if ''.join(cur).strip():
        parts.append(''.join(cur))
    return parts


def norm(s):
    s = re.sub(r'\s+', ' ', s).strip()
    s = re.sub(r'\s*([<>,\[\]\(\)\?])\s*', r'\1', s)
    return s.replace(',', ', ')


def param_info(ptext):
    types = []
    for p in split_top(ptext):
        p = p.strip()
        if not p:
            continue
        p = re.sub(r'^\[[^\]]*\]\s*', '', p)
        p = split_top(p, '=')[0].strip()
        m = re.match(r'(.*?)(@?[A-Za-z_]\w*)\s*$', p, re.S)
        if not m:
            types.append(norm(p))
            continue
        types.append(norm(m.group(1)))
    return types


def top_level_paren(rest):
    """The '(' that opens a parameter list, or -1 for a property, field or event."""
    d = 0
    k = 0
    while k < len(rest):
        c = rest[k]
        if c in '<[':
            d += 1
        elif c in '>]':
            d -= 1
        elif c == '(' and d == 0:
            prev = rest[:k].rstrip()
            pm = re.search(r'(@?[A-Za-z_]\w*)$', prev)
            if (pm and pm.group(1) not in MODIFIERS and pm.group(1) != 'new') or prev.endswith('>'):
                return k
            k = lex.match_close(rest, k, '(', ')') + 1
            continue
        elif c == '=' and d == 0:
            break
        k += 1
    return -1


def method_header(info, rest, paren_at):
    before = rest[:paren_at].rstrip()
    info['params'] = param_info(rest[paren_at + 1:lex.match_close(rest, paren_at, '(', ')')])
    if before.endswith('>'):  # generic method name<T>
        depth = 0
        for k in range(len(before) - 1, -1, -1):
            depth += (before[k] == '>') - (before[k] == '<')
            if depth == 0:
                info['arity'] = len(split_top(before[k + 1:-1]))
                before = before[:k].rstrip()
                break
    m = re.search(r'((?:[A-Za-z_]\w*(?:<[^()]*?>)?\.)*)(@?[A-Za-z_]\w*|operator\s*\S+)$', before)
    info['name'] = m.group(2)
    if m.group(1):
        info['iface'] = norm(m.group(1)[:-1])
    info['kind'] = 'method' if before[:m.start()].strip() else 'ctor'
    return info


def value_header(info, rest):
    """An indexer, or a property, field or event; the body decides which of the last three it is."""
    m = re.search(r'\bthis\s*\[', rest)
    if m:
        close = lex.match_close(rest, m.end() - 1, '[', ']')
        info['params'] = param_info(rest[m.end():close])
        info.update(kind='indexer', name='this[]')
        return info
    if rest.startswith('event '):
        info['mods'].append('event')
        rest = rest[6:]
    head = re.split(r'=(?!>)|=>|\{|;', rest, 1)[0].rstrip()
    m = re.search(r'((?:[A-Za-z_]\w*(?:<[^()]*?>)?\.)*)(@?[A-Za-z_]\w*)\s*$', head)
    info.update(kind='member', name=m.group(2) if m else '?', iface=norm(m.group(1)[:-1]) if m and m.group(1) else '')
    return info


def parse_header(h):
    """h is masked header text (attributes stripped by caller); returns dict."""
    info = {'mods': [], 'kind': None, 'name': None, 'iface': '', 'arity': 0, 'params': []}
    rest = h.strip()
    while True:
        m = re.match(r'(\w+)\s+', rest)
        if not m or m.group(1) not in MODIFIERS:
            break
        info['mods'].append(m.group(1))
        rest = rest[m.end():]
    tk = TYPE_KW.match(rest)
    if tk:
        info['kind'] = 'type'
        if tk.group(1) == 'delegate':
            m = list(lex.IDENT.finditer(rest[:rest.find('(')]))
            info['name'] = m[-1].group(0) if m else '?'
        else:
            m = lex.IDENT.match(re.sub(r'^(class|struct)\s+', '', rest[tk.end():].strip()))  # record class/struct
            info['name'] = m.group(0) if m else '?'
        return info
    paren_at = top_level_paren(rest)
    return method_header(info, rest, paren_at) if paren_at >= 0 else value_header(info, rest)


def member_extent(masked, k, cb):
    """From the first header character: (end of header, start of body or None, end of member)."""
    seen_eq = False
    pd = 0
    head_end = body_start = None
    while k < cb:
        c = masked[k]
        if c in '([':
            pd += 1
        elif c in ')]':
            pd -= 1
        elif pd == 0 and c == '=' and masked[k + 1] != '=' and masked[k - 1] not in '=!<>':
            if not seen_eq:
                head_end = body_start = k
            seen_eq = True
        elif pd == 0 and c == ';':
            return (k if head_end is None else head_end), body_start, k + 1
        elif pd == 0 and c == '{':
            if head_end is None:
                head_end = body_start = k
            k = lex.match_close(masked, k, '{', '}') + 1
            if seen_eq:
                continue
            t = skip_space(masked, k, cb)
            if t < cb and masked[t] == '=' and masked[t + 1] != '>':  # a property initializer follows its accessors
                seen_eq = True
                k = t + 1
                continue
            return head_end, body_start, t + 1 if t < cb and masked[t] == ';' else k
        k += 1
    return head_end, body_start, cb


def skip_space(masked, k, end):
    while k < end and masked[k] in ' \t\r\n':
        k += 1
    return k


def member_of(masked, owner, start, header_start, extent):
    head_end, body_start, end = extent
    info = parse_header(masked[header_start:head_end])
    member = Member()
    for name in ('name', 'iface', 'arity', 'params'):
        setattr(member, name, info[name])
    mods = info['mods']
    member.owner, member.start, member.end, member.body_start = owner, start, end, body_start
    member.static = 'static' in mods or 'const' in mods
    member.access = ' '.join(x for x in mods if x in ACCESS) or ('' if member.iface else 'private')
    member.kind = info['kind']
    if member.kind == 'member':
        if body_start is not None and (masked[body_start] == '{' or masked[body_start:body_start + 2] == '=>'):
            member.kind = 'property'
        else:
            member.kind = next((x for x in ('event', 'const') if x in mods), 'field')
    return member


def parse_members(masked, owner, opening, closing):
    """The members declared between a type's braces, in source order."""
    members = []
    start = skip_space(masked, opening + 1, closing)  # comments and directives are already spaces
    while start < closing:
        header = start
        while masked[header] == '[':
            header = skip_space(masked, lex.match_close(masked, header, '[', ']') + 1, len(masked))
        extent = member_extent(masked, header, closing)
        members.append(member_of(masked, owner, start, header, extent))
        start = skip_space(masked, extent[2], closing)
    return members


def type_declarations(masked):
    """Include nested types and bodyless records/delegates; namespaces are not types."""
    for match in TYPE.finditer(masked):
        if match[1] == 'record' and match[2] in ('in', 'is', 'with', 'as', 'switch', 'and', 'or', 'not'):
            continue  # contextual keyword used as a variable, not a declaration
        # 'where T : class' is a constraint, not a declaration.
        if masked[max(0, match.start() - 2):match.start()].strip() == ':':
            continue
        i = match.end()
        while i < len(masked):
            if masked[i] in '([':
                i = lex.match_close(masked, i, masked[i], ')' if masked[i] == '(' else ']') + 1
            elif masked[i] == '{':
                yield match[2], match[1], match.start(), i, lex.match_close(masked, i, '{', '}')
                break
            elif masked[i] == ';':
                yield match[2], match[1], match.start(), i, i
                break
            else:
                i += 1
    for match in DELEGATE.finditer(masked):
        end = masked.find(';', match.end())
        if end >= 0:
            yield match[1], 'delegate', match.start(), end, end


def initializer(text):
    """The assigned expression up to its own end: a top-level comma or semicolon, a closing bracket or the text end."""
    depth = 0
    for i, char in enumerate(text):
        if char in '([{':
            depth += 1
        elif char in ')]}':
            if depth == 0:
                return text[:i]
            depth -= 1
        elif char in ',;' and depth == 0:
            return text[:i]
    return text


def depth_zero(text, end):
    return sum((c in '([{') - (c in ')]}') for c in text[:end]) == 0


def declaration_sites(masked, owner, member, sites):
    """Record one parsed member's declaration sites: name start -> (declaration, initializer)."""
    head = member.start
    while masked[head] == '[':
        close = lex.match_close(masked, head, '[', ']')
        text = masked[head + 1:close]
        for argument in ASSIGNED.finditer(text):
            opening = text.rfind('(', 0, argument.start())
            attribute = re.search(r'(\w+)\s*$', text[:opening]) if opening >= 0 else None
            if (attribute and depth_zero(text, attribute.start()) and
                    depth_zero(text[opening + 1:], argument.start() - opening - 1)):
                key = owner + '.' + member.name + '[' + attribute[1] + '].' + argument[1]
                sites[head + 1 + argument.start()] = (key, initializer(text[argument.end():]))
        head = close + 1
        while masked[head].isspace():
            head += 1
    if member.kind in ('field', 'const'):
        text = masked[head:member.end]
        for name in ASSIGNED.finditer(text):
            if depth_zero(text, name.start()):
                sites[head + name.start()] = (owner + '.' + name[1], initializer(text[name.end():]))


def member_index(masked):
    """Every parsed non-type member, in source order, and the declaration sites a protocol fact can name."""
    declarations = sorted(type_declarations(masked), key=lambda t: t[2])
    members, sites = [], {}
    for name, kind, start, opening, closing in declarations:
        if opening == closing or kind in ('enum', 'delegate'):
            continue
        owner = '.'.join([p[0] for p in declarations if p[3] < start < p[4]] + [name])
        for member in parse_members(masked, name, opening, closing):
            if member.kind != 'type':
                members.append(member)
            declaration_sites(masked, owner, member, sites)
    names = collections.Counter(key for key, _ in sites.values())  # an ambiguous key names no single site
    return sorted(members, key=lambda m: m.start), {p: s for p, s in sites.items() if names[s[0]] == 1}


def enclosing(members, position):
    index = bisect_right(members, position, key=lambda member: member.start) - 1
    if index >= 0 and position < members[index].end:
        return members[index]
