# Sync Shark command line

| Command | Usage | Effect |
|---|---|---|
| `pairs list` | `pairs list` | List the configured pairs. |
| `pairs add` | `pairs add --name <name> --local <folder> --path <folder> --account <id> [--first-sync newest\|pc\|dropbox]` | Add a pair and select how its first comparison treats differences. |
| `pairs remove` | `pairs remove --pair <id> [--choice cancel\|download\|now]` | Remove the pair without changing Dropbox. With online-only files, omit --choice to see the choices, cancel to keep the pair, download to keep local copies, or now to remove without downloading. |
| `pairs new-files` | `pairs new-files --pair <id> --choice online-only\|download` | Choose how new Dropbox files arrive in this pair. |
| `make online-only` | `make online-only --pair <id> --rel <path>` | Mark a file or folder as online-only. Check progress with online-only list. |
| `keep on this pc` | `keep on this pc --pair <id> --rel <path>` | Mark a file or folder to keep on this PC. Check progress with online-only list. |
| `online-only list` | `online-only list [--pair <id>]` | Show online-only files and folder pin states without starting the host. |
| `pairs exclude` | `pairs exclude --pair <id> --side local\|dropbox --rel <path>` | Exclude the path without removing files. |
| `pairs include` | `pairs include --pair <id> --side local\|dropbox --rel <path>` | Remove the exclusion and compare the newly included scope. |
| `pairs exclusions` | `pairs exclusions --pair <id>` | List the configured exclusions. |
| `ignores list` | `ignores list --pair <id>` | List the ignore rules. |
| `ignores set` | `ignores set --pair <id> --rules <rules>` | Replace this pair’s ignore rules. |
| `host start` | `host start` | Start the background host or attach to the one already running. |
| `host stop` | `host stop` | Stop the background host. |
| `status` | `status [--pair <id>]` | Read current status without starting the host. |
| `pause` | `pause [--pair <id>]` | Pause one pair or all pairs until resume or restart. |
| `resume` | `resume [--pair <id>]` | Resume one pair or all pairs. |
| `repair` | `repair --pair <id> [--show-files]` | Compare both sides against the saved records, optionally showing individual file operations as they happen. |
| `notices` | `notices --pair <id>` | List current notices for a pair. |
| `notices ignored` | `notices ignored --pair <id>` | List hidden item notices for a pair. |
| `notices exclude` | `notices exclude --pair <id> --side local\|dropbox --rel <path>` | Exclude the path without removing files. |
| `notices restore` | `notices restore --pair <id> --rel <path>` | Show a hidden notice again. |
| `notices delete` | `notices delete --pair <id> --rel <path> --version <version>` | Permanently delete only the PC file named by this recycle refusal. |
| `logs` | `logs --pair <id> --run <id> [--show-files]` | Read run logs, optionally including individual file operations. |
| `accounts connect` | `accounts connect` | Connect a Dropbox account through browser sign-in. |
| `accounts disconnect` | `accounts disconnect --account <id>` | Disconnect the account and pause affected pairs without deleting files. |
| `pairs enable` | `pairs enable --pair <id>` | Enable the pair. |
| `pairs disable` | `pairs disable --pair <id>` | Disable the pair. |
| `pairs root` | `pairs root --pair <id> --choice keep\|first-sync` | Accept the observed roots and choose how to resume. |
| `retry` | `retry --pair <id> --rel <path>` | Retry the path. |
| `ignore` | `ignore --pair <id> --rel <path>` | Hide the notice for the path. |
