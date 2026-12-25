# Changelog

All notable changes to Sync Shark, one section per released version.

Entries are ordered by the date of the tagged commit, newest first, and each
section groups its changes as Added, Changed, Fixed, Removed and Internal;
sections 0.4.7 to 0.4.57 list their changes without groups. A version marked
"No source commit is recorded" was published from a build stamp that has no
matching commit in this repository, so there is nothing to describe. Version
numbers do not always descend: a few versions were tagged after later numbers
had already shipped, and their position here follows when their code actually
landed.

## Unreleased

### Added

- On Honor phones, Sync Shark shows "Working" in the pill at the top of the screen and on the lock screen while a folder pair syncs, when MagicOS allows it. "Show sync in Magic Capsule" in Settings turns this off; it starts on, and a backup keeps your choice.
- On Windows, a notice that says that Dropbox's version was used after a conflict has the action "Use This PC's Version". It puts this PC's version back in place, moves the Dropbox version to the recovery bin, unless it was online-only, and syncs the file like any other edit. When this PC's version has left the bin, or the file has changed since the notice, nothing is changed and a line says why. Notices from before this version do not have the action. On the command line it is `notices use-this-version`.
- On Windows, `syncshark setup approve` asks again for the administrator approval of setup, as the row in Settings does.
- Home names the file when a folder pair waits to retry only that one file.
- Android Settings has a Backup section. "Save Backup" keeps a copy of your pairs and settings where you choose, and "Restore" shows what a copy holds, then brings back its settings and adds the pairs that are missing. Existing pairs are not changed. A copy from Windows can be restored on the phone and the other way round; a pair whose folder is missing asks for one.
- The log says which step and which answer left a change in Dropbox unconfirmed and, on Windows, whether a folder pair was still registered with Windows each time it connects.
- Windows Settings has a Backup row. "Save backup" keeps a copy of your pairs and settings, and "Restore" shows what a copy holds, then brings back its settings and adds the pairs that are missing. Existing pairs are not changed, and files found on only one side are kept.
- The new `settings save` and `settings restore` commands save and restore a copy from the command line. `settings restore` starts at once, without showing what the copy holds. For a pair whose folder is missing, run it again with `--pair` and `--local`.
- The new `diagnostics export` command saves the logs to a text file in Downloads and prints its path, as "Export Diagnostics" in Settings does.
- On Android, Settings can pause all pairs for 30 minutes, until tomorrow or until you resume.
- On Android, an account in Settings shows its status, number of folder pairs, storage and plan, and its menu refreshes it, copies its connection ID and opens it on Dropbox.
- On Android, the menu of a folder pair copies its folder on the phone and its Dropbox link and opens it on dropbox.com.
- On Android, the menu of a folder pair can start a new pair with the same name, folders and account. Its rules are not copied, and nothing is saved until you create the pair.
- On Android, the Pairs page has "Repair All", which repairs every folder pair that is not paused.
- On Android, Files downloads files and folders to a folder that you choose, and uploads files or a folder into the open Dropbox folder. A file with a name that is taken gets a number behind it when it is downloaded, and is not replaced. A file whose size is not the one that its app states is not uploaded and is listed as failed.
- On Android, the Files page picks files and folders in Android's own window. For a folder, the app's own list stands beside it, because Android's window does not allow the Download folder.
- On Android, Files shows the versions that Dropbox keeps of a file. You can download each of them or make it the current one.
- On Android, "Load preview" on the Files page shows the first page of a document, or plays a video.
- On Android, Files shows a small picture of an image or another file that Dropbox can draw, in place of the file sign.
- On Android, the open folder in Files follows what changes in Dropbox, as on Windows.
- On Android, the details of an item in Files open the folder it is in, and a preview that failed has Retry.
- On Android, a tap on the notification opens Sync Shark. The notification says what sync is doing. With "Pause All" and "Resume All" you pause and resume all folder pairs, also those that you paused one by one. "Quit" stops syncing until you open the app again. When pausing or resuming fails, or cannot be confirmed, the notification says so.
- On Android, Activity and Home show the files that are syncing now above the finished changes. When Sync Shark knows the size of a file, its row shows how much has been sent or received.
- On Android, the menu of a notice has "Always Ignore This File" or "Always Ignore This Folder". It hides this notice and all later ones of the item, and the item still syncs. "Undo" brings its notices back.
- On Windows, a notice about a changed pair folder now offers the two actions that resolve it, on Notices and on Home. Until now they were only in the pair's menu on the Pairs page.
- The first time you install Sync Shark on Windows, setup asks once for administrator approval, so that Windows trusts its certificate and long scans keep their place. Without the approval, everything except the Explorer menu is installed.

### Changed

- On Windows, the path of a notice about a name that Windows cannot use opens the item's folder on dropbox.com. Until now it copied the path.
- Home on Android has a new look: a status card of one height that shows one pair or a line for each pair, the reason of a single notice, and the numbers of the Health Check on its closed card.
- On Android, the status card on Home says what a folder pair is doing, with an arrow between the two sides while a file is copied. When one pair is chosen, a button on the card pauses or resumes it. A red sign on the card opens the open notices.
- On Android, the status card on Home no longer shows the folders of a pair and its last sync. The folders are on Pairs, and the last sync is in Health Check.
- Pairs on Android shows one status word and short folder names for each pair, in the order of their names. With two or more Dropbox accounts, the account stands behind the Dropbox folder. The menu of a pair names it and has "Pause", "Pause for…", both "Accept Folders" entries and "Remove Pair…". The question before a pause says when each choice ends.
- "Retry in N s" counts down on Home on Android.
- A pair that is red only for its open notices says "Notices" on Windows and Android, no longer "Needs attention".
- The pair editor on Android has one main button at the bottom, a card for each side that starts at the chosen folder, a list of ignore rules with common rules to add, and questions that name what is removed before anything goes.
- On Android, choosing a folder looks the same for the phone and for Dropbox: a page with a title, the way back up, the folder you are in with its own tick, and Retry when a folder cannot be read. On the Dropbox page a new sign reads the folders again; your ticks stay.
- On Windows, the box in which you choose a folder is called "Choose PC Folder".
- On Android, Files says why an action failed in the same words as Windows. The log also has actions that were refused before they were sent, and copied links.
- On Android, Settings stands in cards and says what the phone blocks. You can choose how many days the bin keeps files. When the notes of a version cannot be loaded, it says so and offers Try Again.
- On Android, Health Check names the pairs and counts problems and checks.
- Activity on Android has a heading for each day, one row for equal waits that follow each other, the reason on a failed row, both full places in the details, and a way back to the latest day.
- On Android, the search in Activity still ignores capital letters, but takes some spellings as different. For example, "ss" no longer finds "ß".
- Notices on Android show the reason in short words, open with their actions, and can use the phone's version again after Dropbox's version was kept.
- On Windows and Android, an AutoSync that is running says since when it watches, and a completed run shows only its totals.
- On Android, the log no longer lists how each change on the phone was noticed, recorded and compared. What was synced, what failed, why the watching of a folder pair stopped and why the phone refused to open or watch a folder stay in it.
- Many texts on Windows and Android are clearer and the same on both, for example "Remove This Pair?", "Files on One Side", "What Happened", "Deletions", "Empty Bin" and "Check for Updates". Buttons and menu entries are written in title case.
- "Retry" on a folder that could not be opened, or on an item whose details Dropbox did not give, now looks into that one folder or item again, on the device and in Dropbox. Until now it only tried the last known state again, and new files in the folder waited for its next change.
- "Retry" on an item that Dropbox lists under a name no device can use tries only that item again. It does not read the whole Dropbox folder of the pair.
- "Retry" now tries at once also when the whole pair, or the drive it is on, waits for its next try, and the waits start again from the shortest. Until now the wait went on.
- "Retry" is refused while its pair is paused, waits for the network or is on a restored drive, as a Repair is. On a pair that has stopped with a problem it starts the pair.
- The first-sync choices say in plain words which files are copied and which are removed. A folder that syncs again has a sentence of its own about files deleted meanwhile.
- Before a folder is removed from Dropbox, the question names the folder and says where to look for removed copies.
- The question before a folder leaves this device names the folder too. Notices speak of one notice where there is one, and say where ignored notices are and when a filter hides everything.
- The question before a file is deleted permanently names its full path.
- A finished sync or Repair in Activity names only what happened, failures first, for example "3 failed, 5 uploaded", or says "No changes".
- When Dropbox asks Sync Shark to slow down, Home says "Dropbox is busy. Sync Shark tries again by itself." A past wait in Activity says "Dropbox was busy".
- The size of the bin is shown in KB, MB or GB, no longer in bytes.
- On Windows, the field for an ignore rule is called "File or Folder Rule" and shows an example as a tooltip.
- On Android, "Check again" in Activity is now "Retry", and the bin is called "bin", no longer "app-private bin".
- The action that checks a whole pair is called Repair everywhere. "Sync Now" is now "Repair", and "Sync All Now" is "Repair All".
- On Android, Home no longer has "Sync Now". "Repair" is in the menu of each folder pair on Pairs, and "Cancel Repair" there stops a Repair that you started.
- The two actions for a changed pair folder are now called "Accept Folders and Keep History…" and "Accept Folders and Start a New First Sync…".
- A new pair is suggested as "New pair 2", "New pair 3" and so on when "New pair" is taken.
- The command `dropbox api` reports a refusal by Dropbox as refused, with exit code 2 instead of 1, and names the kind of fault when Dropbox cannot be reached.
- On the command line, `settings theme` and `settings status-icons` take only the spellings that the help lists, such as `high-contrast`. `Dark` or `highcontrast` is refused.
- With many left-out folders, each group of changes is recorded with far fewer database reads.
- When a left-out folder or file is renamed or deleted in Dropbox, Sync Shark no longer reads the whole folder pair in its database to look for the new name.
- On Windows, files that already match on both sides get their Explorer tick several at a time, no longer one after the other. When a tick cannot be set, the log says why.
- On Windows, "Common rules" on a pair's Exclusions tab is an icon with a tooltip, no longer a text button.
- On Windows, the button "Check again" is gone. The window reads again by itself when Sync Shark does not answer, and after a start that stayed unclear you can press Start again.
- On Windows, a path that you can click in the details of a notice, an activity or a file has the colour of the other text, no longer blue.
- On Android, the choice for mobile data is now kept in the settings file with your other settings. Your present choice is taken over.
- On Android, a pin button on the Files page lets its top part slide away while you scroll down. Sync Shark remembers your choice.
- On Android, Back in Files goes to the place you were in before, as on Windows, no longer always one folder up. The menu of the page has the way forward again.
- On Android, the question before you disconnect a Dropbox account is shorter: "Disconnect" with the name of the account below it.
- When a file was changed on both sides and the times do not tell which version is newer, Dropbox's version is kept, on every device. This device's version goes to Sync Shark's bin first; if the bin cannot take it, it stays and a notice says so. Until now this device's version was uploaded.
- When a file on one side and a folder on the other have the same name and no choice of a first sync decides, Dropbox's item is kept, because a folder has no time to compare. This device's file, or its folder with everything in it, goes to Sync Shark's bin first; if the bin cannot take it, it stays and a notice says so. Until now this device's item was kept.
- The first-sync choices say how "Newest wins" decides, also when the times do not tell which version is newer.
- A database made by a Sync Shark version older than 0.4.64 is refused as unsupported instead of being upgraded.
- When you untick a folder on one side while something in it still has to sync, the folder syncs first and the other copy goes after that, also after a restart. Until the other copy starts to go, you can tick the folder again. The question before the change says so, also on the command line. This also holds for a new folder pair and for a pair that gets another folder.
- On Windows, unticking a folder on the PC no longer makes you wait while its online-only files are downloaded. They are marked "Always keep on this PC" and downloaded like any other file. When a download fails, the file gets a notice and is tried again, and the folder stays in Dropbox until then.
- The command line says the same after every removal of a folder pair: that the pair was removed and that your files were not deleted. After "cancel" it only says that the pair was not removed.
- On Windows, the letter and the name of a Dropbox drive can be changed only while the drive is off. Until now they could be typed while it was on, without effect.
- On Windows, the question to try again after settings could not be saved is titled "Sync Shark", no longer "Settings".
- The notice about a download with the wrong version says that sync tries again by itself.
- A folder pair with the same account and the same two folders as an existing one is not added again: the app and the command line say "Already paired". Pairs that overlap or lie inside each other can still be added.
- An existing folder pair is not changed to the same account and the same two folders as another one: the app and the command line say "Already paired".
- Only one backup or restore runs at a time. In Windows Settings the other cannot be started meanwhile, and `settings save` and `settings restore` wait until the one before is done.
- On Windows, the downloaded setup of a finished update is deleted when the app starts, no longer only at the next update.
- On Android, update files that are no longer needed are deleted when you open the app.
- On Android, Settings measures the bin only when you tap "See Size".
- On Android, Home shows "?" when the number of open notices is not known.
- On Android, the notification changes at most once every five seconds, so it may leave out short steps. This does not slow down syncing.
- On Windows, what an update download left when it was cut off is deleted when the app starts.
- The theme list in Windows Settings now shows AMOLED and High contrast instead of internal names.
- The Clear icon in the Windows filters and the icon of Common rules are no longer blue.
- Changing whether new files are online-only no longer scans the whole pair.
- Creating or moving a pair on Windows now asks everything in one box, which says what your first-sync choices will do.
- On Windows, Disconnect now asks before it disconnects a Dropbox account, and Retry asks again before it repeats a delete or restore in Files.
- On Windows, Home starts on All pairs when you have more than one pair.
- The Dropbox folder search in the Windows pair editor starts when you press Enter.
- When something in the Windows app fails for a technical reason, the app says so in plain words and writes the details to its log. The same goes for a single file of an upload, download, link or other file action, and for a new folder on the PC.
- The command line answers a lost reply, a partly completed action or a host of another version with a sentence. It refuses a period it cannot measure and an ignore rule whose type is misspelled.
- Emptying the recovery bin or removing old entries from it no longer touches the Recycle Bin folder on removable drives.
- `logs` shows when a run started and ended, how long it took and what it did.
- Counts of moved or removed items use a thousands separator.
- Saving many folder choices at once, and many renames around left-out folders, does less work.
- The explanation of Keep Everything says that it also brings back files deleted on one side.

### Fixed

- On Android, a file that is put into an empty folder while that folder is being removed stays where it is and is no longer moved to the recovery bin with the folder.
- On Windows, when Sync Shark runs as administrator, an item that is moved while its change is being read keeps its history in Dropbox, and a left-out one stays left out.
- What lies in a new folder whose name cannot be used in Dropbox now has its own notice and no longer holds up the removal of an unticked folder when this device knows that name as unusable. Until now it was tried again every one or two seconds without a notice, and Dropbox was asked for the folder each time.
- When a left-out folder was deleted on this device, is then renamed in Dropbox and a new folder gets its old name there, files with the old names come to this device. Until now a file with an old name and the same content could be missing on this device without a notice.
- When a left-out folder was deleted in Dropbox and you rename it and make a new folder with its old name, all files of the new folder are uploaded. Until now a file with an old name and the same content was missing in Dropbox without a notice, and Sync Shark asked again and again to delete files that were gone there.
- On Android, a folder that you delete after moving one of its subfolders to a place that cannot be read does not come back empty, and the subfolder is not deleted in Dropbox. The deletion waits until the subfolder can be read; the subfolder then keeps its history.
- With "Respect deletes", a file that only this device has is uploaded as new when Dropbox refuses for good to give the history of its name, and a notice says so. Until now it was tried again and again and never uploaded.
- When the clock of this device is wrong, Sync Shark takes the measured difference to Dropbox's clock into account when both versions of a file changed and the newest one wins, and in the time it gives an uploaded file in Dropbox. Until now the older version could win. Edits made within a few seconds of each other, or around a change of the clock, can still go the wrong way; the losing version then goes to the bin.
- On Windows, a left-out file stays left out when you move it to the place of a file that Sync Shark could not read. Until now it could be sent to Dropbox while Sync Shark was busy.
- Ticking a left-out file or folder that only one side has syncs it. Until now it stayed out of sync.
- On Windows, a folder that is left out stays left out when you move it into a new folder that has the old name of another item you left out. Until now it could be sent to Dropbox.
- What you left out no longer shows a notice that it could not be read or was skipped, also not for a moment, and the notice that its removal was refused stays. When it syncs again and still cannot be read, the notice comes back.
- A notice that a file could not be read goes away when the file was never synced and has been deleted, also for files noted by an earlier version. Until now Sync Shark tried such a file again and again, and a first sync could stay open because of it.
- On Windows, a file that waits to be uploaded can be saved, renamed and deleted by its own program. Sync Shark keeps it from being changed only while its bytes are sent, no longer while the whole group of files waits, for example when Dropbox asks Sync Shark to slow down.
- A large file that another program changes while it is being uploaded is sent again as a whole, also when that program keeps the size and sets the old time back.
- The log says how long Dropbox asked Sync Shark to wait, also when a wait of one second grows to five minutes.
- When you move a folder that is left out while Sync Shark is busy with a long transfer, what you then make at its old place syncs at once. Until now it could stay on the device until it changed again.
- When a folder that is left out is renamed in Dropbox while Sync Shark is busy with a long transfer, what is then made in Dropbox at its old place syncs at once. Until now it could stay away from the device until it changed again.
- While a folder is in a first sync or syncs again, an edit made after its scan goes to the other side like any other edit. Until now "PC wins" or "Dropbox wins" could undo it, and "Newest wins" could show a conflict that was none.
- A change made in Dropbox while a folder that syncs again is being scanned now reaches the device. Until now it could stay unnoticed until the same item changed again.
- On Windows, when you moved a left-out folder away and gave its old name to another folder just before their parent folder syncs again, the left-out folder stays left out and the other one stays synced. Until now the left-out folder could be sent to Dropbox and the other one deleted there.
- While a first sync with Respect Deletes is still running, a new file that you make under the name of a file you just moved or deleted stays on the device and goes to Dropbox. Until now Sync Shark could take its own deletion of the old file for yours and move the new file to its recovery folder. The same goes for what you make in a folder with the name of one you just moved or deleted.
- A Save whose folder ticks change nothing no longer shows an empty question "Confirm Folder Changes". The rest of the Save goes on, and the ticks show what the folders have.
- An account without a readable name shows its ID everywhere, so two such accounts can be told apart.
- When the online-only files of a folder pair cannot be downloaded before it is removed, or before its folders change, the command line reports a failure and names the file. Until now it reported a wrong command.
- When the database was lost and you add a folder pair again, its old definition no longer stays in the settings and in a saved copy.
- Home shows where a file that comes back from the bin is going, no longer its place in the bin.
- The notices of one folder pair that cannot be read no longer hide those of the other pairs. Windows and Android show both the notices and the reason.
- On Windows, after an answer without pictures Files asks for pictures again only when you press Retry or open another folder, no longer at each scroll.
- On Windows, the details of a run no longer open beside an empty list when Sync Shark stops answering at that moment.
- On Windows, Home no longer reads all logs again at each change for as long as one of them is damaged. The other logs count, new changes appear, and the note stays.
- On Windows, Home and the tray also show the good lines before a line that is too long to show.
- On Windows, the totals of an action in Files begin with the word on its button, for example "Delete", no longer with an internal name.
- On Windows, a file type without an icon is looked up once, no longer each time a file of that type comes into view.
- On Windows, "Sync Again" on a notice is refused when the pair's folders changed after the notice was shown.
- On Windows, "Exclude", "Keep Not Synced" and "Keep in Dropbox Only" on notices are refused too when a pair's folders changed after your click.
- The note about history that could not be read no longer names Retry where there is none.
- On Windows and Android, Retry on a notice is grey while its folder pair is paused, waits for the network or has stopped because its drive was restored. "Retry All" counts and sends only the notices whose pair can retry now. Until now you could press it, but nothing was retried.
- On Windows, Repair is grey while its folder pair is paused, on Pairs, on Activity and in the menu of the tray. Until now you could press it, and Sync Shark refused.
- On the command line, a refusal and the answers of `folders create`, `folders create-local`, `pairs add` and `settings save` stay on one line when a name holds a line break or another control character. JSON answers are unchanged.
- On the command line, the line below a notice names `retry` only where the notice offers it.
- On Windows, the log says when you go to another place on the Files page and when you turn Show Deleted on or off, without the name of a folder.
- On Windows, the log says when you choose another account or All Accounts, without its name.
- When the connection drops, or Dropbox's answer breaks off, while a folder is checked before it is deleted in Dropbox, the folder waits and is tried again. Until now it got a notice that it could not be read.
- When a file from Dropbox replaces a folder and something in the folder cannot go yet, only that item says why. Until now the folder got a notice that the kinds differ.
- When Dropbox's version replaces a file or folder of this device in a conflict, the notice that says so stays. Until now it could vanish at once.
- On Windows, an online-only file that could not be read when Sync Shark last saw it is put back like the others when Windows has lost the pair's registration. Until now it counted as deleted.
- A file that was moved on the PC is not deleted in Dropbox under its old name before it is there under its new one. Until now that could happen when the new folder was still waiting for its first listing, or when the upload had to be tried again.
- A synced folder that was moved to a place that cannot be read keeps its files in Dropbox also when a new folder takes its old name while Sync Shark starts and lists the PC.
- On Windows, a file or folder you left out stays left out when you move it into a folder that was made at the same moment, or while Sync Shark was closed. Until now its files could go to Dropbox. A synced one moved like this is now moved in Dropbox too, not deleted and uploaded again.
- On Windows, when you move a left-out folder away and another folder takes its old name at the same moment, or while Sync Shark was closed, the other folder is synced with all its files. Until now its files could stay out of Dropbox, and those of a synced folder could be deleted there. Explorer's marks go with the left-out item.
- On Windows, when another folder takes the name of a synced folder while Sync Shark is busy, the files that are in both stay the same files in Dropbox and keep their older versions there. Until now they could be deleted in Dropbox and uploaded again.
- On Windows, a file or folder you left out also stays left out when Sync Shark reads the move in two parts, because it is far behind or is just listing the folder. Until now its files could go to Dropbox. A synced one moved like this keeps its history in Dropbox.
- When the folders of a pair changed before you change its folder ticks, the app says so. Until now Windows said only that Sync Shark did not complete.
- On Android, a theme or icon style that you saved is shown from the first screen on, also when it is the standard one and an older version kept another.
- On Windows, when a folder pair or a folder in it cannot be read, Home says which folder, and whether on the PC or in Dropbox. Until now it showed an internal name.
- A conflict notice, and the line after "Use This PC's Version", no longer say that an online-only file is in the bin. Its content is only in Dropbox.
- Cancelling `dropbox api` while the answer of a read is saved to a file no longer reads as a failed export.
- When you move or copy items in Files into several folders and Dropbox does not answer about one of them, only the items for that folder fail, each with its reason. Until now the whole action ended and the rest was not moved.
- A notice about a name that the device cannot use no longer says "Rename it in Dropbox", and a rename on the device is no longer called a rename in Dropbox.
- On Android, Home says "files and folders checked" during a first sync, because the number counts both.
- When a file changes while an action on its earlier version is refused, the new version starts without the failed tries of the old one, so it is not held back longer than needed.
- When `dropbox api` fails for a reason outside Dropbox, the log names the cause.
- On Windows, a drive that was put back to an earlier state while Sync Shark was reading its change history always stops the pair with a notice. In one case a Repair could start instead.
- Leaving the system's folder chooser on Android, or having none, is written to the app's log.
- Files no longer offers Preview on a folder whose name ends like a file type.
- Saving folder ticks does what the ticks on the screen say, whichever you clicked first. When you untick a folder and tick something in it again, the rest of the folder goes and what you ticked stays. A folder ticked inside two left-out folders syncs.
- Ticking a folder ticks everything in it, and unticking it unticks everything, also when a folder inside was left out or the folder already has a tick that is not saved.
- The top folder of a pair shows a dash as soon as something in it is unticked, on the side where it is unticked, also before you save. A click on the dash ticks everything in it, and a second click unticks everything.
- A new folder pair no longer leaves out a folder or file that only one side has and that you did not untick there. On Android, its line in the folder tree says so before you save.
- On Android, when you untick a folder and tick something in it again, a file or folder in it that only the other side has no longer says that it goes. It stays in sync, and its line says so.
- On Android, in a folder that holds only files, the line of a file that only one side has now also says before you save that it stays in sync. Until now it could say that the file stays on one side only.
- While a Repair that you started runs, Cancel is no longer offered when Sync Shark has to scan the folder anyway because it lost its place on the PC. Until now the scan started again right after a Cancel.
- Files says "All Accounts", as Home says "All Pairs".
- When a folder is unticked on one side, a file that is missing on the side that loses its copy no longer counts as deleted: the copy that is kept stays.
- When Dropbox had already deleted something but its answer was lost, Sync Shark now sees that it is gone. Until now that check could fail and the removal was tried again.
- On Windows, the menu of a file in the folder trees of a pair says "Keep on this PC" instead of "Keep on this {0}".
- On Android, a left-out file or folder stays left out when you move it into a new or renamed folder, also when something else takes its old name. Until now it could be sent to Dropbox. What takes its old name syncs at once, with everything in it.
- On Android, when you rename a left-out folder while Sync Shark is closed and give its old name to a new folder, the new folder syncs at the next start. Until now its files stayed on the phone without a word until something in it changed or the app started again.
- On Android, a folder that takes the old name of something you moved is read at once with everything in it. When Android refuses to let Sync Shark watch it, it counts as not read, and nothing it held is deleted in Dropbox.
- On Android, a file that arrives from Dropbox in a folder at the moment that folder is read again is no longer taken for deleted.
- On Android, a file that you change while its folder is being removed, because the folder was deleted in Dropbox or unticked, stays on the phone. After a deletion it is synced; after an untick a notice says that something was left. Until now the change could go to the bin without being synced.
- On Android, a file that arrives in a folder at the moment the emptied folder is removed keeps the folder. Until now it went to the bin with it.
- On Android, a version that is being brought back from the bin is no longer deleted to make room for another file while it is read.
- On Android, when a file comes back in Dropbox and the bin still has the same version, Sync Shark checks that copy and uses it. If the copy cannot be used, the file is downloaded.
- On Android, a download that another app changes before it is in place is no longer taken for Dropbox's version.
- On Windows, a left-out file or folder stays left out when its folder is renamed, a new folder takes the old name and you move the item back into that one. Until now it could be sent to Dropbox.
- When you left out an item inside a folder that is left out too, and the folder is renamed while Sync Shark is closed, both stay left out. Until now the item inside could be sent when you ticked the folder again.
- When you rename a folder and also move something else into it, the folder is moved in one step, in Dropbox and on this device. Until now its files could be moved one by one, and a folder renamed in Dropbox could keep its old name on this device.
- On Windows, when Windows no longer has the folder of a pair registered for Sync Shark, Home says that the folder could not be read. Until now it showed a code. The code is still in the log.
- On Android, a file or folder that the system refuses is reported as refused by Android, not by Windows.
- On Android, a file or folder renamed to a name with a backslash, which Dropbox does not allow, no longer counts as deleted. It gets a notice, and Dropbox keeps it under its old name.
- On Android, Exclude, Keep in Dropbox only and Keep not synced are offered for the notices of several reasons and several folder pairs at once, when all of them allow it. You are asked once.
- On Android, a notice about the folder pair itself no longer hides the actions for all other notices.
- On Android, when Sync Shark stops answering while Retry, Ignore or Restore runs for many notices, the sheet still says how many were done, together with the reason.
- On Android, an open notice list also follows changes while it loads or after a load failed.
- On Android, a choice in the list on the Exclusions tab counts when you ticked the pair's own folder before it. Until now the Save replaced it with the earlier tick.
- On Android, Remove asks about every unsaved change of a pair, and Discard Changes there sets back every tick and choice.
- On Android, the first-sync choices of a Reset no longer carry over to the next move of the pair.
- The status fin on the Android Home has the same size as on Windows.
- On Android, restoring a backup goes on when the phone is turned: the questions that are left and the result appear on the new page, and no folder pair is skipped by the turn.
- On Android, a backup that was written completely is no longer reported as failed when the app that keeps the file does not tell its name.
- On Android, a failure on any page says what to do in the same words, and the exact reason is in the log.
- One item in Dropbox whose path cannot be used no longer stops its folder pair. It gets a notice and everything else syncs.
- One file on the PC with a name that Windows refuses, such as CON.txt or a name with a dot at the end, as other tools can make it, no longer stops every folder pair on its drive. It gets a notice and everything else syncs.
- When something with a name that Windows refuses is synced again, the folder pair no longer starts over and over. The item gets its notice and everything else syncs.
- A Dropbox folder whose name Windows refuses, such as "Notes: 2024", can be chosen for a folder pair.
- While a folder is downloaded or listed for a Save, for the removal of a folder pair or for a change of its folders, you can pause, cancel and work with other folder pairs. Until now every other action waited until that was done.
- On Android, when the connection breaks for a moment during the last part of a large upload, that part is sent again instead of the whole file.
- On the command line, a name with a line break or a control character no longer breaks the lists of notices, exclusions and online-only files.
- A Dropbox folder at the top of a folder pair whose name is only a blank character can be opened in the folder tree and left out.
- A Repair that you cancelled is shown as Cancelled in the tray menu, no longer as Failed.
- The notice that a pair's Dropbox folder was replaced stays when Sync Shark starts while the folder on the PC cannot be read.
- When Dropbox may already have done a rename from a notice and Sync Shark then fails, the answer is that the rename is unconfirmed. Until now it said that nothing was done.
- The notice that stopped a pair now counts on the Notices page and can be chosen in its filter. Before, the page said "0 items".
- The question before a change of folder ticks says "1 file", no longer "1 files".
- On Windows, the tray icon stays sharp when the screen scaling changes while Sync Shark runs.
- On Windows, the open tray shows a notice that took the place of another one, also when the number of notices stayed the same.
- On Windows, Exclude, Keep in Dropbox only and Keep not synced are offered on the Notices page for several reasons and several folder pairs at once, when all of them allow it. You are asked once.
- On Windows, when actions on the notices of two folder pairs fail, the later answer no longer hides the other error. Both are shown, and each names its folder pair.
- On Windows, an action on one notice that succeeds no longer clears an error that another action has shown in the meantime, and the list is read once for it, not twice.
- An action in Files that was never sent, for example because Sync Shark was not running, is counted as failed and can be tried again, not as unknown.
- Files says why an action was refused: the name at the destination is taken, the item was changed or removed in the meantime, the account is not connected, or an item would go into itself. Until now an item that was gone was called "already taken by a different item".
- Files also says why an incomplete download, deletion, restore, link or upload was refused, and names the new name when Dropbox does not allow it, no longer the old one. `dropbox api` says when the account is not connected.
- On Windows, when a drive is full, the recovery bin deletes its oldest files to make room for a download, as on Android. A download that would not fit even without the whole bin is skipped with a notice, and everything else goes on.
- On Windows, an update that fails its checks no longer leaves its installer behind.
- On Windows, a folder on the Dropbox drive opens without starting its list again each time something changes in another folder of the drive, for example during a large copy.
- On Windows, switching off the Dropbox drive also removes the name it had in File Explorer.
- On Windows, the app writes its failure details to a new log at each start, beside the other logs. Until now they went to one file, and once that was full the newest details were missing. The new logs are part of the diagnostics you save and are deleted with the other old logs.
- On Windows, accepting or resetting a pair's folders is refused, with a reason, when they were changed elsewhere while the question was open.
- On Windows, Dropbox changes keep arriving on the PC while Windows cannot say where its change journal ends. The pair shows the reason and keeps trying. Until then, changes made on the PC wait, and so do folders deleted or moved in Dropbox.
- A folder on the PC that could not be opened for a while and then could again no longer counts as another folder: its files are not deleted in Dropbox.
- A folder that you move on the PC and that cannot be opened at its new place is no longer deleted in Dropbox. It is moved there as soon as it can be opened, and files made in it meanwhile are uploaded. That also holds when another folder or a file gets the old name, and when the folder it was in is deleted.
- When you rename a synced folder on the PC or phone and another folder or a file gets the old name at once, Sync Shark reads the renamed folder first and then moves it in Dropbox. Until now its files were deleted there and uploaded again. In rare cases this still happens.
- When you rename or move a synced file and Sync Shark cannot read it at its new place, it is no longer deleted in Dropbox. It keeps its old name there and is moved once it can be read. A link, or an online-only file of another cloud, is never read: the copy in Dropbox then stays under the old name until you change it.
- When a folder that could not be opened was replaced by another one, the files in the new one are no longer missed once it can be opened.
- When you move a folder on the PC or phone, its files count as moved as soon as Dropbox confirms the move, and no longer go to the recovery bin for a time. A file that is deleted, moved or renamed in Dropbox at that very moment can stay on this device until the next full Repair.
- Moves, new folders and deletions in Dropbox no longer wait behind long uploads and downloads.
- A left-out folder stays left out when you rename it while it cannot be opened, and when another left-out folder gets its old name at the same moment.
- A file or folder that you rename or delete while its folder syncs again is renamed or deleted on the other side too, once Sync Shark has looked through the folder. Until now it could end up under both names or come back.
- On Windows, a file you delete while Sync Shark looks through a folder that syncs again is deleted in Dropbox too. Until now the deletion could be missed.
- A file that was renamed in Dropbox to a name your device cannot use, and is then deleted there, goes to the recovery bin, and its notice ends. Until now it stayed for good.
- When a file is moved in Dropbox out of a folder to a name your device cannot use, and the folder is deleted, your copy stays as long as Dropbox has the file. Until now it went to the recovery bin with the folder.
- When a folder that was not synced syncs again with Keep everything, a file you deleted on one side meanwhile is copied back. Until now the other copy was deleted too.
- When a file on one side stands against a folder of the same name on the other and Sync Shark stops right after it removed the one that lost, the one that won is no longer deleted at the next start.
- In a folder that was kept on one side and syncs again, a change of a file that is already copied back is synced, and no longer reported as two different copies.
- A synced folder that you delete while the folder pair is still in a first sync is deleted on the other side in one step. Until now it went file by file, and other uploads and downloads waited for it.
- On Windows, an online-only file that has to be uploaded is downloaded first and then uploaded, for example when Dropbox no longer has it. Until now such an upload was tried again and again and never happened.
- On Windows, an online-only file with a name Windows cannot use, such as "a.", no longer keeps its folder pair from starting after Windows has lost the pair's registration. The file stays in Dropbox and gets a notice.
- On Windows, a synced file or folder that you rename to a name with a dot or space at the end is no longer deleted in Dropbox when Windows reports the change without the name.
- On Windows, a file that arrives in a folder at the moment the emptied folder is removed from the PC keeps the folder. Until now it went to the recovery bin with it.
- In a first sync with Respect deletes, a folder that was deleted in Dropbox with its files is now removed from the PC as well. Until now it stayed there empty, was made again in Dropbox and got the notice "Folder kept".
- A folder that you delete in Dropbox no longer comes back empty when a file in it had got a new date on the PC without a change of its content.
- Retry on a file that could not be read, and the retry that Sync Shark makes by itself, now look at the file again. Until now a file that could be opened again stayed unsynced until it changed.
- A file that Sync Shark cannot read and that you then delete no longer keeps its notice and is no longer retried.
- The notice that a Dropbox account is not connected goes when you connect the account again.
- A file that you move out of a folder on the PC before you delete the folder is no longer deleted in Dropbox with the folder while Dropbox makes its move wait.
- On Windows, a file on the Dropbox drive that was kept on the PC but not uploaded is also listed in Notices when its place in Dropbox could not be recorded.
- On Windows, a file on the Dropbox drive that is renamed while a program has it open can still be saved or deleted by that program. The save could be refused and kept on the PC.
- When Dropbox asks Sync Shark to slow down while it checks on changes it has already accepted, Sync Shark waits as long as Dropbox says and then asks again. It no longer starts the folder pair over.
- When your Dropbox account moves to another space, for example because you join a team, its folder pairs stop and a notice tells you to reconnect the account. Until now they kept trying.
- When a folder that was not synced syncs again with Match exactly, the copies on the side you chose stay and are copied back, also when you deleted one on the other side meanwhile. Until now such a copy was moved away.
- When you keep a file or folder on one side only, a copy is taken off the other side only while both sides have the same synced version. A change that was never sent, or a copy the kept side no longer has, stays where it is and is reported.
- Before you untick something that has changes still to sync, the question says how many wait, also for a file that was never sent, when you untick both sides, and on the command line.
- While a folder is still being taken off one side, a change of its ticks, or of a tick inside it, is refused with one sentence until that is done. Until now the folder could be removed and copied back.
- When you tick a folder and one inside it is still being taken off one side, that removal now goes on until it is done. Until now it stopped halfway without a word.
- When Dropbox is busy while Sync Shark takes a folder off Dropbox, the rest is finished a little later. Until now it stopped there, and a notice said that some items were new or changed.
- A file that a program has open no longer makes the whole folder pair start again when its folder is taken off the PC. The file stays and is reported, and everything else goes at once.
- On Windows, a new folder pair leaves out what Dropbox's own app was told to ignore. You can tick it later.
- On Android, the question before a pair is created or moved no longer says that no files will be removed when the chosen first sync removes some.
- On Android, searching the Dropbox folders of a pair starts when you press search, not with every letter.
- On Android, a folder that the phone cannot watch, for example because it watches too many already, no longer stops its folder pair. It gets a notice and everything else syncs.
- On Android, when a folder syncs again while other changes are being recorded, Sync Shark no longer reads the whole folder pair again. It finishes those changes first and then reads the one folder.
- On Android, a file moved into a folder that the phone cannot watch is no longer deleted in Dropbox.
- On Android, a folder moved to a place where the phone names it but does not give its details is no longer deleted in Dropbox.
- On Android, an update that is refused before the installer starts can be tried again or removed. Its installation stayed open until now.
- On Android, a file the recovery bin cannot take can be deleted permanently from its notice, after a question.
- On Android, a folder that you make after you deleted a file, or a file after a folder, is no longer taken for the deleted one when the phone gives it the same internal number. Until now the old item was first moved in Dropbox and then deleted there.
- On Android, when you delete a left-out file or folder and the phone gives its internal number to a new item of the other kind, the new item syncs. Until now it could be left out without a word.
- On Android, starting a new first sync from a notice, and ticking a "Not synced" folder again, now ask who wins and what happens to files on one side.
- On Android, ticks in the pair editor are no longer lost after a cancelled Save, and a draft survives when Android rebuilds the page.
- On Android, a keyboard can no longer change the folders of a pair while the pair is being saved.
- On Android, the folders of the phone open without waiting for Dropbox, and a folder that cannot be read or created says why.
- On Android, a folder with thousands of files or folders opens in the pair editor and in both folder choosers without building a row for each of them. In the pair editor the list is at most as high as the page and scrolls by itself, as on Windows.
- On Android, when a folder pair changed while its page was open, Save, a change of its folders and both "Accept Folders" buttons show the pair as it is now and say why. What you typed stays. Your ticks and a move that you have not saved stay only while the pair has the same folders, also when Android rebuilds the page. Until now, saving ticks in that case lost all unsaved changes on the page.
- On Android, ticking a folder in the pair editor no longer builds both folder trees again.
- On Android, a folder in the pair editor that cannot be read says why and offers Retry. The exact reason is in the log.
- On Android, when it is unclear whether a new pair was saved and you press Save again, the pair is no longer created twice.
- On Android, a folder pair now says the same on the Pairs page as on Home.
- On Android, a folder pair whose history cannot be read for a moment no longer makes all numbers on Home unavailable. The other pairs' numbers stay, and it is read again by itself.
- On Android, Home goes on counting past a damaged log and says that the numbers are partial.
- When Dropbox is full, the notice says so and that a syncing folder pair tries again by itself once there is space. Until now it sent you to a Repair.
- After you reconnect a Dropbox account that has moved to another space, a folder pair whose Dropbox folder is still the same goes on by itself, after comparing everything once. If it is another folder, you are asked.
- Sync Shark checks at each start that a folder pair's Dropbox folder is still the same one before it sends anything. Until now it did not notice when the account had moved while it was closed.
- When one folder pair cannot start, as Sync Shark starts, when you switch all pairs on or when a pause for the network ends, it is switched off and shows why, and the other pairs start. Until now the pairs after it did not start.
- While one file is uploaded by itself, other changes in the same Dropbox account no longer wait for it.
- On Windows, a settings file that holds the phone app's choice for mobile data is no longer refused. The choice stays in the file.
- A settings file from a newer version of Sync Shark is always called newer. Until now one with a setting this version does not know was called unreadable.
- On Android, when a change of the settings cannot be saved, the settings stay as they were and the app says so. When Sync Shark is stopped in the middle of a save, its next start brings back the settings that match your folder pairs.
- When the connection breaks for a short time during the upload of a file above 150 MiB, the upload goes on from the part that Dropbox has. Until now it started again from the beginning. If the last part breaks after the whole file was read, it still starts again.
- On Windows, Activity shows new rows of every chosen pair by itself, no longer of only one, and the events of a run that is still going continue. If one log cannot be read, its message stays until "Retry" has read it, and the other pairs go on.
- When the end of a timed pause cannot be saved, for example because the disk is full, the pair stays paused until you resume it or Sync Shark starts again.
- On Android, a log that cannot be read no longer keeps Activity from showing new rows of the other pairs, and you can still scroll. "Retry" reads that log again.
- On Android, Home shows the numbers counted so far, followed by "counting…", while the changes of the other pairs are still being counted.
- When you save a folder as Not synced while Sync Shark is reading its next changes, the folder is left alone from that moment: nothing in it is sent, downloaded or deleted any more.
- On Windows, a file that you delete in a folder while Sync Shark is closed and the folder cannot be opened is now deleted in Dropbox once the folder can be opened and something changes in it. Before, it stayed in Dropbox until the next Repair.
- On Android, a file that you delete from a folder, or move out of it, while the phone cannot list that folder is now deleted or moved in Dropbox once the folder can be read and something changes on it. Before, it stayed in Dropbox until the next start.
- A folder that you tick again and that cannot be opened no longer stops its whole pair. It is skipped with a notice, and the rest of the pair syncs. Sync Shark looks into the folder again after a change that lets it be read, at the next start of the pair, and when you choose Retry.
- On Android, a long press in Files selects the item you press, also when the list changes at that moment. If the item has gone by then, nothing is selected. Until now it could select another one.
- On Android, a timed pause ends at the time its choice named, also when you leave the question open for a while.
- On Android, Exclude, Keep in Dropbox only, Keep not synced and Sync Again on a notice are refused when the pair's folders changed after you chose the action.
- On Android, the last page of Activity no longer goes blank when the status of a folder pair changes.
- On Android, when a folder pair is removed while one of its runs is open in Activity, Activity shows all pairs again.
- On Android, when one of a pair's logs could not be read for a moment, Home reads it again by itself. Until now its numbers could stay partial.
- On Android, Home keeps saying that the files being synced now cannot be read for as long as that is so. Until now the next update could put another text in its place.
- On Android, when the phone cannot open one of its own settings pages, for example the one for Wi-Fi or for the battery, Sync Shark stays open and says that the request could not be confirmed. Until now it could close.
- On Android, when the phone cannot watch any more folders, the log and the details of the wait in Activity now say so. Until now they gave no reason.
- When a folder syncs again and, at that moment, a left-out item in it is moved away and another folder takes its name, the files in that folder are no longer deleted in Dropbox.
- When Sync Shark is stopped during a download from the Files page, its next start deletes the unfinished file.
- On Windows, you can rename, move or delete a folder while Sync Shark lists it. Until now Windows could say that the folder is in use. While Sync Shark lists a folder inside it, Windows still refuses to rename or move it.
- When a whole folder is deleted in Dropbox, Sync Shark no longer reads the unchanged files in it before the folder goes to the recovery bin. Files whose size or time changed are still checked, and an edited file is kept and uploaded.
- On Windows, if reading recent changes from the change journal fails, Sync Shark now tries the same read again before it starts a Repair.
- Just before Sync Shark deletes a folder in Dropbox, it now checks again that the same folder is still in the same place. Before, a folder that was moved or replaced while the deletion waited could be deleted by mistake.
- Cancelling a removal now also stops a deletion that is still waiting to be sent to Dropbox.
- A rename or move that is refused or has to wait is no longer tried again at every turn. Both names now wait together until the next try.
- When a file or folder is renamed to a name the other side can't use and something else then takes its old name, the new name gets its own notice. Until now it stayed out of sync without one.
- Emptying Sync Shark's recycle bin now removes only the entries found when emptying starts. A file version that arrives after its bin was checked stays and can still be restored. Entries that can't be read also stay.
- If the search index for an Activity log can't be written on Windows, Sync Shark no longer tries again each time you open Activity. Searches read that log directly until Sync Shark restarts.
- On Windows, showing only runs in Activity or the tray no longer loads every file entry as well.
- On Windows, an open tray window now switches to the new day at the first update after midnight, so files still being copied stay visible.
- When a file you keep on this PC changes in Dropbox, the new version replaces it only once it has arrived completely. Before, an interruption could leave a cut-off file.
- If another program is reading such a file, the replacement waits and the file stays marked to be kept on this PC.
- A file or link in the place of a pair's folder now stops only that pair. Before, every pair on the same drive stopped noticing changes.
- A file that cannot free its space now shows the reason instead of being tried again without a word.
- On Windows, a file you chose to always ignore can no longer be deleted for good from a window that still shows its old notice.
- Two failed attempts in a row to save the settings no longer damage the settings file.
- When the disk is full, Sync Shark now says so when it opens, saves or copies its database.
- Moving several items in Files continues with the others when one of them would move into itself. That one is shown as failed.
- For a Dropbox team account, the used space now belongs to the same total that is shown beside it.
- When Dropbox refuses something, the reason Dropbox gave is kept. A full account is reported as full.
- Saving folder choices for thousands of folders no longer gets slower and slower.
- Names with a colon are shown in full in Activity.
- Ctrl+C ends `activity` and `drives list` while they wait.
- Setting the clock of the PC back no longer keeps an expired Dropbox sign-in in use.
- On Windows, a Save that fails while you leave the pair editor now shows its reason and keeps your changes.
- On Windows, choosing a folder while other changes are unsaved now says why it is refused.
- On Windows, a folder that cannot be read in Dropbox no longer marks the folder on the PC as failed.
- On Windows, the list in Files stays in place after an action.
- On Windows, a name you are typing stays open while you use its menu or another program.
- On Windows, the details panel stays open while you scroll the list, and Escape first closes what you are using.
- On Windows, Notices now says when stopped drives or preserved saves cannot be read.
- On Windows, Home shows a question mark when the number of open notices is not known.
- On Windows, the tray list follows the pair you filter by, and an old error goes away with the next update.
- The Windows tray menu no longer shows "Not available yet" under every pair.
- In Windows high contrast, marked rows stay readable, and a changed contrast theme is followed at once.
- If the sync service ends before it is ready, the Windows app now says the start failed and offers Start again.
- Opening the Windows app a second time on a busy PC is no longer reported as failed.
- On the network drive, a program that deletes a folder which still holds something is now refused, also when something arrives in the folder while the deletion waits.
- When the network drive cannot start, the app now shows the reason. Quitting Sync Shark also ends a drive set-up that is still downloading; once Windows is installing the drive support, it finishes first.
- Setup on Windows now shows its errors and warnings in a message, removes what it unpacked after a failed attempt, and stops when it cannot read the installed version. If it has to leave a folder behind, it names that folder before its window closes.
- On Windows, answering Yes to an open Reset question no longer resets a pair whose folder has come back in the meantime.
- On Windows, a file on the Files page that Windows cannot open in the browser no longer closes Sync Shark.
- On Windows, Files no longer offers Retry when such a file cannot be opened. That button only read the folder again.
- On Windows, the details on the Files page can be scrolled, so the preview can be reached in a low window.
- On Windows, a search in Files runs again after you act on a result, so an item that is gone no longer stays in the list.
- On Windows, the details of a failed move in Activity say Move instead of Rename.
- While a file you keep on this PC gets its new version, Activity shows one download for it instead of two entries.
- When the disk is full, Sync Shark no longer deletes older versions from its recovery bin for a download that still would not fit. Files whose deletion frees no space do not count as room any more.
- In a folder that syncs again, a file you replace with a folder, or a folder with a file, no longer comes back in its old form when the change has to wait.
- On Windows, one online-only file that cannot be opened no longer keeps its whole folder pair from starting.
- A file that keeps growing no longer holds up the rest of its folder pair.
- When a large file is interrupted while it is uploaded, finished files beside it no longer wait for it to be tried again.
- When Dropbox refuses a change with a very long answer, Sync Shark still tells the reason, for example that Dropbox is full.
- The command `dropbox api` no longer says that the effect of a refused read is unknown.
- When several folders in one folder sync again in one Save, each keeps the choice made for it. Until now "Keep Everything" for one could bring back files deleted in another.
- Setting a folder to Not synced no longer stops a removal that has already started in it.
- "Use This Version" acts only on the conflict it was shown for, and also works when the item was set to Always Ignore meanwhile.
- On Windows, Settings shows why the administrator approval could not be checked, also the first time.
- On Windows, Home tries again to read a damaged history at the next status update, and its note goes when that succeeds.
- When this PC's newer version won a conflict, the notice about it no longer disappears by itself when the same state is recorded once more.
- When a folder syncs again, two files of one size that both have no usable time are compared by content.
- Restore brings back exactly the settings and pairs that it listed, also when the file changed while the question was open.
- On Windows, a file you untick, or an exclusion you sync again, after a click on the top row of a folder tree is saved together with that click.
- On Windows, "This PC's version is used again" no longer appears on another folder pair that you selected meanwhile.
- On Windows, the drive letter and name can be changed again after a drive could not be turned on.
- On Windows, the details of a file kept on this PC name the PC.

### Internal

- Windows and Android share the code that reads a file's preview.

## [0.4.112] - 2026-12-23

### Fixed

- A first sync or Sync again now finishes even when some items have names this device cannot use. Later edits no longer show a false conflict notice.

## [0.4.111] - 2026-12-22

### Fixed

- A file or folder in Dropbox with a tab, a line break or another invisible character in its name no longer stops the whole pair from syncing. If your device cannot use the name, you get a notice for that item and everything else keeps syncing.

## [0.4.110] - 2026-12-22

### Added

- In Windows Settings, you can now choose how many days Sync Shark keeps removed and replaced files in its recycle bin.
- The new `settings theme`, `settings status-icons` and `settings bin-days` commands let you change these settings from the command line.

### Changed

- Sync Shark now saves the theme, status icon style and recycle bin retention period in `settings.json`. Your current theme and icon choices carry over when you upgrade.

## [0.4.109] - 2026-12-20

### Changed

- Activity searches on Windows over the last 7 or 30 days are much faster when few or no entries match. Sync Shark no longer reopens each log for every block of the index with no matches.

## [0.4.108] - 2026-12-20

### Fixed

- Activity search now builds its background index for pairs created before pair IDs became GUIDs. In 0.4.107, indexing silently skipped those pairs.
- Support exports once again include sync run logs for those older pairs. The logs had been missing from exports since 0.4.90.
- Desktop no longer logs refused previews or reads as actions. It now uses a shared check that Android can use for logging too.

## [0.4.107] - 2026-12-20

### Changed

- Activity searches on Windows are much faster. Sync Shark indexes Activity history in the background and removes each index with its log. If the index is unavailable or fails, search reads the log directly.
- Activity search now uses a faster, case-insensitive comparison. Some language-specific matches work differently: for example, German “ß” and “ss” are treated as different text.

## [0.4.106] - 2026-12-19

### Fixed

- Activity rows in the tray, the Home Activity card and the Activity page now show file names across the space above the size and time. Long names are shortened only when they reach the row icons.
- The Home status card title and icon now stay in place while the lines below change.

## [0.4.105] - 2026-12-19

### Changed

- The Home status card is about 11% shorter. It stays the same height as the status changes and fits without a scrollbar in normal use at any Windows display scale.
- The status fin on Home is about 10% larger.
- Pairs in the sidebar now uses the same link icon as the pair name on Home.

### Fixed

- The tray icon now matches the Home fin: orange while syncing, even with open notices, and red when idle with open notices or when a pair fails.
- On Android, the Home fin now matches Windows: orange while the selected pair syncs, even with open notices, and red when the pair is idle with open notices or fails.

### Removed

- The Home status card no longer has a details (>) button or a list of completed items. You can still find completed items in Activity.

## [0.4.104] - 2026-12-19

### Changed

- The Home status card shows the operation and item count in the title. An arrow between This PC and Dropbox shows the transfer direction, and a link icon marks the pair name. Progress reads “3 of 8” next to the bar.
- A red Notices icon appears beside Pause only when there are open notices. Select it to see notices for the pair or pairs shown on Home.
- Notices opens on All pairs from the sidebar. You can filter the list to one pair.
- Pairs now has its own icon so it is easier to tell apart from Files.
- Press Escape or click outside a row’s detail panel to close it.

### Fixed

- Activity dates now use the regional format you chose in Windows.

### Removed

- The Repair button is no longer on Home. You can still start a Repair from Pairs.
- The Changes card on Home no longer shows the last full Repair. You can still find it in Activity.

### Internal

- Desktop layout sizes now come from one shared file.
- The Android swipe test waits for navigation back to Home to finish before swiping to Pairs.

## [0.4.103] - 2026-12-19

### Added

- Home and the Activity tab now show files in progress above completed changes. When byte counts are available, each row shows the amount transferred, the total size and a progress bar.
- The tray's Activity list shows files in progress the same way, with the transferred amount and a progress bar when byte counts are available.

### Changed

- The Sync and Pause icons are now drawn at the same size as the Stop icon.
- The Home card 'Recent Activity' is now called 'Activity'.
- The Keep not synced icon is now drawn at the same size as the Sync icon.

### Fixed

- If an ignore rule hides a folder you selected for Sync again, the rest of the pair keeps syncing. When you remove the rule, Sync Shark uses the first-sync choices you made for that folder.

## [0.4.102] - 2026-12-18

### Added

- To stop a Repair you started, select Cancel on the folder pair or run `cancel-repair --pair <id>`. You cannot cancel automatic Repairs, unsettled first syncs or scans that have started saving their results.

### Changed

- On Windows, Sync Shark now keeps files it removes or replaces in a private recovery bin on the same drive instead of the Windows Recycle Bin. Files stay there for 30 days by default. In Settings, you can check the bin's size or empty it.
- On Windows, the Home status card shows what Sync Shark is doing, why and how far it has progressed. Expand the card to see recently completed items.

### Fixed

- When you rename or move a folder on Dropbox, Sync Shark checks which files have arrived at the new location before moving the whole folder on your device.
- When a file returns on Dropbox, Sync Shark can restore a verified copy from the recovery bin instead of downloading it again.
- If a settings change fails to save, Sync Shark keeps your previous settings and shows an error. It retries folder moves during normal sync and restores the matching settings file at startup after an interrupted save.
- On Windows, Dropbox API commands now accept hard-linked files stored on this PC as request or upload files.

### Removed

- Startup no longer imports legacy pair definitions or the old desktop name-fixing preference.

## [0.4.101] - 2026-12-18

### Fixed

- Dropbox API requests from the command line can now read their request or upload file when Sync Shark keeps that file in a synced folder on this PC.

## [0.4.100] - 2026-12-18

### Fixed

- Dropbox API requests from the command line can now read their request or upload file from inside a Dropbox-synced folder.

## [0.4.99] - 2026-12-18

### Added

- On Windows, use `dropbox routes` to list supported Dropbox API calls and `dropbox api` to run one from the command line with a connected account. Calls share Sync Shark's rate limits and batching rules. Writes require `--confirm`, and local exports never overwrite an existing file.
- Open a notice's menu and choose “Always ignore this file” or “Always ignore this folder” (stop icon). This hides all notices for that item without stopping sync. Restore one item or restore all to see notices again.

### Changed

- Open a failed download notice to see the full error message.

### Internal

- Moved folder pair status updates into shared code.
- The Android visual tour now reports the original failure even if cleanup also fails.

## [0.4.98] - 2026-12-18

### Changed

- When a newly added folder's first scan fails, Sync Shark retries it together with the rest of the folder pair instead of on its own separate timer.

### Fixed

- Renaming or moving a large folder is now applied quickly on the other side instead of stalling the whole folder pair.
- When a file fails to sync, the log now records what Sync Shark was doing and the actual error. A failed download is no longer reported as an unreadable file on this PC.
- On Windows, the Home status card keeps one size and shows the current file's name, with its full path on hover, so the page no longer jumps while Sync Shark works.

## [0.4.97] - 2026-12-17

### Changed

- On Android, while the Notices sheet is open and Sync Shark is on screen, the list can refresh automatically as the status of its folder pairs changes. A refresh keeps your filter, your place in the list and your last result. Bulk Retry, Ignore and Restore use the groups of notices selected when the confirmation opens, even if the sheet refreshes before you confirm.

### Fixed

- Files in a folder newly added on Dropbox now download several at a time instead of one by one.
- The status card’s processed count now rises as each change completes.
- On Windows, Home's Recent Activity and Changes totals keep updating during a long sync instead of freezing.

## [0.4.96] - 2026-12-17

### Fixed

- On Windows, when Sync Shark had to re-check local files after the Dropbox change feed stopped with an error, it now continues Dropbox from where it left off instead of reading the entire Dropbox folder again.

## [0.4.95] - 2026-12-17

### Fixed

- When Sync Shark reconnects to the original folder, it clears warnings that no longer apply about folder access, another app managing the folder, drive images stored inside it, or a folder on a network drive or a disk with an unsupported format.

## [0.4.94] - 2026-12-17

### Added

- Windows now checks for updates when you open or return to the app. Available updates appear only in Settings > About & Support > Updates. Downloads start only when you select **Update now**.

### Fixed

- Removing an ignore rule while sync is paused or waiting for a network now fetches newly included Dropbox files when sync resumes.

### Internal

- Scans reuse one prepared database statement per batch of observations instead of preparing it again for every item.
- Two checks in the private-data filter's self-test now target the filter's current code, so they fail again when the filter is broken.
- The release privacy scan now also checks the whole-file hash Windows writes into the installer package, so a hash that happens to look like an account ID no longer blocks a release.

## [0.4.93] - 2026-12-16

Built but not published; its changes ship in 0.4.94.

## [0.4.92] - 2026-12-16

### Fixed

- During a pair's first sync with Respect deletes, a restart, resume or reconnect that rescans only this device no longer forgets which files were deleted in Dropbox, so the usual Respect deletes checks still decide what happens to this device's copies instead of treating them as new uploads.
- During a pair's first sync with Respect deletes, a file or folder deleted in Dropbox while the first sync is still applying earlier changes is now recorded as deleted, so the usual Respect deletes checks decide what happens to this device's copy instead of treating it as a new upload.

## [0.4.91] - 2026-12-16

### Changed

- On Android, a deletion from Dropbox can wait if Sync Shark cannot find the local folder under either standard Unicode spelling of its name. In that case the local file stays in place instead of moving to the Sync Shark bin. No version is lost; this is a known limit.

### Fixed

- Many small files now upload several at a time instead of one by one, on Windows and Android, so a first sync of a large folder no longer uploads one file at a time.

### Internal

- Android reuses the folder selection it already made when moving a file to the bin, and a new emulator check covers the log line written when a file is placed in the bin.
- Removed a duplicate remote path check and corrected two code comments.

## [0.4.90] - 2026-12-16

### Fixed

- Names that differ only in accent form (composed or decomposed) are handled the same way on Windows and Android, including when a folder is re-added or a scoped rescan runs, and a file whose name the change journal reports in its exact on-disk spelling is found by that spelling first.
- Saving an ignore rule from the editor keeps the rule you typed and the pair list refreshes straight away.
- Editing a pair's rules applies the change to the rules as currently saved, so an edit made from an older view no longer brings back removed rules.
- A successful command or file change is no longer logged as an issue, and exported diagnostics now appear under their own Diagnostics heading.
- Windows checks the original sync folder when it changes or files appear to be missing. If the folder is gone or replaced, the pair pauses instead of deleting those files from Dropbox. Deletions can still sync during a permanent delete or a move to another drive while the original folder is still present.
- Windows now checks that the local folder is the original one when a pair starts. As on Android, if the folder is missing, syncing resumes automatically when the same folder returns.
- If a pair's local folder is replaced, Notices says so on Windows and Android: restore the original folder and the pair resumes by itself, or choose **Keep roots** to accept the replacement and keep sync history, or **Reset roots** to start the first sync again.
- An old warning that a pair's folder changed now clears when a full Repair confirms that both the local and Dropbox folders are the originals.

### Internal

- Local builds and CI now use the same .NET SDK and Android workload set so runner updates no longer invalidate the Android dependency locks.

## [0.4.89] - 2026-12-15

### Changed

- Android Notices now uses the same table, filters and bulk actions as Windows. It opens on all pairs and shows each notice's pair. Bulk actions show progress and a summary of what succeeded or failed.
- Android popups now use the Sync Shark style, and actions no longer appear as blue text links.
- On Android, Home shows health checks in their own card, which you can collapse or expand, instead of the "Health check: action needed" link. Home shows a clear empty state when no pairs are configured.
- Android Activity shows a clear empty state when no entries match.

### Fixed

- Restarting the app no longer forgets an unfinished whole-pair Repair, including one requested by a change to ignore rules or the online-only default. The scan starts again from the beginning.
- Android release builds now include **Export diagnostics** in Settings; previously only test builds had it.
- Android pairs continue syncing when the device renumbers storage without changing the folder. If a folder is temporarily missing, Sync Shark retries and resumes when it returns. If the folder has been replaced, the pair stops and Notices offers **Keep roots** or **Reset roots**.

### Internal

- Desktop's Activity log reading moved into its own component, with no visible change.
- Windows and Android now share how they read the results of bulk notice actions. Fixed a Windows Activity test fixture so its live-update entries do not overlap the sample history.

## [0.4.88] - 2026-12-14

### Added

- Use the `activity` command to read Activity from the command line.

### Changed

- Activity opens with one request to the background app.
- On Windows and Android, scroll through older entries without pressing an Older button. New entries appear at the top while you’re near the newest entries.

### Fixed

- Activity search now continues past each 4 KB block of log data.

## [0.4.87] - 2026-12-14

### Fixed

- Activity opens faster when you have a lot of history. The background app now filters entries by date and sends Desktop only matching entries and run markers, instead of making Desktop read every log.

## [0.4.86] - 2026-12-14

### Fixed

- Returning to Activity from the sidebar no longer reloads the entire history when the filters and pair selection are unchanged.
- Desktop now shows a message such as “Sync Shark did not complete the change.” instead of a status word such as `stale` when no explanation is available.
- Desktop stays connected when Sync Shark responds that the outcome of a request is unknown.

### Internal

- Sync Shark closes the run log if a pair fails to start. Bulk notice actions now use the same command name for routing and message size checks.

## [0.4.85] - 2026-12-14

### Fixed

- Notices, command-line results and confirmation dialogs now show the pair name instead of an internal ID.
- When you reconnect an account, the other enabled pairs still start even if Sync Shark cannot save one pair's startup error or switch it off.

## [0.4.84] - 2026-12-14

### Changed

- Desktop now processes Ignore, Retry and Unhide one page of notices at a time. You can see progress and how many notices are still open for the pair. A final summary shows what succeeded, what failed and why.

### Fixed

- Desktop stays connected while Sync Shark is busy. If the connection drops, the Files tab stays visible but disabled while Desktop reconnects automatically.
- Notices now distinguish a lost connection to Sync Shark from a Dropbox error.
- The installer no longer leaves an old backup folder visible after a later update.

### Removed

- The Failed Saves bar is gone from Notices. You can still open each preserved file's folder or copy its path.

## [0.4.83] - 2026-12-14

### Fixed

- Deleting a folder on the Sync Shark drive in File Explorer now works as on any other drive: the folder and its contents go to Dropbox's deleted files.
- Confirming Keep for a pair whose folders changed now restarts the pair normally instead of starting a Repair.

## [0.4.82] - 2026-12-14

### Changed

- Reconnecting an account now reports that it connected even when one of its pairs fails to start. That pair is switched Off with its problem shown, and the account's other enabled pairs still start.
- The `update --confirm` setup launch confirmation now says "Setup started."

## [0.4.81] - 2026-12-14

### Changed

- After a successful install that makes a new database backup, older update backups are now removed; any that cannot be removed are left in place with a warning. A failed install never removes any.

## [0.4.80] - 2026-12-13

### Added

- Run `update` to preview a newer Windows release and its notes. Run `update --confirm` to download it, verify it and start setup.

### Changed

- Each folder pair remembers its drive type for exclusions and recycling.

### Fixed

- Reconnecting an account restarts syncing for its enabled pairs without restarting the app. Paused pairs stay paused.
- Files fetches each visible thumbnail once per batch and shows the images only after the batch succeeds.
- If an update download fails, the updater removes its own partial file without touching earlier downloads.
- Android: connecting a Dropbox account always opens Dropbox's sign-in page in the browser instead of handing off to the Dropbox app, so a second account can be linked there.
- Android: a file moved and then deleted on the phone is now also deleted in Dropbox.
- On Android, an offline hold shows "Waiting for network".
- In the Android pair editor, the account menu marks the current account.
- Android: the Empty Bin dialog highlights Empty as a destructive action.

### Internal

- Split Host responsibilities into single-purpose classes.
- Added test entry points for the updater, tray clicks, drive installer and folder case exporter.
- Publication now checks the release record for a GREEN review of the exact version and source commit before contacting GitHub.

## [0.4.79] - 2026-12-13

### Added

- `folders create-local` creates one folder on this PC and prints its path. An existing item is never replaced.

### Changed

- A pair shows the green Watching state, and Home shows a green Idle card, only while the pair is running with its watcher attached; a stopped pair now shows Off.
- Confirming an exclusion applies only to the notice and side it was shown for, so a notice that has since changed writes nothing.

### Fixed

- Adding a pair with a bad ignore rule, or an add interrupted by an account change or shutdown, now says in words what happened; nothing is added.
- On Android, a message about a name the device cannot use names Android instead of Windows.
- Setup keeps a file that also holds a named stream when it clears its restart marker.
- Setup frees the space of its temporary payload after a launch fails before the app starts, and keeps that payload while a running app may still read it.
- A slow or offline Dropbox account no longer holds the status refresh.

### Internal

- Most of this release is internal consolidation: the host, CLI, Desktop, DriveMount and release tools now share one owner for each helper, adapter and fixture instead of copies.

## [0.4.78] - 2026-12-13

### Changed

- A pair stopped after its drive was restored stays stopped until you confirm its roots.
- Android Home keeps following new activity as it arrives, through the same reader Activity uses.
- If Windows loses ownership of the online-only folders during a session, Sync Shark holds those changes and retries that session instead of starting a Repair.
- After a successful Dropbox rename, the item uses the ordinary retry time.
- When only the PC's change history is lost, Dropbox continues from its saved position instead of being listed again.

### Fixed

- Every Repair press now ends with a clear success or failure.

### Internal

- Smaller code in the pair store and live output, and shared test setup instead of duplicated test waits.

## [0.4.77] - 2026-12-13

### Added

- On Android, the pair editor offers actions to create and name a folder in either tree and shows feedback on the row it applies to. Creating and renaming a pair use the same steps.
- Android Home groups the pair's status, recent activity and recent changes, and shows the file being scanned.
- Android Activity loads older history page by page and keeps following new activity for each pair.
- Each Repair logs why it started, including the system error code when available.

### Changed

- Activity on Windows and Android reads history the same way, in the order it was written, and keeps your place when new activity arrives.
- Activity day headings are no longer part of the selectable rows.
- Home updates the scanned file once per batch, and activity views are woken less often during large syncs, so Sync Shark uses less CPU.
- Retry now checks just the selected item. Neither Retry nor an unreadable item starts a Repair. An unreadable item keeps its notice until a change is observed.
- If the paired Dropbox folder is gone, Sync Shark stops that pair and shows a notice instead of starting a Repair.
- On Windows, if the saved position is past the end of the same change journal, Sync Shark stops only that pair and reports that the drive was restored.
- Android pair editor: the Folders tab shows both sides as inline trees. Each tree's root names the chosen parent folder, and the separate Phone folder and Dropbox folder rows are gone.
- Android long paths shorten in the middle so both ends stay visible. The pair editor keeps its title visible and shows Save and Discard Changes as icons at the right of its tab row.
- Android Activity filters show each choice as a labelled row that opens a themed menu instead of a drop-down list.
- Android pair menu items carry icons, and Discard Changes in the unsaved-changes prompt is shown as a destructive action.
- Android page, card, section and dialog titles use Title Case.
- Android screens call the local side the phone and its recovery folder the app-private bin.
- The Android message shown when the sync host is unavailable is shorter.

### Fixed

- Starting a new Dropbox sign-in replaces an abandoned sign-in. A late reply no longer replaces the newer result, and adding an account shows the reason if sign-in fails.
- Acting on a notice in the Windows tray refreshes the displayed row. Renaming a pair updates its notices.
- Home keeps counts, recent activity and notices visible while refreshing the same view. A header indicator shows progress. After a partial read failure, live updates continue where possible and the next status update retries the read.
- History opened from Windows File Explorer again shows only the chosen file or folder.
- A completed run replaces its start in Activity without moving unrelated rows.
- A sync turn is planned only after the full list of Dropbox changes has been read, so a rename split across pages is not mistaken for a deletion.
- Files and folders moved or renamed on the PC, including changes of letter case only, keep their sync history and are not treated as new.
- A delete made right after a move is applied after the move.
- A failed lookup stays with the affected item. A later observation that the item is gone clears its unreadable notice.
- Android's close icon in the pair editor is visible in the dark theme.
- Android's Activity filter sheet opens fully, so Clear and Apply filters stay on screen with large text.
- Android Home's change counts stay right-aligned after they update.
- Android's Empty bin action previews the clear, asks for confirmation, reports when the clear cannot be confirmed, and refreshes the size afterward.
- Android checks the previous name when a known file arrives under a new name, even if the removal notification was missed.
- Android Activity keeps waiting if a log it is already following becomes unavailable, instead of immediately reporting that history could not be read.
- Android Health keeps its rows in place while refreshing.
- Android test builds write the diagnostics archive to the app's cache folder and remove it if you leave before the share sheet opens.
- Android keeps a failed setup save on screen instead of opening the next screen.
- Android reports service and settings failures and refreshes a pause switch that failed to change.
- Android folder browser stays open and shows why a folder chosen with the system picker cannot be used.
- The Android system picker keeps its request when the screen is recreated.

### Internal

- Faster local database work for folder moves and notice lookups.
- Signed Android builds require reviewed emulator screenshots.
- Android test runs wait for visible app state instead of fixed delays, and reuse shared test setup, so the checks are less likely to fail spuriously.

## [0.4.76] - 2026-12-12

### Added

- Emptying the private bin can be previewed and confirmed from the app and the command line, on platforms that can confirm it.

### Changed

- Resume restarts only pairs you paused. Resume All leaves disconnected pairs stopped.
- A paused Dropbox account no longer holds up other accounts, and a Dropbox rate limit only slows the account that hit it.
- Files already known to match are not downloaded again to compare them.
- PDF previews on the Files page render with less memory.
- Highlighted controls stay legible, and buttons for destructive actions keep their colors on hover.

### Fixed

- The Files page shows preview failures, lets you retry thumbnails and videos, and clears errors once a thumbnail recovers.
- Cancelling stops any remaining retries.
- File Explorer reports the original error when a command fails, and handles paths consistently between launches.
- If File Explorer cleanup fails during uninstall, the uninstall entry is kept so you can try again.
- Updates keep their time limit while downloading.
- Setup reports drive support setup failures without showing internal package paths.
- Removing a pair no longer clears the status page.

### Internal

- Release and CI checks were tightened.

## [0.4.75] - 2026-12-12

### Changed

- Desktop headings and confirmation buttons use more consistent capitalization.
- Settings > Account Drives shows progress while turning a drive on or off. For the selected account, only the action that applies to its current settings is available.
- Windows File Explorer shows the drive title you set in Settings.
- On Home, All pairs now appears first in the list, matching Activity. Home still opens with an individual pair selected.

### Fixed

- In the pair editor and Dropbox folder browser, newly created folders scroll into view and are ready to name.
- Folder listings on Dropbox drives refresh when files or folders change. Browsing can continue if the last item shown is deleted.
- Home updates sync activity and the current sync phase without requesting the pair list again in most cases.
- Home shows a clear message if it can't refresh live activity. Screen readers can announce activity changes again when you return to Home.
- After the setup script exits, Setup frees the space used by the contents of its unchanged temporary files without deleting the files themselves.

### Internal

- The release privacy check verifies MSIX block hashes against the packaged files before treating a match as harmless.
- Release publishing scans nested archives without keeping extra copies of them in memory.

## [0.4.74] - 2026-12-11

### Changed

- To install this Windows update from Sync Shark, go to Settings > About, select Check for updates, then choose Update now.

### Fixed

- Home and the system tray now show sync activity changes without reloading every pair's full status when only the current activity changes.

## [0.4.73] - 2026-12-11

### Changed

- Enabling an account drive now sets up drive support automatically. Windows may ask for administrator approval the first time.
- Home shows sync progress as operations change, including a live retry countdown. Choose All pairs to see activity, counts and notices for every pair in the current account view.
- Large folder trees in the pair editor draw only the rows needed on screen, and you can scroll inside each tree.

### Fixed

- Settings > Account drives: the Connected account list now shows account names when available.
- Home keeps Recent Activity visible when a taller row arrives and retains available change counts during refresh.
- Home and Notices keep your selected pair when the list refreshes. Opening a folder pair from a tray notice goes to that notice's pair, even with a search active.
- Unrelated disk activity no longer appears as work on a sync pair. On Home, screen readers can announce sync operation changes.
- New folder now works at the Dropbox root, and the new folder appears in the tree ready to name.
- The folder filter's search box no longer cuts off the text you type.

### Removed

- Settings > Account drives: the install button and the copyright credit line are gone; Enable, Disable and Refresh remain.
- The `drives install` command has been removed. Use `drives enable` to set up drive support and enable the drive in one step.

## [0.4.72] - 2026-12-11

### Added

- In the pair editor, you can filter folders already listed on this computer and create and name a new folder on either side of the pair.
- You can connect another account directly from the account switcher.

### Changed

- Android pair editor: the phone and Dropbox folder trees are labelled "This phone" and "Dropbox", each with its own icon and an expand button that opens the full-page explorer; the folder rows no longer open it.
- Android Activity: more space between the tick and the time and size; the filter icon is visible in both states; more space between the title mark and the title.

### Fixed

- The pair editor now shows the same inherited folder state that the sync engine will apply.
- Home, Runs and Settings show a consistent indicator while loading.

### Internal

- The external-link and Dropbox glyph geometry, including the Dropbox viewport, has one home in the shared glyph catalog, read by Desktop and Android.

## [0.4.71] - 2026-12-11

### Fixed

- Publishing a release no longer fails on the public release commit's empty tree.

## [0.4.70] - 2026-12-11

### Changed

- The Dropbox folder pop-up shows the same tree as the pair editor in a focused window. Save applies its ticks to the editor, Cancel restores the ticks from when it opened, and Search and New folder work in that tree. Enter no longer discards ticks.
- Both clients start the Dropbox folder browser at the account root.
- Picking a parent folder keeps the choices already made inside it.
- Android pair folders show the proposed sync result beside a separate tick box. Both folder browsers use breadcrumbs and inline search; accounts connect in Settings.
- Android: Home opens on all pairs, with change totals that open Activity. Pair cards put commands in a menu, and Settings includes health checks, permission fixes and repair. Wi-Fi-only holds now identify the reason.
- Android Activity separates the action, pair, size and time, moves search into Filters, and offers path copying from the row menu. Notices use the same compact row layout.

### Added

- Account drives run in the separate GPLv3 SyncShark.DriveMount process. Failed saves stay on disk and can be located from Notices after a restart. Windows rejects sync roots overlapping drive-image storage.
- Settings and `drives install` use the same verified WinFsp installer.

### Fixed

- Online-only releases run in parallel in the transfer pool instead of one at a time.
- Updating closes the running Explorer menu extension first, so a held menu file no longer fails the install.
- The current Dropbox account is read through one shared call.

## [0.4.69] - 2026-12-10

### Changed

- Search sits on one line above the filter drop-downs.
- Actions no longer show a success footer; failures appear on the page's error line.
- Lists show a fin loader while they load, and the page loader is shared during updates.
- Adding or editing a pair shows the full folder tree on both sides: ticks choose the synced folders, and the synced folders and the account can be changed after the pair is created.
- Opening an ignored notice jumps to it through the notice index instead of scanning the list.
- Android: swiping between Home, Pairs, Activity and Settings now drags the neighbouring page into view, and each page keeps its own place; a page loads its data only when it comes into view and stops when you leave it.
- Android: switching tabs hides the keyboard, releases the old page's focus and clears its status message.
- Android: one header layout, two button styles (text and icon-only with a long-press label), one list-row layout with a vertical three-dot menu, and lists that update in place without jumping.

### Added

- A broken-sync icon marks pairs whose sync is broken.
- File, status and brand icons are shared with the Android app.
- Check for a Windows update from Settings → About. Updates start only when you choose them.
- Before replacing an installed version, setup saves a verified copy of the stopped engine database and its SQLite companion files under the product’s local `backups` folder. These backups are retained.

### Fixed

- Activity shows files brought back by “Always keep on this device” as “Kept on this PC”, with a matching operation filter.

## [0.4.68] - 2026-12-10

### Added

- Repair on a pair that has stopped now starts it (respecting pause, Wi-Fi-only and folder checks) and reports done only when the requested full re-check finishes.
- The account list reports whether each sign-in was verified, failed, or could not be checked.
- Each pair reports whether its folder watcher is attached.

### Internal

- Split two large Host files to stay under the size limit; no behaviour change.

## [0.4.67] - 2026-12-10

### Fixed

- Run history no longer marks a successful local-only Repair as failed. A Repair that did not need a Dropbox listing now counts as complete when its local side finished; a required side that did not finish still shows as failed.
- A pair held by the Android Wi-Fi-only rule now shows Waiting with its reason instead of Watching. Paused and error states still take priority.

## [0.4.66] - 2026-12-10

### Added

- Android keeps account commands available when sync is Wi-Fi-only, explains its quiet notification on first run, and lets you revisit notification and battery settings.
- Android pair editing labels first-sync choices and previews creation details. Exclusions can be staged from either folder tree; changing a Dropbox root is a separate action before the first sync completes.
- Android folder pickers can create folders in place. Phone folders can also be selected with the system picker, and Dropbox root selection can navigate to any account ancestor.
- Android opens on Home with pair status, sync controls, change counts and notices. Swipe between destinations or pair editor tabs.
- Android Activity has an always-visible search, and files, folders and pairs offer Show history.
- Android test builds can export diagnostics (pair logs and a consistent copy of the sync database, never credentials) through the share sheet.

### Fixed

- `notices exclude --keep pc` is refused by the CLI before it reaches the background app.
- A pair run held while sync is not allowed keeps any requested Repair for when it resumes.

### Internal

- `tests/live/android/` drives live Android acceptance from a computer: phone changes through adb, Dropbox changes through the desktop client folder, across foreground, background, swiped-away, screen-off, reboot and force-stop states, reusing the live case IDs.

## [0.4.65] - 2026-12-10

### Added

- Create a Dropbox folder from the Desktop folder picker or `folders create` in the CLI. An existing name is reported rather than renamed or replaced.
- Separate x64 and ARM64 setups, `SyncShark-Setup-vX.Y.Z-x64.exe` and `SyncShark-Setup-vX.Y.Z-arm64.exe`; a setup run on the other kind of PC names the one to download.

### Changed

- When another setup is already running, setup offers Retry or Cancel instead of waiting a fixed time.

### Fixed

- Android watches the destination folder before moving a synced directory into it, avoiding an unnecessary local rescan when the destination was just created.

## [0.4.64] - 2026-12-10

### Added

- Native Windows ARM64 builds of the host, CLI, Desktop and Explorer add-in alongside x64.
- CLI commands for the remaining client-only actions: `notices rename` renames a names notice's item in Dropbox, `pairs fix-names` sets a pair's automatic rename choice, and `settings fix-names` sets the app-wide one. The host keeps every user setting in one versioned settings file beside its database (`settings.json`): the app-wide settings and each pair's definition (name, folders, account, new-files choice, fix-names choice, Explorer icon, ignore rules, folder states and pause). The database keeps only sync state. The first start after the upgrade copies each pair's definition out of the database into the file; the database keeps that copy, unchanged, and a missing file is made again from it. If a settings write fails, committed changes stay in use and the host retries the file on its next tick. A file from a newer version, or one that cannot be read or is not of the expected shape, stops the start with a message naming it, also before the first pair exists. `notices rename-all` previews and, with `--confirm`, renames a whole group of names notices, with `--swap` for character swap; `notices exclude` acts on the notice's stored path and reason. The Desktop's saved fix-names choice is carried into the host once. `pause --for half-hour|tomorrow` pauses with an automatic resume, as the Desktop and Android menus do.
- `retry-all`, `ignore-all` and `notices restore-all` act on every listed notice that offers the action, matching `--search`; they preview by default and act with `--confirm`.
- `notices rename --swap <replacement> [--character <character>]` swaps one notice's refused characters with your own text, and `notices keep-dropbox-all` previews and, with `--confirm`, keeps a whole group of names notices only in Dropbox.

### Fixed

- CLI notice actions say why an item was not changed in words, not with a protocol word.
- A failed save of the app settings keeps the setting as it was, so the reply matches what is stored.
- Taking over the Desktop's saved fix-names choice as On makes the waiting names notices due, as turning the setting on does.
- A `--character` that is not a part Windows refuses is refused instead of selecting every names notice.

## [0.4.63] - 2026-12-09

### Added

- A separate CI job runs Android storage and sync checks on an emulator.
- The native Android app project builds an APK from the shared .NET libraries in a dedicated CI job.
- Android folder access: an in-app folder picker with All files access on internal shared storage, independent nested pairs, a local inventory walk and change observation that rescans after any lost notice.
- Android sign-in: Dropbox sign-in returns to the app, and the refresh token is kept encrypted with Android Keystore in no-backup storage. A release signed with the release keystore requires the Dropbox app key.
- Android background sync: a foreground sync service that survives swipe-away, first-run battery setup with the manual switches some phones need, and a mobile-data option that is on by default.
- .NET 10 clients can reference the shared sync contracts, Dropbox provider and client API without the Windows host.
- .NET 10 clients can supply the local files the shared engine changes: reviewed reads with an end check, conditional effects, the bin, download stages and the disk-full outcome. Windows keeps its existing implementation.
- .NET 10 apps can run the shared host and call its API in their own process, with their own local files and change observer. Where no change journal exists, each pair start walks the local folder and continues the saved Dropbox cursor without a full listing, and the stage sweep is left to the platform's local files.
- Folders can be Synced, Only in Dropbox, Only on this PC, or Not synced. Choosing one side removes the other side's copy, recoverably: PC files go to the Recycle Bin and Dropbox files stay in Dropbox deleted files. A removal cut short is finished at the next start, but only for items that still match what was saved.
- Sync again works like a first sync of that folder. A Not synced folder uses the chosen who-wins rule and one of Keep everything, Respect deletes or Match exactly. A folder kept on one side copies that side into the empty places and keeps both copies where they differ.
- Adding a pair and starting it over can choose Keep everything, Respect deletes or Match exactly. Newest wins with Match exactly is refused.
- When something appears on the emptied side of a one-side folder, Sync Shark leaves it alone and shows a notice.

- Activity and tray history can be filtered by operation and file type. Files without a default Windows app use a themed icon for their file type.

- Windows setup includes Desktop and its runtime. The Start menu opens Desktop, and setup adds the CLI to the user PATH for new terminals.
- Desktop and the CLI now use the same versioned host API. The host no longer accepts command-line arguments over the pipe. Live commands can be cancelled without replay; permanent PC-file deletions require explicit confirmation.

- Offline Desktop workspace for pairs, notices and run history.

### Changed

- Notices are one flat list, one row per notice. The filter box is laid out like the Activity one: Pair and Show (current or ignored notices) at the top, then one click option per reason with a short label and its count, and, for invalid names with more than one character, one per character. Actions on the whole filtered set sit in the title row: with no filter only those every shown notice offers, and a chosen reason or character adds its own. Swap character with no character chosen replaces every character Windows cannot use with the one chosen. The rename and swap box is small and opens at once; its preview fills it. Search narrows the whole filtered set by path: the list, the counts, the actions on the set and their previews. A name with several characters Windows cannot use is counted under each of them.
- The host counts each reason and the Desktop shows one page of notices at a time; "Next page" shows the following page. Retry, Ignore and Unhide on the filtered set act on all of it, one row at a time, and show how many are done. Each reason offers only the actions that can help it: Retry is no longer offered where the notice waits for the item to change.
- A notice action from the Desktop applies only while the row still has the notice it was listed with, so a row that changed meanwhile is left alone.
- An action on the filtered set releases the shown page while it works, a newer search cancels the read it replaces, and a successful page read clears an earlier read failure. New request fields are left out when unset, so an older host still accepts the requests.
- The tray's notice row for a pair opens the Notices page for that pair instead of the pair's settings.
- The notices of one reason can be excluded, kept in Dropbox only or kept not synced in one step, with one preview and one confirm. Rows that changed since the preview, and items that are also on this PC for Keep in Dropbox only, are left alone and counted. A set too large for one step asks to select fewer. Which of these actions a notice offers now comes from Sync Shark itself. A single notice's Exclude, Sync again and Keep not synced are previewed and checked the same way, so a notice that cleared while its box was open changes nothing.
- A pair has one switch that stops it: Pause. The pair card's switch pauses and resumes the pair like Home, the tray and the pair menu, and shows a tooltip instead of a "Live Sync" label. A pair that was switched off becomes paused; `pairs enable` and `pairs disable` are replaced by `pause` and `resume --pair`.
- A saved pair can move to a folder in another account until it has ever completed its first sync (Desktop account picker, then the Dropbox folder and Save; `pairs account --path`). The move starts the pair afresh with the shown first-sync choices and keeps no record of the old folder; Start over does not unlock the account. A Save is either the move or other edits: the account picker waits while other changes are unsaved, and other edits wait while a move is staged; choosing the same account and folder again is no move.
- The pair editor shows the account as the compact account picker beside the Dropbox folder, and the first-sync choices as rows in the pair's Settings tab.
- Dropbox sign-in can use platform-provided protected storage and authorization, including token exchange. Windows still uses Credential Manager and the registered loopback return.
- Exclusion rules no longer have a side. Each folder has one state, so the same folder can no longer be stored twice. Existing rules become Not synced when the store is upgraded, and their saved sync records are cleared so that nothing stale can delete a file.
- The CLI uses `pairs exclude --keep both|pc|dropbox` and `pairs include --differs ... --one-side ...` instead of `--side`. `pairs add` and `pairs root` take `--one-side`.
- One Save sends every changed folder in one call, and a preview reports what will happen and how many files are affected.
- Files sorts by Name, Modified or Size from the headers. The cloud button returns to All accounts, where provider and space are shown. Add account opens the provider list.
- Home shows the current sync or Repair step, including available counts, paths and retry reasons.
- Pairs lists folders before files in Explorer order, shows loading feedback and opens separate PC and Dropbox folder browsers. Storage actions apply to the chosen item.
- Each pair now has its own Settings tab with a single Explorer icon choice and inline errors. Desktop and the host have separate Windows startup entries.
- The Exclusions tab loads in the background and lists each folder once, without modifying stored rules.
- A second click on the tray icon dismisses the open flyout instead of reopening it.
- Closing the flyout window no longer leaves Desktop trying to reopen a closed window.
- Double-click the tray icon to open Desktop. The flyout now scrolls below its header, and the tooltip shows Home's activity wording. Desktop and the tray show an indeterminate loading bar during setup.

- Sync Shark now targets .NET 10. The Windows x64 host, CLI and Desktop each bundle their runtime; no separate runtime installation is required.

- Activity rows show the recorded action and its destination without repeating the containing folder or exposing the path in a tooltip.

- Desktop keeps the expanded pair during status refreshes, shows loading and empty list states, and uses the configured fin icons for run and Home status. The tray title and icon stay together and match the main window’s brand.
- Search and Clear are in each page’s filter popup. Status is on the title tooltip, with retry actions in the page. Activity times show their exact timestamp on hover instead of a separate display mode.

- Desktop and the tray show when an update is installing instead of offering to start the host. They reconnect after setup finishes.
- Upgrades close Desktop and the host, replace the program in the same app folder, and migrate existing startup entries. A successful retry restarts a host stopped by the failed upgrade.

### Fixed

- Renaming another pair from its card no longer drops a name typed for the open pair; Save still renames the open pair.
- A reset to a fresh first sync that the host does not accept keeps the first-sync choices made in the pair editor, as a move to another account already did.
- A failed change to a pair's "new Dropbox files online only" choice is shown under that choice, as for the pair's other settings. The pair's Settings tab uses the same rows as the app Settings page.
- Desktop: Home, the tray and the pair card offer the same pause durations from one list and send a pause the same way; the pair card switch pauses its own pair without asking about unsaved edits on another pair.
- Desktop: Sync all now in the tray repairs only the pairs the chosen account shows, like the Folder Pairs page; opening a pair from Home, Activity or the tray uses one route: it asks about unsaved edits once, opens Explorer's Show history straight on the requested file (no full Activity read first), and shows a failed Save instead of silently not opening; the tray's Sync all label follows a renamed account.
- Desktop: the tray names the last full Repair as Home does, including a failed one (it said "No Repair yet"), and words a disk-full pair as Home does.
- A rename back to the name the PC copy still has (after a Dropbox rename to a name Windows cannot use) is no longer reported as a clash while that PC copy is the one last synced with the Dropbox item; a replaced PC file or a name taken in Dropbox still clashes.
- The rename and swap preview of 1,317 names took about 45 seconds because each lookup opened its own database connection; it now uses one connection and takes about half a second.
- Refusals the host replies carry a display-safe text key beside the diagnostic reason, so an app no longer shows framework text such as a resource key. Adding a pair with an empty name is refused with "Give the pair a name.", and an unexpected failure with a plain sentence.
- Android pages fit below the system bars. Add pair explains missing fields before confirmation, and failed requests no longer show technical error keys.

- Desktop no longer stops responding on Home with many open notices: the Home notices card shows only the rows that fit and scrolls, and Recent activity is no longer rebuilt for log lines that change none of its rows.
- Switching account in the header asks about unsaved pair edits first, and Cancel keeps the current account.
- Changing the filter while a Retry, Ignore or Restore of the filtered set runs no longer stops it part-way.
- Home and the Activity filter count only completed uploads, downloads, deletions and moves; failed ones stay on Notices.
- Tray pair rows use the same state as the tray icon and Home, so a pair waiting for Dropbox shows Sync waiting instead of Working.
- A full disk shows as needs attention, with its disk-space wording, instead of as a Dropbox slowdown.
- An incompatible service with no reason still explains the version mismatch.
- The Files page keeps its rows and shows the error when watching a folder fails, and lists the folder again when Dropbox resets the folder cursor, whether on the wait for changes or while reading them.
- The automatic Dropbox rename setting is saved first and sent to the service by one sender, so Settings and the service no longer disagree. If the service refuses it, the setting row shows why.
- Shift-click in the Files grid extends from the clicked file after sorting or refresh, not from a stale position.
- A second launch no longer waits forever on a first Sync Shark window that stopped answering.
- Adding a pair, or connecting an account while adding one, shows why the account list could not be read, instead of offering fewer accounts with no reason.
- Saving a folder as Not synced on a busy PC keeps its clean records: the caught-up check waits for the PC reader to pass the journal end as it stood when the check began, instead of needing the reader at the moving end.
- An item renamed in Dropbox to a name Windows cannot use keeps its old name on the PC, and the notice names the new Dropbox name. The refused PC rename no longer runs again every turn. Once the name is fixed in Dropbox, the PC rename completes, for folders as well as files.
- Setting an item to Not synced, or keeping it on one side, clears its old failure notice, including one from a transfer that started before the change and failed after it.
- A new pair is created with the ignore rules entered before Save, so its first run never syncs files they exclude.
- Saving a new pair from the toolbar and from the leave-card prompt creates it once, and Discard waits for the save.
- A saved pair's Explorer icon setting can be changed again.
- Before Save, a new pair's Dropbox tree lists files as well as folders, and Add picks a connected account.
- Renaming a pair from its card header no longer opens its editor, and a new pair keeps its folder trees and stays listed while a search is active.
- A folder removal finished at the next start no longer counts an item it could not read, or a missing PC folder root, as already removed; the item stays and the removal reports it.
- Sync Shark moves its own unfinished download files left by a crash to the Recycle Bin when a pair starts.
- Text fields now use the Desktop theme for the Cut, Copy, Paste and Select all menu.
- An Explorer menu click made while Desktop is still answering an earlier one now reaches Desktop. Once a click has connected to Desktop it waits for the answer instead of failing with an error message on a busy PC.

- The Explorer menu shows the app icon. Show history displays the selected path and filters unrelated entries before sending them to Desktop. Expanded pairs keep their place during status updates and scroll over either folder tree.
- The tray and Home use the same live status colours and optional badges. Home keeps the active filename during overlapping transfers, and its Recent Activity filter stays beside the title.

- Activity shows each run log page as it arrives, keeps earlier pages if a later read fails, and shows start times for AutoSync and Repair.
- Repair pauses and retries when its inventory staging runs out of disk space. The CLI shows an incomplete Repair as interrupted.
- Hosts started by Desktop inherit the same proxy settings as terminal launches. Starting the host no longer keeps the installer or terminal working folder in use.
- Ignore rules now match canonically equivalent Unicode names, and a malformed leaf name cannot bypass an ignored parent folder.
- Replacing a local folder with a file no longer leaves stale entries for its former children.
- Repair now recovers local changes when the journal reader cannot replay a known interval. A failed wait for new changes still retries without starting Repair.
- Desktop checks host status after explicit Start, preserves pair drafts across tray actions, remembers connected account IDs, and shows current-run activity separately from command results. Open on Dropbox opens the copied folder link in the default browser.
- Activity, Home and the tray identify fixture-only history.
- Check again stays available when startup is refused.
- Tray Pause/Resume reads back the fixture state before offering the next action.
- At narrow window widths, the Activity header keeps the pair selector usable.
- Commands contain failures; run details read retained history from the beginning and merge late rows without duplicates. A failed read keeps observed rows visible. Retry restores the selected history. Tray activity inserts new rows without replacing existing ones.

### Removed

- Removed Group by and the group rows on the Notices page; their counts are in the filter box.
- Removed the tray account selector.
- Removed the unused Folder Pairs screen and typed Repair tracking from the offline Desktop workspace.

### Internal

- The spec ratchet also covers the Installer and Explorer menu sources, starting from the debt measured in the pinned release; the Explorer menu tests now live in the Desktop test project. The ratchet reports edits to the current literal producer, and structure-debt sections may name a file under any measured source root; the public snapshot keeps each section's heading and receipt through the same parser. CI again runs the lane-selection and mandatory-outcome fixtures, and pre-review reads the public verdict ledger. The personal-data check also reads every indexed file name, documentation included, with the export's matcher, and now needs PowerShell 7.
- The spec ratchet covers the Desktop app's sources, starting from the debt measured in the pinned release. CI fails when the solution test run executes no Desktop tests. The Desktop text fence allows each non-UI word only in the type that uses it, and Desktop may depend on Core only through its contracts. Several Desktop tests now assert the reads and rows they claim to check.
- The Android app project is part of the locked solution build, CI runs every test project in the solution, and the spec ratchet covers Android sources from zero debt. A restore that writes a lock file now fails the build.
- The shared convergence cases (scenarios and expected end states) live in a `net10.0` test assembly that other platforms' test projects can reference. The Windows checks run the same cases unchanged.
- Home status presentation (pair status classification, state words, glyph keys, the Home activity card, pause choices and the wording table) moved unchanged from Desktop into the `net10.0` client API under `SyncShark.Host.Presentation`, so Android can render it instead of copying it. Desktop links the same files. The activity card takes the client's word for its local side, and a pair waiting for disk space gets its wording from the same place as the other state words.
- Which pair rows show the Home activity card (not paused, failed or waiting for disk space) and each status's colour tone moved from Desktop into `SyncShark.Host.Presentation`, so Android uses the same rule instead of copying it. The activity card's local-scan count also takes the client's device word; Desktop's text and colours are unchanged.
- The pair editor's draft rules (new-pair defaults, account and Dropbox-folder moves, required fields, staged folder outcomes, Save order and ignore-rule changes), the folder-change preview check and wording, the first-sync choices and the Dropbox folder picker's scope, result order and account names moved unchanged from Desktop into `SyncShark.Host.Presentation`, so Android can use them instead of copying them. Each client passes its own words for its side and its bin; Desktop's text is unchanged.
- The Notices and Activity rules moved unchanged from Desktop into `SyncShark.Host.Presentation`, so Android can use them instead of copying them: which actions a notice row or the filtered set offers (with the action words the host also uses), the filter's reason and character choices and the requests they make, the checked Save preview and its result, the rename and swap checks, and the activity line order, run start and end projection, filter meaning and line wording. Each client passes its own word for its side; Desktop's text is unchanged.
- The convergence driver, the fake Dropbox and the fake clock moved into that shared test assembly. A platform runs the cases by supplying a small device fixture (its local files, change observer, user changes, snapshots and bin); rows that need Windows are tagged so other platforms skip them by name. The Windows checks run through the same driver unchanged.
- The engine logs a Relist stage line when a synced folder move or a lost effect restarts the session to refresh what lies beneath. The shared convergence driver uses it so, on a platform whose every session start walks the PC, the one walk after that refresh is not counted as a Repair unless it also lists Dropbox; any other walk still fails the row. The driver also reads a logged notice's reason without its escaped path, and accepts the kept-folder notice on a folder whose last step deleted it but the end tree keeps, not on a recreated one. When an end tree is wrong, the driver prints the expected and actual content IDs and, for that path on the device and in each pair's Dropbox and store, the digests, revision, cursor, dirty state and last recorded outcome.

## [0.4.62] - 2026-12-09

### Changed
- Host unavailable shows a grey status mark.

### Internal
- Desktop's Home status, pair editor, folder browser, Notices and Activity presentation logic is shared with the Android app. The shared test project is a library and the case exporter has its own project. Readable host refusals and the stage-sweep fix from 0.4.61 are included (0.4.61 was not deployed).

## [0.4.61] - 2026-12-09

### Changed
- Notices is one flat list with no grouping. The filter box matches Activity: reasons with short labels and counts, and a list of the invalid characters when there is more than one. Bulk actions sit in the title row and follow the filter; Search narrows them too. Rename and Swap open in a small box at once, and Swap on mixed characters uses one replacement for all.

### Fixed
- Renaming back to the name the PC copy still has is no longer reported as a clash with itself, and the rename preview of over a thousand names takes about half a second instead of about 45.
- Apps show a readable reason when the host refuses a request, never raw framework text; an empty pair name says so.
- A device with no room to keep a leftover download stage leaves it in place instead of failing to start.

### Internal
- Windows and Android run one shared convergence test driver.

## [0.4.60] - 2026-12-09

### Fixed
- Choosing Newest wins with Match exactly shows the reason straight away while the first-sync choices are made, instead of a wrong description of what will happen.

### Internal
- The engine owns the download-stage sweep (the device only answers whether a stage may be moved), the appeared-copy check and the shared database open, so other platforms reuse them. The quality check now compares against 0.4.59 and covers the Desktop again.

## [0.4.59] - 2026-12-09

### Fixed
- Saving a folder as Not synced keeps its clean records on a busy PC: the check waits only for the change journal position at the moment of Save, and gives up at once if the journal cannot be read.
- If Sync Shark stops at the wrong moment while Sync again replaces a PC file with Dropbox's version, the next start downloads Dropbox's copy again instead of deleting it from Dropbox.
- Stop always wins over a scan failure the session would have retried.
- Desktop: switching account asks about unsaved pair edits; whole-group notice actions finish even if grouping changes; failed transfers no longer count as completed changes; the Files page refreshes after any Dropbox reset; shift-click selection works after sorting; a second launch no longer waits forever; a full disk shows as needs attention; a thumbnail that cannot be decoded no longer blanks its batch.
- Setup removes only the old program files it can prove it installed and keeps anything else; cleanup problems never stop the new version starting; uninstall removes Sync Shark's own startup entry.

### Removed
- The unused Simple/Detailed activity setting and other dead Desktop code.

### Internal
- Desktop clean-up (shared names from the engine, fewer duplicates, smaller classes), missing tests, Desktop tests open no windows on screen, and a JSON exporter of the shared test cases and engine vectors.

## [0.4.58] - 2026-12-09

### Fixed
- Desktop no longer stops responding on Home with many open notices: the Home notices card shows only the rows that fit and scrolls, and Recent activity is no longer rebuilt for log lines that change none of its rows.

## [0.4.57] - 2026-12-09

- Notices show one row per notice by default; grouping (by reason or by character) is chosen in the Notices filter. The tray and Home show real notices again, with Retry and Ignore in the tray and every action on the Notices page. The list loads a page at a time.
- Names Windows cannot use: Rename and Swap character (default `_`) with a preview first, clash handling, and Group by Character.
- Optional automatic fixing of such names, set in Settings and overridable per pair (As in Settings / On / Off).

## [0.4.56] - 2026-12-08

- Downloads into folders that already exist run several at a time instead of one at a time, so large sets of changes arrive much sooner. A full disk stops new downloads; Keep stays one at a time.
- Add pair and Edit pair are one editor: Add opens a new pair card, the name is edited in the card header, and first-sync choices are in the pair's Settings tab. Each pair has one Pause/Resume switch.
- Moving a pair to another account or Dropbox folder is refused once its first sync has completed, does nothing when the destination is unchanged, and starts the pair afresh otherwise.
- Notices page through large groups, and Exclude, Keep in Dropbox only, Sync again and Keep not synced work per notice and per group with a preview first.
- A Dropbox rename to a name Windows cannot use stays a paired rename with a notice on the new name.
- A second Explorer menu click while Desktop is busy is no longer lost.

## [0.4.55] - 2026-12-08

- The Save box starts from what the two folder trees show, including for subfolders inside a folder that is not synced, and says exactly what will happen: which copy is removed and how many files, or which side is copied. Choosing Synced shows the two first-sync choices.
- The Save box has more room and compact choice lists.
- Adding a pair and editing a pair use the same form, with the PC folder picker and the Dropbox folder browser. The account is chosen when the pair is added.
- The Notices page stays responsive with thousands of notices: notices with the same reason in the same folder are grouped into one row with Retry all and Ignore all, and Home and the tray show counts only.

## [0.4.54] - 2026-12-08

- Each folder can be Synced, Only in Dropbox, Only on this PC, or Not synced, chosen in the Exclusions tab and applied with one Save. Removing one side's copy is recoverable: PC files go to the Recycle Bin and Dropbox files stay in Dropbox deleted files.
- Syncing a folder again works like a first sync of that folder, using the chosen who-wins rule and Keep everything, Respect deletes or Match exactly.
- The Exclusions tab shows one row per folder, and the folder trees show the broken-sync icon as soon as a Save finishes, without closing open folders.
- Existing exclusions become Not synced when the store is upgraded.
- The shared sync code also builds for other platforms, and Dropbox sign-in is handled by each platform. Windows sign-in is unchanged.

## [0.4.53] - 2026-12-08

- Each pair has a Settings tab with its Explorer icon choice; the choice is no longer in the app Settings page.
- The Exclusions tab shows each exclusion once and loads without freezing the page.
- Clicking the tray icon while the tray is open closes it, and the tray reopens reliably after it closes.
- Text boxes use the Sync Shark Cut, Copy, Paste and Select all menu.
- Unfinished download files left by a crash are moved to the Recycle Bin when a pair starts or is removed.

## [0.4.52] - 2026-12-08

- Home says exactly what Sync Shark is doing at every step, with counts, the current item, progress and retry times, instead of a bare "Applying changes".
- Working is shown in one soft yellow everywhere: Home, the tray and the taskbar icon.
- The tray header reads Filter, Notices, Pause, then Account and Open Sync Shark, with "by Massdex" under the title. Its lists scroll smoothly and stay fast with many notices. Double-click the tray icon to open Sync Shark.
- Files sorts from its column headers, All accounts shows provider and space, the cloud returns to All accounts, and Add account opens a provider list.
- Pairs lists folders first in Explorer order, shows loading feedback, and opens a Dropbox folder browser or the Windows folder picker. Storage actions sit in one row.
- Start with Windows works again for Desktop, and Settings errors appear beside the setting that failed.
- The update screen uses the Sync Shark loading animation.

## [0.4.51] - 2026-12-08

- Sync Shark now runs on .NET 10 (.NET 8 support ended in November 2026). The sync service, command-line tool and Desktop each carry their own .NET, so nothing needs installing on the PC.

## [0.4.50] - 2026-12-07

- Every control now uses the Sync Shark theme in light and dark, and the build rejects any page or pop-up that falls back to the default Windows look.
- The tray right-click menu uses the themed Sync Shark menu; unavailable items are dimmed and show why on hover, and names with underscores display correctly.
- The Notices "Show ignored notices" checkbox follows the theme.

## [0.4.49] - 2026-12-07

- "Can't reach Sync Shark" now shows red with the attention mark, like other states that need you; off, paused, starting and updating stay grey.

## [0.4.48] - 2026-12-07

- Files page follows the light and dark theme, has an Explorer-style path bar with folded parents, sorting inside the filter, and themed menus with icons.
- Activity: new Operation and File type filters; rows say what happened and where it was synced ("Uploaded to Dropbox", "Deletion synced to PC (in Recycle Bin)", "Rename synced to Dropbox"); the folder path left the row and the pair name stays; downloads, deletes, renames, moves and new folders appear the moment each finishes (batching unchanged).
- File types without a Windows app get Sync Shark's own type icon instead of the blank default.
- Status colours: green synced, light yellow working, deep orange waiting on Dropbox (clock badge), red needs you, grey paused or off. The tray icon now changes live, and the Colour / Symbols / Colour and symbols setting applies to every status mark.
- Home names the current operation and file instead of just "Applying changes"; the Recent Activity filter sits on the title line.
- Explorer right-click menu shows the Sync Shark icon; Show history on a folder no longer hangs and shows the chosen item in the filter.
- Pairs page: the mouse wheel scrolls over the folder trees and an open pair stays open while its status updates.

## [0.4.47] - 2026-12-07

- New Files page: browse any connected Dropbox account inside Desktop with folder path, back and forward, list and grid views, sorting, selection, search, thumbnails, live folder updates and Open online.
- The Explorer right-click menu now loads: it ships as a regular Windows package with its handler and a small launcher inside the protected app folder.
- Home shows what Sync Shark is doing right now: the current step, file, read and write sides, upload progress and waits.
- Activity no longer freezes: the list updates in place and only draws the rows on screen. Rows say what happened and in which direction, show the containing folder (full path on hover) and a Size column.
- The expanded pair scrolls, page header buttons are back at the top right, the tray title matches the main window, and Desktop shows when an update is installing instead of offering to start Sync Shark.

## [0.4.46] - 2026-12-07

- An expanded pair on the Pairs page stays open while you work in it.
- Sync Shark status icons (following the Settings icon style) on Activity runs and the Home status card; the tray header shows the Sync Shark icon again and its title no longer wraps.
- Pages show a loading state while rows load and a short message when a list is empty.
- Headers: no separate status icon (page status is the title's tooltip); search sits in the filter pop-over, which gains Clear.
- Home status card shows notices only when there are some; the Detailed rows toggle is gone (hover the time for the exact time).

## [0.4.45] - 2026-12-07

- Pairs cards show the account with the other pair details instead of on its own line.
- Pausing from Pairs and from Home uses the same pause durations.
- Removed unused text and styles; CI now fails if a Desktop text entry has no use.
- Internal: Dropbox account fields read from their one definition; folder listing is required of every reader.

## [0.4.44] - 2026-12-07

- Activity no longer shows stray column headings; detailed rows add the exact time instead of repeating the row.
- Connections cards keep their actions in the title row; the connection ID is copied from the card menu.
- Screen readers announce list rows by name and description.
- Home reads "1 open notice" and keeps the period picker beside Changes.

## [0.4.43] - 2026-12-07

- Every button is a borderless icon with a tooltip, built from one shared style; destructive actions use a red variant. Only counts and paths remain clickable text.

## [0.4.42] - 2026-12-07

- Explorer menu package is signed with the package signing identity and carries the Desktop app's identity, so Windows can register it.
- One shared page header: icon-only buttons with tooltips, inline search, a filter funnel with an active dot, a density toggle, page status in a header icon, the account picker last, and grouped icon menus.
- Connections follows the global account picker and shows one card per account with its own actions.
- Activity Runs replaces Sync log: AutoSync and Repair record when each run started and ended with its counts, share one row and side panel, and open the run's own events; a run that never recorded an end shows as ended unexpectedly.
- Rename rows show the new name, skipped items say why, the Notices side panel shows the full notice, and large Dropbox folders open in the Pairs tree in pages instead of failing.
- Sign-in page tidied; values that had several copies now have one home.

## [0.4.41] - 2026-12-07

- Explorer right-click menu: a Sync Shark submenu on files and folders inside a pair with Show history (Activity scoped to that item; a pair's top folder opens Pairs) and Open online (the folder on Dropbox; a file opens its folder with the file previewed).
- Commands come from one list, so adding one is a single entry plus its handler.

## [0.4.40] - 2026-12-07

- Home and Activity read only the history logs that overlap the chosen period, so Today no longer scans every retained log; Older and the 7- and 30-day periods still reach older history.
- Activity follows the current log and shows new changes as they happen.

## [0.4.39] - 2026-12-07

- Notices keeps the selected pair shown in its Pair box.
- Activity clears "Reading history..." once the rows are shown, and a search with no matches says "No entries match."
- Home's Changes card clears "counting..." when totals are final, without resizing the card.
- Rows at a pair's top level no longer repeat their name underneath; folder rows say "this computer".
- A notice read failure is explained in plain English instead of a raw status code.

## [0.4.38] - 2026-12-06

- The host checks each Desktop or CLI connection's signature alongside other connections instead of one at a time, so Home's history no longer times out while the installed Desktop starts its other reads.

## [0.4.37] - 2026-12-06

- Home keeps its selected pair when the pair list refreshes, so Recent Activity and Changes fill in with real history; the pair picker shows the pair's name.
- Notices keeps its list when a refresh briefly cannot reach the host and offers to try again, instead of showing an empty list marked unavailable.
- Activity and notice rows show the file or folder name as the title with its folder underneath, keep time and status in view, and show folders with a folder icon and plain wording.

## [0.4.36] - 2026-12-06

- Home and Activity show history as it is read instead of waiting for every retained log; Home's Recent Activity and Changes fill in at once and update as files sync.
- Desktop reads a run log over one connection in larger pages, so Activity no longer sits on "Reading history..." with large logs.
- A notice list that loads after an earlier connection timeout no longer keeps showing "unavailable".

## [0.4.35] - 2026-12-06

- Desktop redesign: Home, Activity, Pairs, Notices, Connections, Settings and the tray share one history, one row layout, one filter and one side panel, in the look of the approved earlier Desktop (file-type icons, compact rows, thin borders) in Dark, Light and AMOLED.
- Home has a Changes card with uploads, downloads, deletions and moves for today, 7 days or 30 days, and names the last full Repair with its outcome.
- Activity has search, a filter and the compact/detailed switch in one header; failed file actions show as failed.
- Notices show the file's own icon with a red badge; the tray shows notices behind its bell with no banner.
- Pairs show both folder trees side by side with partial selection; a local folder that is offline is no longer shown as empty.

## [0.4.34] - 2026-12-05

- Desktop is back to the approved design in look and behaviour: each pair shows its own Paused state and a readable problem, Home and the tray say Paused and follow AutoSync as well as Repair, the last Repair stays visible when idle, Runs lists every saved log, Recent Activity keeps its entries after a sync, and the Home pair picker keeps your choice.
- Accounts show their Dropbox display name (saved when you connect, fetched once for existing connections; the connection ID is shown until a name is known). No email is collected.
- Internal: account.list returns typed account records (id and optional display name).

## [0.4.33] - 2026-12-05

- Repair now ticks fully downloaded files that another sync app left behind, once their contents match Dropbox. Sync Shark takes them over with its own identity; nothing is downloaded or removed. Such a file follows the keep-on-this-PC or free-up-space setting it already had.
- Internal: the cold-metadata placeholder check counts fetches only for the file under test; the PinState comment now says recursive requests apply to the subtree.

## [0.4.32] - 2026-12-04

- Repair and newly observed local items tell Explorer which files and folders are excluded. Removing an exclusion clears that pin. Folder Keep and Free up space can change the pin on an excluded ordinary file without removing its contents; the next Repair restores its excluded status.

## [0.4.31] - 2026-12-04

- Desktop: right-clicking a pair's menu now acts on the pair you clicked, not the one that was selected before.

## [0.4.30] - 2026-12-04

- A pair’s menu can prefill the Add pair dialog with its name, locations, account and first-sync policy. It does not copy rules or create a pair until confirmed.
- Desktop has Back navigation, compact Activity rows, and Settings shortcuts to pause or resume all current pairs, read the Desktop build version, and open Windows Installed apps.
- The automatic build checks now run the Desktop tests.

## [0.4.29] - 2026-12-04

- The sync root folder is marked in sync after a full agreeing Repair even while other items are still waiting, so the folders directly under it show the in-sync tick on a busy account.

## [0.4.28] - 2026-12-04

- After a full Repair finds both sides in agreement, the sync root folder is marked in sync, so folders directly under it can show the in-sync tick. The Repair log count is now named dirtied.
- Desktop: add common ignore rules from presets; choose whether new Dropbox files download or stay online-only; keep a chosen file or folder on the PC or make it online-only; open Dropbox account management from Connections; show status icons as colour, symbols or both.

## [0.4.27] - 2026-12-04

- Sync Shark now installs into one fixed program folder that each upgrade replaces in place; the first upgrade moves existing installs and startup entries. A failed upgrade's retry restarts the host.
- A malformed file name can no longer bypass an ignored parent folder.

## [0.4.26] - 2026-12-04

- Desktop Rename updates the pair name straight away (it used to keep showing the old name).
- Pause all and Resume all save every pair in one step before stopping or starting; a failed save changes nothing.
- Desktop keeps connected accounts no pair uses yet, names the first-sync rule in confirmations, shows Sync Now as counts, and says when no pairs are turned on.

## [0.4.25] - 2026-12-04

- Running out of disk space while opening an online-only file or moving one to the Recycle Bin now pauses the pair once instead of failing that file.
- Clearer notices: a wrong file version from Dropbox and a file still being written while it uploads now say what happened.

## [0.4.24] - 2026-12-04

- Running out of disk space while keeping files on this device now pauses the pair once and resumes when space returns, instead of reporting an error for every file.

## [0.4.23] - 2026-12-04

- Excel and other programs: a save that keeps the file size now uploads while the file stays open.

## [0.4.22] - 2026-12-04

- Explorer now shows the in-sync tick for resident folders that agree on both sides. Repair updates folders synced by earlier versions.

## [0.4.21] - 2026-12-04

- Upload the saved contents of a file that is still open when Windows can verify a consistent read. If a write interrupts the read, retry without publishing it.
- Show the AutoSync start time in Activity using the timestamp already recorded by the host.

## [0.4.20] - 2026-12-04

- Rename a pair from its Desktop editor or with `pairs rename --pair <id> --name <name>`. The Explorer label changes without starting a sync.
- Pause one or all pairs across restarts. Resume all also resumes individually paused pairs.
- Run independent local work concurrently, report Explorer hydration progress, and avoid rescanning waiting items before their retry is due.
- Preserve excluded contents during folder deletion and retry disk-full operations without losing completed work.
- Read past torn log writes without combining separate Repairs in history.

## [0.4.19] - 2026-12-04

### Added

- Explorer shows each pair in its side panel with the pair's name and the provider's icon. You can choose the icon for each pair.

### Fixed

- Activity shows each page of a run log as it arrives, and a failed read keeps the rows already shown.
- Repair pauses when its working storage is full and continues when space returns. An interrupted Repair is shown as interrupted.
- A folder rename that has to wait stays together with its contents until it can be applied.

## [0.4.18] - 2026-12-03

- Show the Explorer in-sync tick after verified transfers and when existing resident files first agree. A badge failure no longer blocks syncing.

## [0.4.17] - 2026-12-03

- Desktop and the CLI share the typed host API for pair management, activity and run history.

## [0.4.16] - 2026-12-03

- Retry stalled HTTP reads on reused connections rather than letting a transfer hang.

## [0.4.15] - 2026-12-03

- Keep pending folder moves with their children when selecting the next batch of changes.

## [0.4.14] - 2026-12-03

- Pause only the affected pair when its disk fills and retry automatically when space returns.

## [0.4.13] - 2026-12-03

- Restart the host after an upgrade if it was running, and remove obsolete installed versions.

## [0.4.12] - 2026-12-02

- Sync fully resident files managed by another cloud provider without recalling its online-only files.

## [0.4.11] - 2026-12-02

- Wait for a moved folder’s destination to be observed before propagating child deletions.

## [0.4.10] - 2026-12-02

- Keep or free local space for synced files and folders using Windows online-only placeholders.

## [0.4.9] - 2026-12-02

- Delete an empty folder after its excluded children are gone.

## [0.4.8] - 2026-12-01

- A folder can be renamed or removed while a file inside it downloads. A stale download does not restore the old folder or write into a replacement.

## [0.4.7] - 2026-12-01

- Pair renames and moves across sync turns. A clean folder moves or is removed as a single operation.
- Refresh Dropbox observations after folder moves, wait for journal progress after replacements, and clear stale descendants when a file replaces a folder.

## [0.4.6] - 2026-12-01

### Fixed
- Long Windows paths use the Recycle Bin during replacement or deletion. Confirmed permanent deletion also works for read-only files.
- Dropbox export-only items (`is_downloadable=false`) are not downloaded or retried and do not raise notices. Repair refreshes older unreadable entries.
- Notice commands accept root-level Dropbox names such as `a:b`.

## [0.4.5] - 2026-12-01

### Added
- Use `retry` to retry an item, `ignore` to hide its notice, and `notices ignored` or `notices restore` to list or restore hidden notices. Hiding a notice does not stop sync or retries; excluding its path does, until you include it again.
- A file that Windows refuses to recycle stays on the PC unless the user explicitly deletes that same version from the notice.

### Fixed
- Confirming permanent deletion no longer holds up other commands or sync writes while reading the file.
- Item commands accept a single leading separator, doubled interior separators and trailing separators, for example `Docs\` or `/Docs/`; absolute paths are refused. Missing `--rel` names the command that needs it.
- When Windows refuses to recycle a file, the notice explains why and the file is kept.
- After a host restart, status recovers the last successful Repair time from the pair's retained logs.

### Internal
- The journal move-before-walk check reports a timeout instead of waiting indefinitely.
- Processing a deleted file or folder no longer scans unrelated items in the pair while other sync writes wait.
- If a folder moves between listing and opening it, sync rechecks the old name instead of reporting that it cannot be read.

## [0.4.4] - 2026-12-01

### Removed

- Removed the previous engine and its one-time database importer. The host now opens the current store directly.

### Fixed

- Idle sync no longer wakes itself by repeatedly opening and closing the store during file-ID lookups.
- Moving a folder again while sync starts reading it no longer leaves a false “unreadable” notice at the old name.

## [0.4.3] - 2026-12-01

### Fixed

- A download replacing a PC file no longer treats the replacement as a user deletion on Dropbox. A pair with a queued Repair no longer reports idle.
- The engine default ignores (Office lock files `~$`, `.~` temporary files, desktop.ini, thumbs.db and Dropbox markers) now apply beside each pair’s own rules; they were listed but never applied.

- Folder deletions now propagate even when the folder name looks like an ignored file or contains previously synced lock files. A completed Repair clears failures for now-ignored files.
- Dropbox read retries now appear in the affected pair’s run log and live Repair output.
- Repair and the change feed retry failed Dropbox reads on the same cursor and log the reason. A reset restarts the listing; a lost account or pair root stops the pair with a notice.
- The Dropbox listing asks for full 2,000-entry pages again, so a full listing takes far fewer round trips.
- Picking the next batch of changes no longer sorts every waiting item; existing stores get the new index once at start.
- A missing folder ends only its own listing; Repair stops the pair with a notice when the folder at the Dropbox root is not the saved one.

## [0.4.2] - 2026-11-30

### Fixed
- Setup no longer fails with "Cannot find an overload for ExtractToDirectory" when it is started from PowerShell 7: it starts Windows PowerShell without the inherited module path.

## [0.4.1] - 2026-11-30

### Internal
- The core libraries declare the win-x64 runtime, so the locked release publish of the host and CLI restores. 0.4.0 was tagged but never built or released.

## [0.4.0] - 2026-11-30

### Changed
- The rebuilt sync core separates first sync, Repair and ongoing change processing. It imports existing version 18 pair settings by opening the old store read-only into a separate database.

### Internal
- Hosted integration runs the new core checks in strict mode alongside the existing checks. A check reported as not implemented fails the new suite.

## [0.3.104] - 2026-11-26

### Fixed
- Stopping the host no longer grows memory without bound while the backlog drains: a cancelled or failed page reports its own error to each waiting caller instead of passing one shared error down the whole queue.
- A renamed file that is already at its saved names now settles on replay instead of being treated as Repair debt again.

### Internal
- Added checks for draining a deep backlog on stop, on a fault and with overlapping faults, and extended the names-hidden rename replay check through Repair.

## [0.3.103] - 2026-11-26

### Changed
- A full Repair now finishes one side at a time, and the first Repair counts as done only when both sides match.
- A declined row that sits behind held work now gets its end-of-Repair turn, and it adopts only a notice that lies wholly within its own row and has not moved.
- The run log writes one Wait record per uncertain journal record instead of repeating it.

### Fixed
- With a names-hidden journal, renaming an unbound file is now treated as a change rather than Repair debt, so an atomic save no longer asks for Repair.
- A journal item that has disappeared now settles instead of owing Repair.

### Internal
- The put-back check now counts the Retry's own page finish as a same-file self-run, and the first-upload moved-source check was removed.

## [0.3.102] - 2026-11-26

### Added
- `repair` now shows readable live output: the current stage and file, a progress line that stays quiet until it changes, a finished line, and an optional per-file view with `--show-files`.
- `repair` also has a readable logs view, coloured in a console and plain when output is redirected or `NO_COLOR` is set.

### Changed
- Narrower owed work no longer supersedes a full Repair, and the full-only debt is read in a single store read.
- Repair no longer waits for AutoSync's startup result before running.
- Repair waits out Dropbox's 429 wait time before resending, and a thrown error's text now fills the message's placeholders.
- Stopping the host no longer waits on a stalled output reader.

### Fixed
- An unbound two-sided folder is now recorded even when a descendant has committed, and an unreadable PC folder keeps its skip notice through retries.

### Internal
- The ManualRetry lookup check ignores the page's own same-file reports.

## [0.3.101] - 2026-11-26

### Added
- Repair writes stage started and ended lines to its log, so progress is visible.

### Fixed
- Scan scratch data is released when a scan is cleared or cancelled, and a leftover scan image is removed on the next open, so it no longer holds disk space.
- An ignore rule with a malformed path no longer throws; it matches nothing.

## [0.3.100] - 2026-11-26

### Fixed
- A local path that cannot be normalised now fails only that item with an invalid-name error instead of aborting a full Repair.
- A full disk at scan ingest now reports the known disk-full failure instead of an unexpected error.
- An unexpected per-row fault now fails only its own item.

### Internal
- Failure tags now include path-free throwing frames, naming the type and method up to the first non-system frame.

## [0.3.99] - 2026-11-26

### Changed
- Only a full Repair's own boundary read retries a temporary Dropbox refusal; other calls stay single-attempt.

### Fixed
- A full Repair now waits out Dropbox's temporary busy reply (429) on its cursor read instead of failing as refused.
- Failure lines now name the provider route, status and tag, without a path.

## [0.3.98] - 2026-11-26

### Fixed
- An AutoSync failure no longer cancels a running full Repair, so a full Repair can now finish; a root that is definitely lost or changed still stops it.
- A Repair that fails explicitly now logs a path-free type and cause, while a full disk keeps its actionable message.

## [0.3.97] - 2026-11-26

### Added
- Dropbox deletions are now recorded in the deleted-name history that is saved with the sync cursor.

### Changed
- A Dropbox folder whose name differs only by letter case is now treated as the same place, not a second folder.
- An unreadable folder is skipped during Repair, with one notice that closes when the folder lists again.
- A listing page retries only a Dropbox transport fault.
- Repair admission is bounded to one storage page at a time.
- Online-only files are left alone on both sides and are never downloaded.
- Run logs are pruned.

### Fixed
- A refused Dropbox route and its reason are now logged on failed lines, with typed error facts.
- A first folder binding no longer marks its subtree stale.

### Internal
- Reverted three interim behaviours added in 0.3.96: the top-folder recheck after listing, the prerequisite-retry notice and the journal fault fallback.

## [0.3.96] - 2026-11-25

### Added
- A single background host now owns synchronization; the desktop app and `syncshark.exe`, the command-line client, attach to it, and read-only commands do not start it.
- A signed per-user installer that installs side by side, does not force-kill the previous version, and does not reconfigure pairs or migrate data.

### Changed
- Sync data is stored under one fixed per-user location.
- The engine was rebuilt around the host and client, replacing the previous engine, desktop app and old tests.

### Fixed
- A Dropbox move whose result could not be confirmed now says its outcome is unknown rather than claiming Dropbox refused it.

### Compatibility
- Rolling back from 0.3.90 always requires restoring the pre-0.3.90 store backup. Older builds cannot read the new persisted unknown-move failure cause; settling notices first is not a rollback procedure.

### Internal
- Removed the retired engine, desktop app and old tests.

## [0.3.95] - 2026-11-18

### Fixed
- Resuming a paused host now retries a parked same-reason refusal (a resume is treated as a user operation), so a selection parked by a repeated refusal gets a fresh attempt instead of staying skipped.

## [0.3.94] - 2026-11-17

### Fixed
- An atomic replace over a synced file whose vacate race is lost is now refused as a changed baseline, not a rename clash.
- A replace that was replaced again before it synced now settles; an in-use wait recorded at another path ends when a fresh read there finds another file or none; and a repeated same-reason refusal of the same selection raises one notice and parks the selection instead of retrying silently.
- Pending path-only work now follows its folder when the folder is renamed.
- Dropbox echo recognition stays on through a Local-side or Configuration-only Repair debt.
- Adding a Keep exclusion no longer forces a whole-pair Repair (the whole-pair Repair is kept when a notice sits under the new exclusion).
- Folder moves are batched, and a member refused with too_many_files is resent alone.
- A 429 on upload-session start or append is now a no-effect wait, so it no longer raises a Failure notice.
- A cancelled batched Dropbox move now keeps its unknown-move record before the cancellation is honoured.

### Changed
- Corrected the Dropbox write-throttle documentation.

## [0.3.89] - 2026-11-14

### Changed
- A restored folder's original identity decides its removal, and duplicate-folder repair removes the
  duplicate folders.
- Shared mounts are protected from removal.
- The store upgrades its schema once (14 to 15) on first start.
- Dropbox reads at most one provider read in flight per path, and a new file's create skips the target
  freshness read, letting the create-only commit decide occupancy.
- A temporary wait ends at its own due time, and one-at-a-time lane mode returns to parallel lanes once a
  serial pass retires work.

### Fixed
- A failed Dropbox by-id read becomes the item's failure.
- Repair continuations run beside the lanes.

### Internal
- The fresh-change latency requirement is recorded as a correctness requirement.

## [0.3.88] - 2026-11-13

### Fixed
- A file released by another app after an in-use wait now uploads on the wait's own change, instead of staying refused behind a newer wait.
- When a file that was waiting as in-use is removed or replaced, its stale in-use wait and notice are now cleared.

## [0.3.87] - 2026-11-13

### Fixed
- A store integrity (FK) failure while completing one item's selection is now contained to that item — it is recorded as one notice and retried normally, and no longer stops the whole sync pass.

## [0.3.86] - 2026-11-12

### Fixed
- The end-of-pass completion keeps work rows that a live item episode or an issue member still owns, so the host no longer stops on a FOREIGN KEY error at the end of a pass.

## [0.3.85] - 2026-11-12

### Fixed
- A file that vanishes before it is read retires its in-use wait instead of holding the file indefinitely.

### Internal
- Superseded the same day by 0.3.86: the host stopped on a FOREIGN KEY error at the end of a pass.

## [0.3.84] - 2026-11-12

### Changed
- A held Local file that a later row supersedes is refused before its Dropbox read, so superseded churn no longer costs a provider call.
- In-use and source-less member reads skip only an item whose file id is unknown, instead of refusing the whole read.

### Internal
- The member-cost probe prints in-use and source-less read costs for each member shape.

## [0.3.83] - 2026-11-11

### Fixed
- A file replaced while it was open in another program now syncs once released, and its waiting notice closes.

### Known
- A case-only rename while held, and a file deleted while held, are still pending (next release).

## [0.3.82] - 2026-11-11

### Changed
- A row that a later row supersedes retires without a provider call, and an absent file's identity is read once.
- The store upgrades its schema once (13 to 14) to keep rename continuation evidence.

### Fixed
- A file replaced while it is in use is handled as a delete plus a new file instead of staying stuck.
- A folder under a Dropbox root of "/" no longer refuses every child of its batch.
- A replace blocked by a held file is refused before the file is downloaded.
- A stuck pending replace note settles, or raises a visible recovery notice.
- A full Repair retires replaced episodes, and a pending note keeps its recovery notice.
- The Engine host transport survives a client that leaves before its reply.

### Internal
- Repair-held test fixtures now use saved parents, designed notices and retained obligations.

## [0.3.81] - 2026-11-08

### Changed
- Closing an issue now finds it by its canonical path through an index, and the issue store upgrades its schema once.
- Rename handling refreshes its evidence before any provider effect and counts those reads in the live read budget.
- Setup commands share one registry identity and are routed by the version-order owner.

### Fixed
- A folder whose spelling was never recorded now settles correctly.
- Work held back after a silent source recovery is woken again.
- The Engine host drains safely after a listener or connection failure.
- A local excluded file with no binding no longer triggers remote reads for its notice.

### Internal
- Timer, fake Dropbox and test fixtures were made deterministic; the structural review verdicts for the combined lanes are recorded.

## [0.3.80] - 2026-11-08

### Changed
- The command line can run while the Engine host and automatic sync are running.
- Legacy operations are cut off behind one gate, so the Engine is the only sync path.
- A changed file during a Repair is retried before it is reported as a failure, and a folder whose anchor is reacquired finishes its unfinished children.

### Fixed
- A live admission that keeps going stale no longer retries in a tight loop.
- Stale children of a folder replaced by a file no longer loop on a local read failure or keep re-reading Dropbox metadata until the next Repair.
- A deleted folder tree no longer causes a hot refusal loop while it settles.
- A local folder delete no longer spins on a pair root that Dropbox still holds leftovers for.

### Internal
- User interface message text has one strings owner, and tunable values moved to the settings file.
- The engineering-spec structural checks were tightened.

## [0.3.79] - 2026-11-07

### Added
- A no-elevation, per-user setup installs Sync Shark beside the existing version and switches the active launcher; a running host keeps its version until the next start.

### Changed
- Startup is faster.
- Automatic sync keeps working while a Repair is owed.
- The first Repair after an upgrade restores deleted-file history faster.
- A notice choice applies to the replacement subject, and a stale error maps to the correct result.
- Sync no longer re-reads a file that Sync Shark itself just downloaded.

### Fixed
- A failed provider probe connection no longer stops the host or automatic sync.

### Internal
- The engineering-spec ratchet and its structural checks were tightened; setup and syncer debt was reduced.
- Test paths no longer touch real locations.
- Release builds no longer depend on a PowerShell 7 module path when signing.

## [0.3.78] - 2026-11-07

Hotfix: 0.3.77 plus one fix only.

### Fixed
- Repair can finish after safely refusing an item whose ancestor changed; ordinary automatic sync retains and processes the unfinished work instead of triggering another full Repair.

## [0.3.77] - 2026-11-07

### Added
- Automatic sync catches up once when it starts, so a change made while Sync Shark was not running is not missed.
- An ignored notice can be shown again and restored; the issue and conflict lists accept `--ignored`, and the help and capability list describe it.
- Deleted-file history is kept in compact form, and a pair whose saved history belongs to an older version acquires it on its next run.

### Changed
- The first start upgrades the store and runs a full Repair on each pair before automatic sync resumes.
- A Repair during a Dropbox outage waits and retries the same request quietly instead of raising a notice, and recovers on its own when the network returns.
- Rename progress names the current group before the rename is applied.
- Pair import keeps the pair's identity and source state.
- A notice keeps its identity across a dialog refresh and is checked again before an action is applied.

### Fixed
- A file or folder seen to change after a run has planned its effect is validated again before that effect, so a late edit is not overwritten or removed.
- A handled unreadable-child refusal no longer mistakes its own held dependent root for later ancestor evidence.
- A bounded batch no longer completes a folder before the children it still owes.
- Corrupt saved deletion history is reacquired within the current Repair instead of stalling Retry, and owed history work survives a Repair that exits early.
- A file that matches a name on the other side but belongs to another item is no longer paired with the wrong file.
- Waiting Dropbox entries are ordered, and tombstones stream without a second retained copy of their names.
- The engine host shuts down cleanly while status requests are unread, and a status subscription that fails completes instead of staying attached.
- Startup accepts a nine-step install journal and rejects a complete journal that has no application registration.
- A Pause during acquisition is recorded as a pause, and Resume continues at the next checkpoint.
- A transient failure to replace a local file is retried instead of failing the item.
- Unnamed working status text and the stale-state retry wording are corrected.

### Internal
- Fixture and ownership corrections across the scan, batch, history and startup checks; the live test root moved to an isolated testing folder; cost-check standards and the current-product documentation updated; internal labels removed, and an unreachable rejection fallback deleted.

## [0.3.76] - 2026-11-05

### Added
- Command line commands print readable output by default instead of raw structure.
- A read-only view of the log, with no effect on a running sync.

### Changed
- Scans admit work in bounded batches and apply back-pressure instead of piling up.
- Automatic sync re-checks a folder delete that the provider still reports as running.
- The command line reads through the running engine host.
- The history of deleted files is searched within bounds, and attention lists page through their items.

### Fixed
- A file that cannot be read now raises a notice instead of failing silently.
- Deleting a folder always completes its descendants first.
- Release review corrections across the engine and the command line.

## [0.3.75] - 2026-11-04

### Changed
- Reading large listings is faster and cheaper.
- Repair reports its startup and listing-drain phases, so a long first stage is explained.
- Startup diagnostics are recorded.

### Fixed
- A file deleted on one side stays deleted after the pair is handed over or the folder is included again.
- A file known only from saved state fails and retries through the same path as any other file.
- Case-only renames are adopted together instead of one at a time.
- Restored entries keep their place in the deletion history.

## [0.3.74] - 2026-11-04

### Added
- A full repair command group on the command line: repair, issue list, resolve and pair import, each with help, a capability row and the documented confirmation.
- Resolving every open issue at once, choosing an outcome for the first sync, and an explicit decision when a synced drive changes.
- One plain cause sentence on each notice, so an item states what went wrong.
- Pair import now brings the pair's baseline with it.
- Default ignored files for common Windows clutter such as desktop.ini, and no limit on how many ignore rules a pair may have.

### Changed
- The first run compares files that differ only in time, not only in size.
- Repair logging names the specific cause of each step and records stage progress.
- Settings are saved atomically and validated before they are written.
- Fewer locks and freshness checks are needed per item.
- Dropbox busy replies are retried instead of failing.
- A recreated drive journal no longer forces a reset.
- Automatic sync requeues a page that is still making progress instead of waiting for it to stall.

### Fixed
- A logging retention overflow no longer fails a Repair that has already finished.
- Rename bindings and child history survive a parent folder being moved.
- Case-only differences adopt the spelling already saved instead of creating a duplicate.
- Exclusions and unsafe removals are applied consistently.
- Settled folder members, saved-only rows and reused issue lists are no longer processed again.
- A name clash inside a subtree holds that subtree instead of the whole pair.
- Dropbox reply parsing, unreadable local folders, pair setup paths, cross-kind clashes and folder-deletion plans are corrected.
- The database reader waits for a lock instead of failing.
- Pair import keeps its identity, first-run history deletes behave, and the keep-both edge cases are fixed.
- Automatic sync notices a drive change and reacts to it.

### Removed
- The setting for a custom staging-file suffix.
- Keep-both cleanup on the reverse leg for excluded files.

### Internal
- Engine layers rebuilt, one-owner refactors, storage work, test infrastructure and coverage, logging and diagnostics, documentation, comment and privacy cleanup, a signed Debug build, dead-code removal and checkpoint commits.

## [0.3.73]
No source commit is recorded for this version.

## [0.3.72] - 2026-10-26

### Added
- A background tray client attached to the automatic sync host, showing status with Sync now, Pause and Resume.
- A needs-attention indicator, live per-pair progress and a `runs list` command.
- A durable supervisor log for automatic sync, and recording of failed or uncertain effects.
- Safe completion of a conflict choice, with any retained reconciliation blocker stated.

### Changed
- One owner now handles automatic sync's logon startup.
- Run summaries separate changed paths, reconciliation traces come from the shared message catalogue, and diagnostics are sanitized.
- Reconciliation of missed changes runs in bounded batches.

### Fixed
- A folder that differs only in letter case no longer stalls.
- A stale cached listing, an unlistable refresh parent and an empty first status cache are handled.
- A failed automatic run keeps its summary, and a status deadline no longer drops it.
- Stopping one pair no longer cancels unrelated listeners.
- The supervisor relaunches after any exit that was not a deliberate stop.
- Automatic sync stays quiet inside a Repair scope, and legacy gap work is retired only once proven complete.
- Deferred folders are retried, invalid change notifications are ignored, and conflict and case-only moves are classified correctly.
- Keep-version settlement completes without a frozen baseline.

### Removed
- The legacy GUI startup registration and startup mutex, synchronous startup observation, and the old synthetic promotion path.

### Internal
- Additional checks, a UI fixture and quick lane in continuous integration, one-owner refactors, and documentation updates.

## [0.3.71] - 2026-10-26

### Changed
- Throttling now frees slots when a provider cooldown ends, recovers its window additively and bounds how long it waits on a rate limit.
- Retry outcomes settle through the notice path instead of leaving work pending.

### Fixed
- Deletion stays safe after throttling, and planning traces record the decision that was taken.

## [0.3.70] - 2026-10-25

### Changed
- File-identity probes use the object index, so a large store answers them without a scan.

## [0.3.69] - 2026-10-25

### Changed
- Links and left-alone placeholder files never enter planning, so permanent holds no longer accumulate.
- Ignored paths are dropped from the settlement lane.
- Content-proof failures carry their stage and native error, and each file gets its own failure notice with Retry and Ignore.
- Urgent content proofs are prioritized while bulk and pair pauses still apply.

### Fixed
- Tied case-only renames are held for a decision instead of one spelling being chosen.
- Ignored content in a reviewed folder removal is proven over the right scope.
- Automatic sync logs are bounded and rotated.

## [0.3.68] - 2026-10-25

### Changed
- Planner-owned settlement intake is bounded by a durable cursor, so eligible rows past the per-run cap are reached on the next run instead of after a whole lap.
- Ignored paths stay out of the settle lane.
- Urgent content proofs are prioritized and inventory joins are scoped.

### Fixed
- A planning queue that is still shrinking re-runs immediately, while a page of held rows no longer loops.
- Settlement protection uses its restore snapshot, and compact baseline paths resolve as the baseline reader does.

## [0.3.67] - 2026-10-24

### Changed
- Paused deletes and moves are not settled, and display summaries are kept out of root holds.

## [0.3.66] - 2026-10-24

### Changed
- Journal replay reads in pages, and the debt for cached identities is retired.

### Fixed
- Journal and restore fixtures match the current contracts.

## [0.3.65] - 2026-10-24

### Changed
- Provider cooldowns and throttling were reworked, and stale NTFS identities are rediscovered.
- Protection snapshots are retained and scan retention is reduced.

## [0.3.64] - 2026-10-24

### Added
- Standalone content indexing with `index run` and `index status`.
- Per-item results on the first sync, Stop syncing as a choice of its own, and restore again from a notice or the command line.
- Automatic sync wakes on resume and on network return, and pairs can sync concurrently.
- Index and verification counts in reports, and protection against overwriting a local file with older content.

### Changed
- One retry policy for the whole product (ten seconds with exponential backoff, capped at five minutes).
- Ignore is no longer a form of exclusion.
- Diagnosis states one cause per problem, and notice history is kept and bounded.
- Deletion needs proof before it is applied, and a cloud-only file needs a verified hash before it is used.
- Files edited on both sides are kept with labelled copies.
- Case-only renames propagate, and the command line waits for its result.
- The v2 engine is the default, and large libraries stay responsive through indexed, paged reads.
- Damaged state stops writes, folder restores persist, and watched folders fall back to polling.
- CSV export is bounded.

### Fixed
- A prepared delete can no longer vanish, an interrupted case rename is recovered, and content-check debt is not lost.
- Deferred evidence is kept, refusal notices close, and the quarantine decision no longer races.
- Notice lookup no longer misses or duplicates, and a cancelled link copy does not leave a receipt.
- Progress is counted for gaps, the root re-list debt is handled, and Ignore no longer closes an actionable notice.
- Read-only control folders, truncated arguments, incomplete preview notices and sampled counts are corrected.
- Folder dispatch is revalidated, removal proof is reviewed, preserved-absent replacement is handled, and conflict-copy successors no longer loop.
- Restarting while stopping is safe, and a counted account halt behaves.

### Removed
- The global run gate and the GUI outer gate, foreground hashing and a separate scanner hash engine.
- Per-feature fixed retry timers, duplicate notice wording, and implicit path exclusion from Ignore.

### Internal
- Test fixtures, six continuous-integration shards and twenty-nine suites, dependency and layout checks, a spec-debt ratchet, refactors, schema migrations, documentation and neutral placeholders.

## [0.3.63]
No source commit is recorded for this version.

## [0.3.48] - 2026-10-22

This release records a long stretch of work (935 commits) that was published
under one version.

### Added
- A reviewed first sync: keep both, replace one file, or replace a whole folder, per item.
- Restore from Recovery, antivirus quarantine holds and deletion-history holds.
- Actionable notices with paging, and plan-only preview and export.
- Pause controls, and a background sync host.
- A change journal that grows on its own, run logs with live progress, low-disk handling and date repair.
- Automatic syncing after a run: folder watchers, debounce, retries, holds, wake on resume and tray status.
- First-sync exclusions for rebuildable folders such as JavaScript dependencies, Python caches and virtual environments, .NET build output and generated script bundles.
- Per-folder first-sync choices on the command line, pending-decision commands, and pair-creation exclusions.
- A full rescan, recovery-copy reports, open-conflict reports, pair retirement and a Dropbox command group.
- A notice when a delete stays stuck for six hours, and Cloud Files / online-only file handling.
- Recovery location and retention settings, and a move of the data location.
- Conflict handling where the newest file wins, older copies are archived, and a tie opens for a decision.
- Deletion-aware first sync, refusal of overlapping pairs, and retry of a failed pair creation.
- A default set of ignored files such as desktop.ini.

### Changed
- A reviewed first sync becomes the baseline.
- Fewer provider requests: batches of up to 1,000 for deletes and downloads, 250 per commit for transfers by default.
- Throttle counts state the real number, downloads keep their original time, and forbidden Dropbox names are mapped.
- Notices use plain causes, recovery skips identical copies, and conflicts create no automatic copies.
- Excluded work is visible, retries are narrower, paused really means paused, and run outcomes are truthful.
- One-way state database upgrade with a backup note.
- Scanning and first sync are faster; progress is ordered and bounded; resource use adapts to the machine.
- Safer defaults protect product folders, and more settings are exposed.

### Fixed
- A low-space notice is not raised twice, and a pause during a delete is honoured.
- A partial scan no longer deletes, and an edit during a journal gap is picked up.
- Large folder creation, malformed batched probes, free-space refusal, account verification and upload-session starts are corrected.
- Batched deletes are root-verified, interrupted conflict copies are cleaned up, and restore holds only the retry budget it needs.
- Quota holds, provider-refused names, export format, progress counts, stale classification and selected repairs are corrected.
- A spool handle leak is fixed and a locked store no longer blocks work.
- Dropbox operations report their real result instead of hanging, and account and root checks are bounded.
- Deletes and moves are interruption-safe, an unknown delete outcome is never replayed, and apply cannot delete a row it has not seen.
- AutoSync resumes after a failure, notices close only when the problem is gone, and the tray tells the truth.
- Case handling, sign-in and connection messages, malformed cloud metadata and the installer are all corrected.

### Removed
- The read-only "next run" plan preview, the separate recovery-location file, post-run conflict sweeps and the old first-sync deletion-review plumbing.

### Internal
- Rebuilt engine composition, continuous integration and regression checks, schema migration consolidation, one-owner refactors, a Files On-Demand foundation that is present but not wired, benchmarks and documentation.

## [0.3.62] - 2026-10-08

### Fixed
- A publication recovered in one build is recognised correctly by another.

## [0.3.61] - 2026-10-08

### Added
- Explicit release predecessor checks, a resource contract gate for the published executable, and a test-only cloned-state adapter.
- Recovery of a publication and of the application after a failed release.

### Changed
- Updater and release recovery paths were completed, and first-sync preparation and monitors were extended.
- Several performance improvements.

### Fixed
- User-interface corrections across the shell.

## [0.3.60]
No source commit is recorded for this version.

## [0.3.59]
No source commit is recorded for this version.

## [0.3.58]
No source commit is recorded for this version.

## [0.3.57]
No source commit is recorded for this version.

## [0.3.56]
No source commit is recorded for this version.

## [0.3.55]
No source commit is recorded for this version.

## [0.3.54]
No source commit is recorded for this version.

## [0.3.53]
No source commit is recorded for this version.

## [0.3.52]
No source commit is recorded for this version.

## [0.3.51]
No source commit is recorded for this version.

## [0.3.50]
No source commit is recorded for this version.

## [0.3.49]
No source commit is recorded for this version.

## [0.3.47] - 2026-09-25

### Fixed
- A failure to reach an account is retained instead of being dropped.
- One shared volume-identity resolver is used for every local path.
- Home's last-success state is scoped to the right pair.
- The sign-in return step is acknowledged.

## [0.3.46] - 2026-09-25

### Added
- First-sync failures are classified and reported in the window and on the command line.

## [0.3.45] - 2026-09-24

### Added
- A sharing summary per account, with classified reasons when Google refuses to share.

## [0.3.44] - 2026-09-23

### Added
- Provider marks in the account menu and a working Browse glyph.
- An Endpoints column in Activity.

### Changed
- The installed process identity is shared, and legacy pairs are bound to the current namespace.

### Fixed
- Release packaging and rollback binding for this version.

## [0.3.43] - 2026-09-22

### Fixed
- Changing the account in the header no longer navigates away and re-opens retained run details.

## [0.3.42] - 2026-09-22

### Fixed
- Installed Activity, Recovery and Storage presentation.

## [0.3.41] - 2026-09-22

### Changed
- Planner endpoint history is retained for later decisions.

## [0.3.40] - 2026-09-22

### Fixed
- Coordinated transfer summaries are accurate.
- Files with equal content but a different revision are reconciled.

## [0.3.39] - 2026-09-22

### Added
- Provider-neutral folder pairs, Google Drive sharing, full command-line parity and a more compact window.

## [0.3.38] - 2026-09-18

### Fixed
- Activity identifies the provider correctly, and the first sync reads back live results.

## [0.3.37] - 2026-09-18

### Added
- A provider-aware interface and Google approval, preparing this release.

## [0.3.36] - 2026-09-18

### Added
- Google Drive account routing and guarded sync, with full command-line support.
- An isolated Google Drive provider with protected sign-in seams.
- A sharing feed with revoke, plus a local Create Folder action available from the pair editor and the command line.
- Runs, Recovery, Storage and Folder Pairs share one compact row, filter and details pattern.
- A shared interface foundation: one page header, quiet search field, Simple/Detailed switch and details host.
- Pause scopes with fixed options (5 minutes to indefinitely) and an explicit pause and resume.
- Typed full-path entry in the folder picker, and bounded deep-tree browsing.
- Provider marks and exact-account labels on Connections, and settings split into App Info and Diagnostics.

### Fixed
- A saved recovery copy's Version column now displays.
- Activity layout and ordering, and typed-path draft generation.
- File Requests no longer offer link-only actions, and request rows show the application image.
- The sign-in return page states that the result is still pending instead of claiming success.

## [0.3.35] - 2026-09-17

### Added
- A full command-line control surface and Discovery diagnostics.

## [0.3.34] - 2026-09-16

### Fixed
- Explorer package changes are bound correctly and Discovery consumers are proven.

## [0.3.33] - 2026-09-16

### Fixed
- A Discovery deadline recovers instead of leaving the scan stuck.

## [0.3.32] - 2026-09-16

### Changed
- Long discovery scans report progress, and bootstrap icon access is repaired.

## [0.3.31] - 2026-09-16

### Changed
- A versioned runtime is protected, and publisher roles are bound.

## [0.3.30] - 2026-09-16

### Fixed
- The Explorer packaged runtime and startup dispatch.

## [0.3.29] - 2026-09-16

### Changed
- Whole-volume topology is bounded separately, and admitted Discovery roots are compacted.

## [0.3.28] - 2026-09-15

### Changed
- Discovery failures are diagnosed without changing scanner limits.

### Fixed
- Native package identities in release test inputs.

## [0.3.27] - 2026-09-15

### Changed
- Discovery retention is bounded to the selected trees.

### Fixed
- Elevation resource access.

## [0.3.26] - 2026-09-15

### Fixed
- Discovery task ownership and native elevation icon resources.

## [0.3.25] - 2026-09-15

### Added
- Bounded read-only Discovery verification inside the installed application.

## [0.3.24] - 2026-09-15

### Fixed
- The Task Scheduler account identity, and setup errors are now bounded and shown.

## [0.3.23] - 2026-09-15

### Changed
- Labelled interface summaries and corrected projected preview counts.
- The signed release archive includes the rollback contract.

## [0.3.22] - 2026-09-15

### Fixed
- Native interface regressions, and an open pair draft survives navigation.

## [0.3.21] - 2026-09-15

### Fixed
- Discovery linked identity and the brand elevation executable.

## [0.3.20] - 2026-09-15

### Changed
- Installed path handling and non-mutating maintenance admission.
- A more compact workspace, richer tray metadata and a themed folder picker.

### Fixed
- The Explorer lifecycle command is exported for installed release scripts.
- Packaged Explorer binding and embedded setup recovery.
- Discovery setup is hardened.

## [0.3.19] - 2026-09-15

### Added
- Multi-account storage, sharing and Windows integration.

### Changed
- The exact installed version is kept for signed update compatibility.
- Windows x64 release restore is bound without changing dependency versions.
- Isolated transaction snapshots stay separate from live mutable state.

### Fixed
- Interface filter retention and attention consistency.
- The tray tooltip is split across two lines.
- Partial Explorer registration cleanup is corrected.
- Known Release dependency copies are cleaned only inside the owner output boundary.

## [0.3.18] - 2026-09-14

### Changed
- A checkpoint of the combined client features and interface polish.

## [0.3.17] - 2026-09-13

### Fixed
- Home navigation layout, and overflow command icons are finished.
- One active sidebar selection is kept across utility and primary pages.

## [0.3.16] - 2026-09-13

### Fixed
- Installed Recovery navigation.

### Added
- Live inventory progress is shown.

## [0.3.15] - 2026-09-13

### Added
- One unified workspace with detailed activity and responsive folder browsing.

### Fixed
- Monitor warnings are attributed to the pair that produced them.

## [0.3.14] - 2026-09-13

### Fixed
- Retained activity is clearer, and background status is bound to the correct pair.

## [0.3.13] - 2026-09-13

### Changed
- Home, Activity and the tray were rebuilt with responsive status projections.
- Guided sync workflows and live activity proofs were completed.

### Fixed
- Live activity item types come from the authoritative source.
- Manual sync drafts are guarded and the release identity is bound.
- Unsaved draft admission paths are exercised.

## [0.3.12] - 2026-09-12

### Added
- A complete guided sync client iteration, with a Recovery chooser and constrained Recovery folder browsing.

### Fixed
- Dropbox containment lifecycle gaps.
- Containment consumer admission gaps.
- Predecessor identity gaps.

## [0.3.11] - 2026-09-11

### Changed
- Dropbox product artifacts are contained.

### Fixed
- A verified Dropbox binding stays connected during startup.

## [0.3.10] - 2026-09-11

### Added
- Hardened RFC 3161 timestamp admission, bound to the time it was issued.
- Retained manifests for every adverse state, including rejected rollbacks.
- A transaction receipt bound to the package commit.
- Bounded rollback state transitions, and refusal of unsafe rollback state before any change.

### Fixed
- Dropbox connection startup status.
- Crash recovery and parser acceptance gaps.
- Release recovery and provenance proof.
- Interface recovery paths and release verification.
- Folder-pair interface acceptance and editor interactions.

## [0.3.9] - 2026-09-10

### Fixed
- Pair editor architecture repairs.

### Internal
- Build identity aligned for this version.

## [0.3.8] - 2026-09-10

### Fixed
- The pair editor layout, and the status pill is restored.

## [0.3.7] - 2026-09-10

### Fixed
- Saved pair folder-tree bindings.

## [0.3.6] - 2026-09-10

### Changed
- The pair editor is redesigned around full folder trees.

## [0.3.5] - 2026-09-09

### Fixed
- Healthy roots render without their subfolders.
- Repaired pair health clears immediately.

## [0.3.4] - 2026-09-09

### Fixed
- Degraded pair health and hierarchy rendering.

## [0.3.3] - 2026-09-09

### Fixed
- Integrated pair editing, and native Dropbox roots.

## [0.3.2] - 2026-09-09

### Changed
- Folder pair management is complete, including the pair draft workflow.

## [0.3.1] - 2026-09-09

### Changed
- The folder pairs workflow is redesigned.

## [0.3.0] - 2026-09-08

### Added
- A complete Dropbox sync client.
- Cloud Files availability is separated from version identity.
- Recovery resume for Dropbox metadata, and recovery-copy resume.

### Fixed
- Nested folder identity verification.
- Nested local replacement path recovery.
- Dropbox nested folder acknowledgements and recursive root echoes.
- Directory subtree move coordination and object-scoped planning authority.
- Cross-pair observation ordering and crash lease probes.
- Reproducible external release builds.

### Changed
- Interactive Dropbox folder browsing is bounded.
- Availability adoption is interruption-safe.

## [0.2.4] - 2026-09-04

### Fixed
- The result of an archived deletion is retained.

## [0.2.3] - 2026-09-04

### Fixed
- Revision churn after a Dropbox rename.

## [0.2.2] - 2026-09-04

### Fixed
- Downloads are requested at the exact revision.

## [0.2.1] - 2026-09-04

### Added
- Pair configuration is authoritative in the local database, with commands routed through the runtime host.
- Root identity is bound to the retained volume and to the Dropbox account namespace.
- Preserve-both conflict resolution, and predecessor copies retained before a replacement or a propagated delete.

### Changed
- Local roots keep their authority across a path rename.
- Cross-pair moves are ordered by their verified destination.
- Durable monitor health and recovery are surfaced in the interface.

### Fixed
- The Dropbox folder-create metadata shape.
- Interrupted effects are recovered before startup planning.
- Overlapping physical roots are rejected.
- Move correlation is limited to the current authority.

## [0.2.0] - 2026-09-02

### Added
- The SQLite authority foundation, with one-way state upgrades.
- A recovery-owned true-sync substrate that survives a crash.
- Verified bidirectional replacements, and crash-recoverable protected file writes.
- Automated, recovery-safe sync operations as a baseline.

### Fixed
- Transfer ownership during cleanup.
- Sync artifacts are recovered before the entry ceiling.
- Bidirectional recovery boundaries.
- Pair-bound recovery and interface state.

### Changed
- Sync is gated to create-new transfers.

## [0.1.1] - 2026-09-01

### Added
- The Sync Shark user-interface foundation.

### Fixed
- Themed table selection.
- Acceptance findings from this version.

## [0.1.0] - 2026-09-01

### Added
- A provider-free reconciliation core.
- A bounded execution engine.
- Protected Dropbox provider integration, and an identity-bound create-only upload pilot.
- An additive Full Dropbox manual pilot.
- Pair-bound sync safety, and reserved, recoverable pilot and recovery state.
