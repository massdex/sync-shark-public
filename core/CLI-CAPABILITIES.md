# Sync Shark command line

| Command | Usage | Effect |
|---|---|---|
| `files move` | `files move --account <id> --path <source> --id <item-id> --parent <folder> --parent-id <id> --name <leaf> [--copy]` | Move or copy without overwriting. |
| `files delete` | `files delete --account <id> --path <path> --id <item-id> [--version <rev>] --confirm` | Recoverably delete the selected Dropbox item. |
| `files link` | `files link --account <id> --path <path>` | Get or create the default shared link for the path. |
| `dropbox routes` | `dropbox routes [--search <text>]` | List available Dropbox routes from the running host without signing in or contacting Dropbox. |
| `dropbox api` | `dropbox api --account <id> --route <name> [--body <json\|@absolute-file>] [--in <absolute-file>] [--out <absolute-file>] [--confirm]` | Call Dropbox at the account root (ns:<id>/path where supported). Writes require --confirm, including deletion or replacement. Use --in for uploads, --out for downloads or large JSON replies. Local files are never replaced. A files/list_folder/longpoll timeout above 30 seconds can end as a failed read. |
| `files download` | `files download --account <id> --path <path> --local <directory> [--version <rev>]` | Download a verified file, revision or folder ZIP without overwriting. |
| `files upload` | `files upload --account <id> --local <source> --path <destination> [--version <rev>]` | Upload a file or folder; replacing a file requires its captured revision. |
| `files restore` | `files restore --account <id> --path <path> [--version <rev>] --confirm` | Restore the newest retained deleted file or the selected revision. |
| `drives list` | `drives list` | List account drive preferences, mount state and driver readiness. |
| `drives enable` | `drives enable --account <id> --letter <letter> --title <title>` | Set up drive support if needed and enable the account drive at the selected letter. |
| `drives disable` | `drives disable --account <id> --confirm` | Disable the account drive. |
| `notices failed-saves` | `notices failed-saves` | List retained failed drive saves and their local paths. |
| `folders create` | `folders create --account <id> --path <parent> --name <name>` | Create one Dropbox folder under the parent (/ for the account root); an existing name is not renamed or replaced. |
| `folders create-local` | `folders create-local --local <absolute parent> --name <name>` | Create one folder on this PC and print its path without replacing an existing item. |
| `pairs list` | `pairs list` | List the configured pairs. |
| `pairs add` | `pairs add --name <name> --local <folder> --path <folder> --account <id> [--first-sync newest\|pc\|dropbox] [--one-side keep\|respect\|match] [--download]` | Add a pair and choose how its first sync treats differing files and items on one side only. With online-only files that the change needs, omit --download to see how many there are and their size. |
| `pairs remove` | `pairs remove --pair <id> [--choice cancel\|download\|now]` | Remove the pair without changing Dropbox. With online-only files, omit --choice to see the choices, cancel to keep the pair, download to keep local copies, or now to remove without downloading. |
| `pairs rename` | `pairs rename --pair <id> --name <name>` | Rename a pair without starting a sync. |
| `pairs explorer-icon` | `pairs explorer-icon --pair <id> --choice sync-shark\|dropbox` | Choose the Explorer icon for this pair. |
| `pairs new-files` | `pairs new-files --pair <id> --choice online-only\|download` | Choose how new Dropbox files arrive in this pair. |
| `pairs fix-names` | `pairs fix-names --pair <id> --choice app\|on\|off` | Choose whether this pair renames in Dropbox by itself the names Windows cannot use; app follows the app-wide choice. |
| `settings fix-names` | `settings fix-names --choice on\|off` | Set the app-wide choice to rename in Dropbox by itself the names Windows cannot use. |
| `settings save` | `settings save --path <file>` | Save a copy of the pairs and settings at this absolute path and print the path written. An existing file is never replaced; the copy gets a number. |
| `settings restore` | `settings restore --path <file> [--pair <id>] [--local <folder>]` | Restore the settings in a saved copy, then add its missing drives and pairs. Existing pairs are not changed. If a pair's PC folder is missing, run again with --pair and --local together to add only that pair in the chosen folder. |
| `settings theme` | `settings theme --choice system\|light\|dark\|amoled\|high-contrast` | Choose the application theme. |
| `settings status-icons` | `settings status-icons --choice colour\|symbol\|combined` | Choose how activity status icons are shown. |
| `settings bin-days` | `settings bin-days --days <n>` | Keep removed and replaced files for a whole number of days (at least 1). |
| `settings device-name` | `settings device-name --name <name>` | Set the name your other devices show for this one. |
| `settings start-with-windows` | `settings start-with-windows [--sync on\|off] [--tray on\|off]` | Set whether sync and the tray icon start after you sign in to Windows, without contacting the host. Give at least one of --sync and --tray. |
| `make online-only` | `make online-only --pair <id> --rel <path>` | Mark a file or folder as online-only. Check progress with online-only list. |
| `keep on this pc` | `keep on this pc --pair <id> --rel <path>` | Mark a file or folder to keep on this PC. Check progress with online-only list. |
| `online-only list` | `online-only list [--pair <id>]` | Show online-only files and folder pin states without starting the host. |
| `pairs exclude` | `pairs exclude --pair <id> --rel <path> [--keep both\|pc\|dropbox]` | Stop syncing the folder; with pc or dropbox, recoverably remove the other side's copy. |
| `pairs include` | `pairs include --pair <id> --rel <path> [--differs newest\|pc\|dropbox] [--one-side keep\|respect\|match]` | Sync the folder again: a one-side folder copies its kept side; a Not synced folder uses the chosen first-sync rules. |
| `pairs exclusions` | `pairs exclusions --pair <id>` | List the configured exclusions. |
| `ignores list` | `ignores list --pair <id>` | List the ignore rules. |
| `ignores set` | `ignores set --pair <id> --rules <rules>` | Replace all of this pair’s ignore rules, those it started with too. |
| `host start` | `host start` | Start the background host or attach to the one already running. |
| `bin empty` | `bin empty [--confirm]` | Preview emptying this device's private bin. Run again with --confirm to permanently remove its entries. Entries that can't be read stay. |
| `host stop` | `host stop` | Stop the background host. |
| `status` | `status [--pair <id>]` | Read current status without starting the host. |
| `pause` | `pause [--pair <id>] [--for half-hour\|tomorrow]` | Pause one or all current pairs across restarts and upgrades; with --for, resume by itself after half an hour or at the start of tomorrow. |
| `resume` | `resume [--pair <id>]` | Resume one pair or every paused pair. |
| `repair` | `repair --pair <id> [--show-files]` | Compare both sides against the saved records, optionally showing individual file operations as they happen. |
| `cancel-repair` | `cancel-repair --pair <id>` | Cancel a Repair you started before saving begins. |
| `notices` | `notices --pair <id>` | List current notices for a pair. |
| `notices ignored` | `notices ignored --pair <id>` | List hidden item notices for a pair. |
| `notices exclude` | `notices exclude --pair <id> --rel <path> [--keep both\|dropbox]` | Stop syncing the item of this notice, while it still holds the notice; with dropbox, recoverably remove the PC copy. |
| `notices mute` | `notices mute --pair <id> --rel <path>` | Hide all notices for this item until restored, without stopping sync. |
| `notices restore` | `notices restore --pair <id> --rel <path>` | Show a hidden notice again. |
| `notices delete` | `notices delete --pair <id> --rel <path> --version <version>` | Permanently delete only the PC file named by this recycle refusal. |
| `notices choose-device` | `notices choose-device --pair <id> --rel <path>` | Queue this PC's version for sync. The previous Dropbox version stays in Dropbox history. |
| `notices choose-dropbox` | `notices choose-dropbox --pair <id> --rel <path>` | Queue Dropbox's version for sync. The previous PC file goes to the recovery bin unless it was online-only. |
| `notices use-this-version` | `notices use-this-version --pair <id> --rel <path>` | After a conflict that Dropbox's version won, use this PC's version again. The Dropbox version goes to the recovery bin, unless it was online-only; then it stays in Dropbox's version history. |
| `notices rename` | `notices rename --pair <id> --rel <path> [--name <new name>] [--character <character>] [--swap <replacement>]` | Rename the item in Dropbox so Windows can use its name, with the suggested name unless --name gives one; --swap replaces the refused characters, or only --character, with your own text. Says why when it cannot. |
| `notices restore-all` | `notices restore-all --pair <id> [--search <text>] [--confirm]` | Preview showing again every hidden notice matching the search. With --confirm, show them again. |
| `notices keep-dropbox-all` | `notices keep-dropbox-all --pair <id> [--character <character>] [--search <text>] [--confirm]` | Preview keeping only in Dropbox every notice of a name Windows cannot use, or those of one character, matching the search. With --confirm, keep them only in Dropbox and recoverably remove their PC copies. |
| `notices rename-all` | `notices rename-all --pair <id> [--character <character>] [--search <text>] [--swap <replacement>] [--confirm]` | Preview renaming in Dropbox every notice of a name Windows cannot use, or those of one character, matching the search; --swap replaces with your own text. With --confirm, rename them as previewed. |
| `update` | `update [--confirm]` | Check for a newer release without contacting the host. Run again with --confirm to download, verify and start setup. |
| `activity` | `activity [--account <id> [--device <id>]] [--pair <id>] [--search <text>]` | Read today's file changes as a JSON page. With --device, read what another device has sent and ask it to send the rest; run it again to see the answer. To read older changes, pipe its next object into activity without filters. |
| `devices list` | `devices list [--account <id>]` | List the other devices whose activity can be read, with their pairs, as JSON. |
| `logs` | `logs --pair <id> --run <id> [--show-files]` | Read run logs, optionally including individual file operations. |
| `diagnostics export` | `diagnostics export` | Save the retained logs to a new text file in Downloads and print its path, without contacting the host. If it fails, a partial file may remain there. |
| `setup approve` | `setup approve` | Ask Windows again for the administrator approval of setup, when something of it is missing, without contacting the host. It lets Windows trust Sync Shark's certificate and keep a longer list of file changes. Fails while something is still missing. |
| `accounts connect` | `accounts connect [--service google-drive\|dropbox] [--client-file <file>] [--account <id>]` | Connect Dropbox or Google Drive. For Google Drive, choose a client file once or reconnect by account ID. |
| `accounts disconnect` | `accounts disconnect --account <id>` | Disconnect the account and pause affected pairs without deleting files. |
| `pairs account` | `pairs account --pair <id> --account <id> --path <folder> [--local <folder>] [--differs newest\|pc\|dropbox] [--one-side keep\|respect\|match] [--download]` | Change the pair endpoints and start a new first sync with these choices; the move starts with no folder states. With online-only files that the change needs, omit --download to see how many there are and their size. |
| `pairs root` | `pairs root --pair <id> --choice keep\|first-sync [--differs newest\|pc\|dropbox] [--one-side keep\|respect\|match] [--download]` | Accept the observed roots and choose how to resume. With online-only files that the change needs, omit --download to see how many there are and their size. |
| `retry` | `retry --pair <id> --rel <path>` | Retry the path. |
| `ignore` | `ignore --pair <id> --rel <path>` | Hide the notice for the path. |
| `retry-all` | `retry-all --pair <id> [--search <text>] [--confirm]` | Preview retrying every notice that offers Retry, matching the search. With --confirm, retry them. |
| `ignore-all` | `ignore-all --pair <id> [--search <text>] [--confirm]` | Preview hiding every notice that offers Ignore, matching the search. With --confirm, hide them. |

## Local API wire format

Use the existing local, user-scoped named pipe. Verify the host process and its pinned publisher; the host checks the calling process on every new connection. Only explicitly admitted signed client images can attach. Do not treat a busy pipe, refusal, or EOF as an absent host.

A frame starts with one kind byte and a four-byte unsigned little-endian payload length, followed by exactly that many bytes (at most 1 MiB). Kind 5 is a Call; kind 6 is its terminal Result. Bodies are UTF-8 JSON. Send one complete exchange at a time; wait for the terminal before writing another call. Use another checked connection for a blocking watch. Repair emits progress (kind 2, a structured run event or `null` for the quiet interval). Folder listings, search and folder changes also use kind 2, with arrays of direct children or matches. Progress does not mean completion.

First send `{"version":1,"method":"host.get","params":{}}`. An `ok` result's `value` contains the instance and available methods; read the startup state before treating empty data as authoritative. Example subsequent call: `{"version":1,"instance":"<observed instance>","method":"pair.setExclusion","params":{"id":"<pair>","rows":[{"path":"Folder","state":"both"}]}}`. Action arguments are exact, case-sensitive fields. Unknown methods and versions are unsupported; a replaced instance is stale. An absent target, not-ready host, choice, partial effect or failure is not success. Ignore extra result fields; never assume an unknown choice is actionable. Losing a terminal after a possible write leaves the outcome unknown: reattach and read current state, **do not replay**.

[Shared contract records](SyncShark.Cli/Shared/Api/) define message bodies; [operations](SyncShark.Core/engine-cli.json) identifies their wire names. Except for Activity, read pages using the returned exclusive `next` until null. Positions in log lines are complete-record byte offsets scoped to that log. Preserve `position` even on an empty filtered page. Changing the target or filter starts a new read. A missing or unreadable log is not an empty successful read. Watches compare the generation from before the visible read and, optionally, the selected log's consumed position; a log-only append does not advance the state generation.

`activity.page` returns `rows`, `next` and `olderAvailable` in one read. Only this device sends an improving previous local day as progress; another device returns it in the page. For the CLI, supply just the JSON `next` object on standard input to `activity` without arguments while `olderAvailable` is true. It returns the next disjoint block, keeping the original period. `next` remains a bookmark even at the end. A partial read prints its page and exits unsuccessfully. Unlike `logs`, this command needs a running host and never starts it.

`device.list` returns the other devices of one `account`, or of all: `id`, `name`, `pairs` (names by ID), the device's own words and any `problem`. `device.follow` brings one device's activity since a UTC or local time to this one: `ask` also requests what it has not sent. It reports `DeviceActivity` after the first listing and each relevant change. A failed request is reported separately without ending the watch; with `once` the call ends after the first listing and returns any request failure in its result. Then read the rows with `activity.page`, naming both `account` and `device`; without `device` that call reads this device. `activity --device` makes both calls. This device's own name is `deviceName` in the answer of `host.get`: the chosen one, or else the system's.

Every host method that changes state has a CLI command; no action is client-only. Start at sign-in is a local operating-system registration: Desktop and `settings start-with-windows` set it without the host. Theme, activity marks, recovery retention and the device's name are host settings. Desktop-only interactive browsing: Files streams account folder rows, searches, thumbnails and live folder changes for its visible workspace. `item.stat` reads a specific account item by path or ID and returns the ID, version, size and Dropbox content hash from the same metadata response. These read-only host methods have no CLI aliases.

For a single item, `item.setIgnored` with `mute: true` and `ignored: false` hides current and future notices for that pair and item without changing sync. Restore the `MutedItem` entry with `ignored: false` and its listed `notice` code. Ordinary Ignore continues to hide just the current issue. The optional `detail` on a download notice is for the opened notice, not its list text.

`settings.save` and `settings.restore` run on Windows and Android. On Android `settings.save` refuses a path that is taken instead of numbering the copy. `settings.restore` with `preview: true` and the `path` of a copy changes nothing: its `value.items` are the lines to show. Send that whole `value` back as `listed`, without `preview` and `path`, to restore exactly what was listed; the file is not read again. The reply has a row per pair (`ok` added, `conflict` already paired, `missing` needs a folder) and a row for each drive that could not be set up; `partial` means some rows need attention. Answer a `missing` row with the same `listed`, its `pair` and a `local` folder.

`item.retry` and `item.setIgnored` also accept an `ItemList` directly as `params` for one batch. Supply `pair`, `view`, `groupBy` (`reason` or `character`) and one nonempty `group`, with optional `search` and `after`. Leave `path` null or absent. With `view` set to `notices`, the methods queue retries and hide notices respectively. Set `view` to `ignored` to show notices again; only `item.setIgnored` accepts that value. An `ok` result carries `NoticeActionResult` counts (`done` and `changed`); pass `next` as `after` with the same filter and host instance until `next` is absent or null. `item.list` remains read-only.

### Files host contract

All Files calls name one connected `account`; item paths are relative to that account, without a leading slash. An empty path refers only to its root. `folder.children` returns `id` and, for files, `rev`; `preview: true` and `thumbnail: true` mark a file Dropbox can preview or make a small picture of, here and in `item.search` and `folder.changes`. `item.thumbnails` takes `size` as `List` or `Grid`. `item.stat` accepts exactly one of `id` or `path`; metadata, size and hash describe one returned version. `item.revisions` returns retained revisions and the provider’s `more` flag; `item.preview` returns streamed PDF chunks or a temporary video URL.

A bulk call streams an outcome per item (`path`, `status`, optional `reason` and `value`), then returns `ok` or `partial`. `item.delete` takes `items:[{path,id,rev?}]`. `item.move` takes `moves:[{from:{path,id,rev?},toParent:{path,id},name}]` and optional `copy`; neither move nor copy overwrites. `item.link` takes `paths`, is path-addressed, and returns direct shared URLs without changing audience. `item.upload` takes **only** `items:[{source,to,ifRev?}]`, using absolute local source paths and exact Dropbox destinations; a confirmed file commit returns metadata. `item.download` takes `items:[{path,rev?}]` and an existing absolute target directory; success returns the actual published path. `item.restore` takes `items:[{path,rev?}]`; omitting the revision is allowed only for a deleted head.
