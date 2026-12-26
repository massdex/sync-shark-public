"""Heuristic counts of user text and tunables in product sources, and the sourced protocol facts they leave out.

Requires: Python 3.10+ (standard library only); any OS and shell. Imported by the ratchet's entry points.
"""
import re

import spec_cslex as lex
import spec_members as members
import spec_reviews as reviews

TUNABLE = re.compile(
    r'Limit|Maximum|Minimum|Max|Min|Timeout|Delay|Interval|Size|Capacity|Cap|Batch|Page|Retry|'
    r'Poll|Window|Threshold|Buffer|Worker|Attempt|Chunk|Quota|Budget|Age|Grace|Rows|Cache|'
    r'Seconds|Minutes|Milliseconds|Hours|Span|Lease|Ttl|Backoff|Concurrency|Tracked|Entries|'
    r'Payload|Retention|Sample|Reserve|Floor|Bytes|Depth|Slots|Connections|Operations|Quiet|'
    r'Deadline|Characters', re.I)
NON_TUNABLE = re.compile(r'Rule|Version|Kind|Mode|Format|Prefix|Key|Code|HexLength|Encoding', re.I)
CALL = re.compile(r'\b(?:TimeSpan\s*\.\s*From\w+|new\s+TimeSpan|Delay|Sleep|Wait|WaitAsync|'
                  r'Take|Skip|Timeout|Limit|Batch|Page|Buffer|Capacity|Retry|Poll|Interval|Clamp|'
                  r'Max|Min|Workers|Chunk|Rows|Size|Threshold|AddSeconds|AddMinutes|'
                  r'AddMilliseconds|AddHours|AddDays|SemaphoreSlim|CancellationTokenSource)\s*\(')
NUMBER = re.compile(r'(?<![\w.])(?:0[xX][\da-fA-F_]+|\d[\d_]*(?:\.\d[\d_]*)?(?:[eE][+-]?\d+)?[fFdDmMlLuU]*)(?!\w)')
LOG = re.compile(r'RunLog\s*\.\s*Trace|RunTrace|\bTrace\s*\(|\.Trace\s*\(|'
                 r'RunOutput\s*\.\s*Observe|Diagnostics\.|Debug\.|_log\b|logger\b|\bLog\s*\(', re.I)
DISPLAY = re.compile(r'throw\s+new|:\s*base\s*\(|new\s+\w*Exception\s*\(|'
                     r'RunOutput\s*\.\s*Write|Console\.|sink\s*\(|progress\s*\(|'
                     r'ProgressGuard\.Report|new\s+Notice|\b(?:Detail|Title|Reason|Message|Help|'
                     r'Summary|Label)\s*=|\b(?:Warn|Refuse|Describe)\s*\(')


def text_count(source, masked, spans, path, finding=None, permitted=()):
    count = 0
    for start, stop in spans:
        if start in permitted:
            continue
        literal = source[start:stop]
        value = literal.removesuffix('u8').removesuffix('U8').lstrip('$@"').rstrip('"').strip()
        if not value or not re.search(r'[A-Za-z]', value):
            continue
        prefix = masked[max(masked.rfind(end, 0, start) for end in ';{}') + 1:start]  # the literal's own statement
        if re.match(r'^[\^\\]|\(\?<', value) or value.startswith(('http://', 'https://')):
            continue
        if re.search(r'(?:GetProperty|TryGetProperty|JsonPropertyName|ToString|Text|Monitor|'
                     r'NotInV2|NotInV2Text)\s*\(\s*$', prefix):
            continue
        # Include CLI flags and case vocabulary (the inventory labels these command).
        if value.startswith('--') or re.search(r'\bcase\s*$', prefix):
            count += 1
            if finding is not None:
                finding(start, stop)
            continue
        if path.suffix in ('.c', '.h') and re.search(
                r'\b(?:MessageBox[AW]?\s*\([^;{}]*|swprintf\s*\([^,;]+,[^,;]+,\s*L?)$', prefix):
            count += 1
            if finding is not None:
                finding(start, stop)
            continue
        call = re.search(r'([\w.]+)\s*\(\s*$', prefix)
        log_message = call and LOG.search(call[0])
        if not log_message and re.fullmatch(r'[a-z][a-z0-9]*(?:[-._:][a-z0-9]+)*:?', value):
            continue
        notice = re.search(r'Notice|Reasons?|Vocabulary|Presentation|Refusal|FailureText|ScanFailureText', path.name)
        # Text with a space is a sentence unless it is as short as a name: on 2026-12-23 the tree's only such text of
        # 12 characters or fewer was two product names, one Windows term and one glyph path.
        if log_message or DISPLAY.search(prefix) or notice or (' ' in value and len(value) > 12):
            count += 1
            if finding is not None:
                finding(start, stop)
    return count


def tunable_name(name):
    return any(TUNABLE.fullmatch(stem) for token in lex.IDENT.finditer(name)
               for word in re.split(r'_|(?<=[a-z])(?=[A-Z])', token[0].lstrip('@'))
               for stem in (word, re.sub(r'(?i)s$', '', word), re.sub(r'(?i)es$', '', word), re.sub(r'(?i)ies$', 'y', word)))


# Sourced fixed facts (std 2.3/2.4), each bound to its repo-relative file and its declaration site, named by the
# parsed owner type chain and member: 'Type.Member' for a field or const, 'Type.Member[Attribute].Argument' for an
# attribute argument on that member (a nested type is a member of its outer type); a key naming more than one site in
# the file clears nothing. A method local is never a fact (an exact reviewed receipt binds one instead). The
# initializer must equal the entry
# token for token (spec_reviews.CODE_TOKEN). An entry without a source clears nothing; the cross-family review checks
# that the source states the fact. Another file, owner, member, attribute, site or value stays counted.
RELEASED_LISTS = '08a9d06b2 src/SyncShark.Core/'  # the released connection-list format these limits must keep reading
PROTOCOL_FACTS = {
    ('apps/SyncShark.Android/Account/TokenStore.cs', 'TokenStore.IvBytes'): (
        '12', 'persisted encoding, released since c62f61237: TokenStore.Write puts the IV first in every saved sign-in record and Read takes 12 bytes; another length opens none'),
    ('core/SyncShark.Cli/Shared/PipeFrame.cs', 'PipeFrame.MaximumPayload'): (
        '1024 * 1024', 'released host frame maximum, ' + RELEASED_LISTS + 'V2/Adapters/AutoSyncHostProtocol.cs MaximumFrameBytes'),
    ('core/SyncShark.Core/Contracts/PathCaseTable.cs', 'PathCaseTable.AsciiLimit'): (
        '0x80', 'RFC 20 and Unicode Basic Latin: ASCII is U+0000 through U+007F'),
    ('core/SyncShark.Core/Contracts/SettingsParser.cs', 'SettingsParser.MinimumJournalPageBytes'): (
        'sizeof(ulong) + (60 + 255 * sizeof(char) + sizeof(ulong) - 1) / sizeof(ulong) * sizeof(ulong)',
        'winioctl.h: FSCTL_READ_USN_JOURNAL output starts with the next USN (8 bytes); USN_RECORD_V2 FileName at offset 60 (as UsnJournal.UsnRecordHeaderBytes), '
        'records 8-byte aligned; NTFS names at most 255 UTF-16 units (as LocalWalk.MaxNameCharacters). Contracts may not read LocalFeed'),
    ('core/SyncShark.Core/LocalFeed/IdentityPaths.cs', 'IdentityPaths.FileIdDescriptor[StructLayout].Size'): (
        '24', 'winbase.h FILE_ID_DESCRIPTOR: dwSize, Type and a 16-byte union, 24 bytes'),
    ('core/SyncShark.Core/LocalFeed/IdentityPaths.cs', 'IdentityPaths.MaximumPathCharacters'): (
        '32768', 'learn.microsoft.com/windows/win32/fileio/maximum-file-path-limitation: extended-length paths up to 32,767 characters, plus the terminating null'),
    ('core/SyncShark.Core/LocalFeed/IdentityPaths.cs', 'IdentityPaths.StatusBufferOverflow'): (
        'unchecked((int)0x80000005)', 'ntstatus.h STATUS_BUFFER_OVERFLOW = 0x80000005'),
    ('core/SyncShark.Core/LocalFeed/JournalDevice.cs', 'JournalDevice.JournalStateBufferBytes'): ('80', 'winioctl.h USN_JOURNAL_DATA_V2 is 80 bytes'),
    ('core/SyncShark.Core/LocalFeed/JournalDevice.cs', 'JournalDevice.JournalStateBytes'): ('56', 'winioctl.h USN_JOURNAL_DATA_V0 is 56 bytes'),
    ('core/SyncShark.Core/LocalFeed/LocalWalk.cs', 'LocalWalk.EaSizeOffset'): (
        '64', 'ntifs.h FILE_ID_BOTH_DIR_INFORMATION: EaSize follows the 64 bytes of preceding fields'),
    ('core/SyncShark.Core/LocalFeed/LocalWalk.cs', 'LocalWalk.MaxNameCharacters'): (
        '255', 'learn.microsoft.com/windows/win32/fileio/filesystem-functionality-comparison: NTFS maximum file name length 255 Unicode characters'),
    ('core/SyncShark.Core/LocalFeed/PlaceholderIdentity.cs', 'PlaceholderIdentity.MaxLength'): (
        '4096', 'cfapi.h CF_PLACEHOLDER_MAX_FILE_IDENTITY_LENGTH = 4096 bytes'),
    ('core/SyncShark.Core/LocalFeed/UsnJournal.cs', 'UsnJournal.ErrorInvalidUserBuffer'): (
        '1784', 'winerror.h ERROR_INVALID_USER_BUFFER = 1784'),
    ('core/SyncShark.Core/LocalFeed/UsnJournal.cs', 'UsnJournal.ReadJournalDataBytes'): ('40', 'winioctl.h READ_USN_JOURNAL_DATA_V0 is 40 bytes'),
    ('core/SyncShark.Core/LocalFeed/UsnJournal.cs', 'UsnJournal.UsnRecordHeaderBytes'): ('60', 'winioctl.h USN_RECORD_V2: FileName starts at offset 60'),
    ('core/SyncShark.Dropbox/ConnectionListFormat.cs', 'ConnectionListFormat.MaximumAppendRecords'): (
        '100', 'released append format physical record maximum, ' + RELEASED_LISTS + 'AppendOnlyJsonStore.cs PhysicalMaximumRecords'),
    ('core/SyncShark.Dropbox/Connections.cs', 'Connections.LegacyMaximumBytes'): (
        '1024 * 1024', 'released connection-list maximum, ' + RELEASED_LISTS + 'AppendOnlyJsonStore.cs PhysicalMaximumBytes and DualSlotJsonStore.cs MaximumBytes'),
    ('core/SyncShark.Dropbox/ContentHash.cs', 'ContentHash.DropboxBlockSize'): (
        '4 * 1024 * 1024', 'docs.dropboxapi.com content-hash reference: 4 MiB blocks'),
    ('core/SyncShark.Dropbox/CredentialStore.cs', 'CredentialStore.MaximumTokenBytes'): (
        '2560', 'wincred.h CRED_MAX_CREDENTIAL_BLOB_SIZE = 5 * 512 bytes'),
    ('core/SyncShark.Dropbox/ServerClock.cs', 'ServerClock.DateResolutionSeconds'): (
        '1', 'RFC 9110 section 5.6.7: HTTP-date has one-second resolution'),
    ('core/SyncShark.Dropbox/DropboxHttp.cs', 'DropboxHttp.LongpollClientAllowanceSeconds'): (
        '90', 'Dropbox files/list_folder/longpoll: up to 90 seconds of jitter are added to the requested timeout'),
    ('core/SyncShark.Dropbox/DropboxHttp.cs', 'DropboxHttp.LongpollMaxSeconds'): (
        '30', 'Dropbox files/list_folder/longpoll: default request timeout is 30 seconds'),
    ('core/SyncShark.Dropbox/DropboxProtocol.cs', 'DropboxProtocol.DeletionHistoryHeadLimit'): (
        '1', 'Dropbox files/list_revisions: deletion history needs only the newest revision'),
    ('core/SyncShark.Dropbox/DropboxProtocol.cs', 'DropboxProtocol.ListPageMaximum'): (
        '2000', 'Dropbox files/list_folder: maximum limit per request is 2000 entries'),
    ('core/SyncShark.Dropbox/TransferSlots.cs', 'TransferSlots.MinimumLevel'): (
        '1', 'one admitted request is the smallest level that still sends anything'),
    ('core/SyncShark.Dropbox/ResponseStream.cs', 'ResponseStream.ReadAllowanceSeconds'): (
        '120', 'dropbox-sdk-java HttpRequestor.DEFAULT_READ_TIMEOUT_MILLIS, 2 minutes'),
    ('core/SyncShark.Dropbox/Routes.cs', 'Routes.BytesPerMiB'): (
        '1024L * 1024L', 'IEC 80000-13: 1 MiB = 2^20 bytes'),
    ('core/SyncShark.Dropbox/SignInCallback.cs', 'SignInCallback.MaximumUriCharacters'): (
        '65519', 'learn.microsoft.com System.Uri(String) constructor: UriFormatException when the string exceeds 65519 characters'),
}


def protocol_fact(path, sites, match, facts):
    site = sites.get(match.start())
    entry = facts.get((path.as_posix(), site[0])) if site else None
    return (entry is not None and bool(entry[1].strip()) and
            reviews.CODE_TOKEN.findall(site[1]) == reviews.CODE_TOKEN.findall(entry[0]))


# Every number in a call or a tunable-named assignment counts: no index, bracket, accumulator-seed or
# one-holder role is inferred. A genuine non-policy number is cleared only by an exact reviewed receipt.
def tunable_count(masked, path, finding=None, facts=None, reviewed=()):
    """path is repo-relative: protocol facts are bound to their file."""
    facts = PROTOCOL_FACTS if facts is None else facts
    _, declared = members.member_index(masked)
    # Count sites, not numeric tokens: 1024 * 1024 is one default, not two.
    sites = {}
    for match in CALL.finditer(masked):
        end = lex.match_close(masked, match.end() - 1, '(', ')')
        if NUMBER.search(masked, match.end(), end):
            sites[('call', match.start())] = end + 1
    for match in re.finditer(r'\b(\w+)\s*=\s*(?!=|>)([^;{}\n]*)', masked):
        if (tunable_name(match[1]) and not NON_TUNABLE.search(match[1]) and
                NUMBER.search(masked, match.start(2), match.end(2)) and not protocol_fact(path, declared, match, facts)):
            sites[('default', match.start())] = match.end()
    for match in re.finditer(r'\b(?:[\w]+\.)*(count|elapsed|entries|attempts|size|age|depth|bytes)\s*[<>]=?\s*(\d[\d_]*)', masked, re.I):
        if match[2] not in ('0', '1'):
            sites[('threshold', match.start())] = match.end()
    for match in re.finditer(r'\b(?:V2Settings|EngineSettings)\s*\.\s*Default\b', masked):
        sites[('global', match.start())] = match.end()
    sites = {key: end for key, end in sites.items() if key[1] not in reviewed}
    if finding is not None:
        for (_, start), end in sorted(sites.items()):
            finding(start, end)
    return len(sites)
