-- Sync Shark core store. Embedded resource of SyncShark.Core; Db.Open runs it when user_version = 0.
-- Unsigned 64-bit Windows values (journal id, file id) are stored as their signed bit pattern: unchecked((long)value).

PRAGMA journal_mode = WAL;
PRAGMA foreign_keys = ON;

-- A pair's definition (name, roots, account and the user's rules) is in the settings file beside the store, keyed by this id.
-- name through rules_json held the definition before version 5; a pair added since has '' and the default. No start copies them into a
-- missing settings file: a store with pairs and no matching settings file is refused.
CREATE TABLE pair (
  id                  TEXT    PRIMARY KEY,                      -- opaque, assigned at pair add
  name                TEXT    NOT NULL,
  local_root          TEXT    NOT NULL,                         -- absolute PC folder
  remote_root         TEXT    NOT NULL,                         -- provider path, '' = account root
  provider            TEXT    NOT NULL,                         -- 'dropbox'
  connection_id       TEXT    NOT NULL,                         -- which signed-in account
  rules_json          TEXT    NOT NULL DEFAULT '{"exclusions":[],"ignores":[]}',
  local_volume_serial INTEGER,                                  -- root identity; NULL until first observed
  local_root_file_id  TEXT,                                     -- decimal FileId, or '<high>:<low>' for a wide id
  remote_root_id      TEXT,                                     -- Dropbox folder id of remote_root
  remote_namespace_id TEXT,                                     -- Dropbox root namespace id
  last_error          TEXT,                                     -- pair-level notice (TextKey name [TAB argument])
  local_drive_type    INTEGER,                                  -- System.IO.DriveType; NULL until sampled for this pairing
  state_json          TEXT    NOT NULL DEFAULT '{"exclusions":[],"ignores":[]}'  -- sync state: first syncs, removals, resume time, each Not synced exclusion's since
);

CREATE TABLE cursor (
  pair_id    TEXT    NOT NULL REFERENCES pair(id) ON DELETE CASCADE,
  side       INTEGER NOT NULL CHECK (side IN (0, 1)),           -- 0 = PC, 1 = remote
  value      TEXT,                                              -- remote: list_folder cursor
  journal_id INTEGER,                                           -- PC: USN journal id
  next_usn   INTEGER,                                           -- PC: next USN to read
  PRIMARY KEY (pair_id, side)
) WITHOUT ROWID;

CREATE TABLE item (
  pair_id              TEXT    NOT NULL REFERENCES pair(id) ON DELETE CASCADE,
  key                  TEXT    NOT NULL,     -- PathNames key fold of the relative path, '/'-separated, no leading '/'
  path                 TEXT    NOT NULL,     -- display spelling, which is also the base spelling
  local_name           TEXT,                 -- observed PC leaf spelling
  remote_name          TEXT,                 -- observed remote leaf spelling

  local_exists         INTEGER NOT NULL DEFAULT 0 CHECK (local_exists IN (0, 1)),
  local_is_folder      INTEGER NOT NULL DEFAULT 0 CHECK (local_is_folder IN (0, 1)),
  local_file_id        INTEGER,
  local_size           INTEGER,              -- -1 = exists, facts unread
  local_mtime          INTEGER,              -- UTC .NET ticks
  local_cloud          INTEGER NOT NULL DEFAULT 0,  -- observed Windows cloud attributes

  remote_exists        INTEGER NOT NULL DEFAULT 0 CHECK (remote_exists IN (0, 1)),
  remote_is_folder     INTEGER NOT NULL DEFAULT 0 CHECK (remote_is_folder IN (0, 1)),
  remote_id            TEXT,
  remote_rev           TEXT,                 -- NULL for folders
  remote_hash          TEXT,                 -- content_hash; NULL for folders
  remote_size          INTEGER,              -- -1 = exists, entry unreadable
  remote_modified      INTEGER,              -- client_modified, Unix seconds

  base_exists          INTEGER NOT NULL DEFAULT 0 CHECK (base_exists IN (0, 1)),
  base_is_folder       INTEGER NOT NULL DEFAULT 0 CHECK (base_is_folder IN (0, 1)),
  base_local_file_id   INTEGER,
  base_local_size      INTEGER,
  base_local_mtime     INTEGER,
  base_remote_id       TEXT,
  base_remote_rev      TEXT,                 -- NULL for imported rows (the old store has no rev)
  base_remote_hash     TEXT,
  base_remote_size     INTEGER,
  base_remote_modified INTEGER,
  base_missed          INTEGER,              -- 1 when the first scan missed this file; NULL otherwise

  dirty                INTEGER NOT NULL DEFAULT 1 CHECK (dirty IN (0, 1)),
  tries                INTEGER NOT NULL DEFAULT 0,
  next_try             INTEGER NOT NULL DEFAULT 0,   -- Unix milliseconds; 0 = due now; 9223372036854775807 = wait for observation
  last_error           TEXT,                         -- TextKey name [TAB argument]; Fail* = failure, Info* = after-success notice
  ignored              INTEGER NOT NULL DEFAULT 0 CHECK (ignored IN (0, 1)),
  notices_muted        INTEGER NOT NULL DEFAULT 0 CHECK (notices_muted IN (0, 1)),
  PRIMARY KEY (pair_id, key)
);

CREATE INDEX item_due            ON item (pair_id, next_try, (base_exists AND NOT (local_exists AND remote_exists)), key) WHERE dirty = 1;
CREATE INDEX IF NOT EXISTS item_remote_id ON item(pair_id,remote_id) WHERE dirty=1 AND base_exists=0 AND remote_exists=1;
CREATE INDEX item_local_id       ON item (pair_id, local_file_id)      WHERE local_file_id IS NOT NULL;
CREATE INDEX item_base_local_id  ON item (pair_id, base_local_file_id) WHERE base_local_file_id IS NOT NULL;
CREATE INDEX item_base_remote_id ON item (pair_id, base_remote_id)     WHERE base_remote_id IS NOT NULL;
CREATE INDEX item_unread         ON item (pair_id)                     WHERE local_size = -1 OR remote_size = -1;
CREATE INDEX item_notice         ON item (pair_id)                     WHERE last_error IS NOT NULL AND ignored = 0;

-- Notices are a view, not stored state.
CREATE VIEW notice AS
  SELECT pair_id, key, path, last_error, tries, next_try, CASE WHEN local_exists THEN local_is_folder WHEN remote_exists THEN remote_is_folder ELSE base_is_folder END AS is_folder FROM item WHERE last_error IS NOT NULL AND ignored = 0 AND notices_muted = 0
  UNION ALL
  SELECT id, NULL, NULL, last_error, 0, 0, 0 FROM pair WHERE last_error IS NOT NULL;

-- First-sync deleted names. NOT created here: a Respect deletes range Repair runs
--   CREATE TABLE IF NOT EXISTS first_sync_deleted (
--     pair_id TEXT NOT NULL REFERENCES pair(id) ON DELETE CASCADE,
--     key     TEXT NOT NULL,
--     PRIMARY KEY (pair_id, key)
--   ) WITHOUT ROWID;
-- and a settling range deletes the names it owns, then runs DROP TABLE first_sync_deleted
-- when no pair has a pending first sync (state_json $.firstSyncs).

PRAGMA user_version = 8;
