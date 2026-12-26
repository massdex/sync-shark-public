"""The change a pre-review check looks at, read from git.

Requires: Python 3.10+ (standard library only) and git on PATH; any OS and shell. Imported by prereview_checks.py.
"""
import subprocess


def git(repo, *args):
    result = subprocess.run(['git', '-C', str(repo), *args], capture_output=True)
    if result.returncode != 0:
        raise ValueError('git ' + ' '.join(args) + ' failed: ' + result.stderr.decode('utf-8', 'replace').strip())
    return result.stdout.decode('utf-8-sig')


def changed_entries(repo, base, head):
    """Changed files with rename detection: (status, new path, old path or None)."""
    entries = []
    for line in git(repo, 'diff', '--name-status', '--find-renames', base + '..' + head).splitlines():
        if not line.strip():
            continue
        parts = line.split('\t')
        status = parts[0]
        if status.startswith('R') and len(parts) >= 3:
            entries.append({'status': 'R', 'path': parts[2], 'old': parts[1]})
        else:
            entries.append({'status': status[0], 'path': parts[1], 'old': None})
    return entries


def head_text(repo, rev, relative):
    if not rev:
        return None
    result = subprocess.run(['git', '-C', str(repo), 'show', rev + ':' + relative], capture_output=True)
    return result.stdout.decode('utf-8-sig') if result.returncode == 0 else None
