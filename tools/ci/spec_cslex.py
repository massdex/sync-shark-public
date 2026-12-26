"""C#-aware masking for the spec ratchet.

Requires: Python 3.10+ (standard library only); any OS and shell. Imported by the ratchet's entry points.

mask(src) returns a string of the same length in which comments, preprocessor lines, string and char literal
text are blanked to spaces (newlines kept), while interpolation holes stay as code. All offsets are preserved.
"""
import re

IDENT = re.compile(r'@?[A-Za-z_][A-Za-z0-9_]*')


# One function over 40 lines on purpose: strings and code nest in each other through interpolation holes, so the two
# scanners call each other and write the same output buffer. Apart, every call would carry that buffer and position.
def mask(src, literals=None, preserve_chars=False):
    n = len(src)
    out = list(src)

    def blank(a, b):
        for k in range(a, b):
            if out[k] not in '\r\n':
                out[k] = ' '

    def scan_string(i):
        # i at the first char of the literal prefix ($, @ or ")
        j = i
        dollars = 0
        verbatim = False
        while j < n and src[j] in '$@':
            if src[j] == '$':
                dollars += 1
            else:
                verbatim = True
            j += 1
        q = 0
        while j + q < n and src[j + q] == '"':
            q += 1
        if not verbatim and q >= 3:  # raw string literal
            k = j + q
            blank(i, k)
            while k < n:
                if src[k] == '"':
                    r = 0
                    while k + r < n and src[k + r] == '"':
                        r += 1
                    if r >= q:
                        blank(k, k + q)
                        return k + q
                    blank(k, k + r)
                    k += r
                    continue
                if dollars and src[k] == '{':
                    r = 0
                    while k + r < n and src[k + r] == '{':
                        r += 1
                    if r >= dollars:
                        blank(k, k + r)
                        k = scan_code(k + r, hole=True)
                        blank(k, k + dollars)
                        k += dollars
                        continue
                    blank(k, k + r)
                    k += r
                    continue
                blank(k, k + 1)
                k += 1
            return k
        if not verbatim and q == 2:  # empty regular string
            blank(i, j + 2)
            return j + 2
        k = j + 1
        blank(i, k)
        while k < n:
            c = src[k]
            if verbatim:
                if c == '"':
                    if k + 1 < n and src[k + 1] == '"':
                        blank(k, k + 2)
                        k += 2
                        continue
                    blank(k, k + 1)
                    return k + 1
            else:
                if c == '\\':
                    blank(k, k + 2)
                    k += 2
                    continue
                if c == '"':
                    blank(k, k + 1)
                    return k + 1
                if c == '\n':  # unterminated: stop
                    return k
            if dollars and c == '{':
                if k + 1 < n and src[k + 1] == '{':
                    blank(k, k + 2)
                    k += 2
                    continue
                blank(k, k + 1)
                k = scan_code(k + 1, hole=True)
                blank(k, k + 1)
                k += 1
                continue
            if dollars and c == '}' and k + 1 < n and src[k + 1] == '}':
                blank(k, k + 2)
                k += 2
                continue
            blank(k, k + 1)
            k += 1
        return k

    def scan_code(i, hole=False):
        depth = 0
        paren = 0
        line_start = True
        while i < n:
            c = src[i]
            nx = src[i + 1] if i + 1 < n else ''
            if c == '\n':
                line_start = True
                i += 1
                continue
            if c in ' \t\r':
                i += 1
                continue
            if c == '#' and line_start and not hole:
                e = src.find('\n', i)
                e = n if e < 0 else e
                blank(i, e)
                i = e
                continue
            line_start = False
            if c == '/' and nx == '/':
                e = src.find('\n', i)
                e = n if e < 0 else e
                blank(i, e)
                i = e
                continue
            if c == '/' and nx == '*':
                e = src.find('*/', i + 2)
                e = n if e < 0 else e + 2
                blank(i, e)
                i = e
                continue
            if c == '"' or (c in '$@' and re.match(r'[$@]{1,6}"', src[i:i + 8])):
                end = scan_string(i)
                if src[end:end + 2] in ('u8', 'U8'):
                    blank(end, end + 2)
                    end += 2
                if literals is not None:
                    literals.append((i, end))
                i = end
                continue
            if c == "'":
                k = i + 1
                if k < n and src[k] == '\\':
                    k += 2
                    while k < n and src[k] != "'":
                        k += 1
                else:
                    k += 1
                if k < n and src[k] == "'":
                    if preserve_chars and literals is not None:
                        literals.append((i, k + 1))
                    blank(i, k + 1)
                    i = k + 1
                    continue
                i += 1
                continue
            if hole:
                if c in '([':
                    paren += 1
                elif c in ')]':
                    paren -= 1
                elif c == '{':
                    depth += 1
                elif c == '}':
                    if depth == 0:
                        return i
                    depth -= 1
                elif c == ':' and depth == 0 and paren == 0 and nx != ':' and src[i - 1] != ':':
                    # format specifier: text up to the closing brace
                    e = src.find('}', i)
                    e = n if e < 0 else e
                    blank(i, e)
                    i = e
                    continue
            if c == '@' and i + 1 < n and (src[i + 1].isalpha() or src[i + 1] == '_'):
                i += 1  # verbatim identifier
                continue
            i += 1
        return i

    scan_code(0)
    return ''.join(out)


def match_close(m, i, open_c, close_c):
    """m[i] == open_c; returns index of the matching close char."""
    d = 0
    n = len(m)
    while i < n:
        c = m[i]
        if c == open_c:
            d += 1
        elif c == close_c:
            d -= 1
            if d == 0:
                return i
        i += 1
    return n - 1


def match_angle(m, i):
    d = 0
    while i < len(m):
        if m[i] == '<':
            d += 1
        elif m[i] == '>':
            d -= 1
            if d == 0:
                return i
        elif m[i] in ';{}=':
            return -1
        i += 1
    return -1
