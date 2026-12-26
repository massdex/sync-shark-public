#!/usr/bin/env python3
"""Non-increasing engineering-spec debt; run with python -I.

Requires: Python 3.10+ (standard library only; its sqlite3 must include the JSON functions) and git on PATH; any OS and shell.

Size thresholds come from engineering standards 1.3: functions >40 physical
lines; files >300 physical lines. Class declarations also use 300, per
declaration/file, NOT an invented aggregate partial limit. Attributes are
excluded from function spans. No automatic exemption from a comment:
justifications still require review.

Standards 2.1/2.2/2.4: repository-wide heuristic counts of user text and
tunables. They include exception text, CLI vocabulary, literal durations,
tunable-named initializers/defaults, threshold/call literals and global settings
reads. Strings, tunables and Microsoft.Data references retain repository totals.
The trusted entry point also compares entity-owned content fingerprints, so
removing unrelated debt cannot finance new findings. Literal values are never
printed. Microsoft.Data.* is counted outside Storage.

Source is processed one file at a time; a temporary SQLite index orders comparison.
Members use project/namespace/type/signature, never file paths or line numbers.
Class sizes pair descending per-type declaration sizes. Size findings trigger
content-anchored review; literals and type-layout findings retain their ratchets.
File categories follow one-to-one type/content matches between the measured release
and the candidate, so a renamed file keeps its lineage. '~' splits identifiers to
respect the repository privacy guard without storing literal text or hash IDs.
The release owner supplies a pinned live tag outside candidate policy; the gate
measures that release and compares the candidate with the measurement.
"""
import argparse
import os
from pathlib import Path
import sqlite3
import sys

sys.dont_write_bytecode = True
HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))  # python -I leaves the script folder out
import spec_cslex as lex
import spec_reviews as reviews
import spec_trust as trust


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--source-root', nargs='+', choices=trust.SOURCE_ROOTS, default=trust.SOURCE_ROOTS)
    parser.add_argument('--root', type=Path, default=HERE.parents[1])
    parser.add_argument('--literal-sites', type=Path, default=os.environ.get('RATCHET_LITERAL_SITES'))
    parser.add_argument('--live-tag', default=os.environ.get('RATCHET_LIVE_TAG'))
    parser.add_argument('--live-commit', default=os.environ.get('RATCHET_LIVE_COMMIT'))
    parser.add_argument('--refresh-register', nargs='+', metavar='SOURCE_PATH',
                        help='refresh explicitly reviewed sections using the shared code hash')
    args = parser.parse_args()
    try:
        if args.refresh_register:
            reviews.refresh_register(args.root.resolve(), args.refresh_register, lex)
            return 0
        return trust.check(args.root.resolve(), args.live_tag, args.live_commit, args.literal_sites, tuple(args.source_root))
    except (OSError, ValueError, KeyError, TypeError, IndexError, AttributeError, sqlite3.Error) as error:
        print('INCOMPLETE:', error, file=sys.stderr)
        return 2


if __name__ == '__main__':
    sys.exit(main())
