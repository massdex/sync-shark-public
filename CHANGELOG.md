# Changelog

All notable changes to Sync Shark, one section per released version.

Entries are ordered by the date of the tagged commit, newest first, and each
section groups its changes as Added, Changed, Fixed, Removed and Internal;
sections 0.4.7 to 0.4.57 list their changes without groups, and the section
after 0.4.112 groups them by the part of the app. A version marked
"No source commit is recorded" was published from a build stamp that has no
matching commit in this repository, so there is nothing to describe. Version
numbers do not always descend: a few versions were tagged after later numbers
had already shipped, and their position here follows when their code actually
landed.

## 0.4.124

### Syncing

- When you untick a folder on one side, files in it that were never in sync and that only the side you keep has are no longer copied to the other side first and then removed there. They come across when you tick the folder again.

## 0.4.123

### Recovery bin

- Set a maximum size for the Recovery Bin in Settings, or leave it blank for no limit. It is 100 GB unless you change it.
- When Sync Shark starts, it removes the oldest items until the bin is at about its maximum size. It can stay over that size, for example when the next item is large. If your bin is larger than 100 GB, the first start after the update can already remove the oldest items.
- In Settings, Recovery Bin shows how long it keeps files, its location and its size without a click. You can open the folder from there.
- If more than one drive has a bin, Settings lists each bin with its folder and size, and you can refresh, open or empty each one by itself.

### Google Drive

- You can pair a folder on this PC with a Google Drive folder. Choose it in Pairs or pass its folder ID on the command line. A settings backup can restore the pair if its Google Drive account is connected.
- Google Drive pairs are read-only in Google Drive: Sync Shark does not upload, rename or delete anything there. The app warns you before it adds the pair.
- When a previously synced file is deleted in Google Drive, its unchanged PC copy goes to the Recovery Bin. An edited PC copy stays on the PC.
- Google documents, shortcuts and files without a supported checksum do not sync. Items with the same name in one Google Drive folder wait until they have different names.
- If a Google Drive notice asks which version to use, it offers the Google Drive version, not the PC version. If you choose it, the PC version goes to the Recovery Bin. Removing a folder from the pair leaves Google Drive unchanged.
- For a Google Drive pair, Retry checks the whole pair before syncing the waiting items.

### Syncing

- If the pair’s PC folder becomes unavailable during a removal, Sync Shark stops that pass so the removal can continue when the folder is available again. A file it cannot safely remove stays in place.
- If Dropbox refuses a new folder name, waiting files in that folder show why. The notice for that Dropbox refusal names the rejected destination.
- If a folder rename changes only capital letters, new files below it wait until the rename finishes. A Dropbox edit made during a file rename is no longer treated as if the PC already had it.
- After an interrupted first sync, a PC file already found identical to its Dropbox copy is marked synced. A later PC edit is then treated as a change.
- If Sync Again missed a file, Sync Shark checks its contents before treating it as unchanged, even if its size and date match.
- If you set a folder to Not synced while a download or restore is getting ready to replace a file, Sync Shark checks again before replacing it. When a saved Dropbox version is chosen, an interruption while replacing the PC copy no longer makes Sync Shark treat that step as a deletion to send to Dropbox.
- A moved online-only file can show as synced again without downloading its contents, when they are still the same.
- If Dropbox treats two different names as the same, Sync Shark can show the refused name instead of leaving the change waiting.
- If Pause, Resume or Add Pair was saved successfully despite a reported database error, Sync Shark no longer says it failed.
- If a folder’s first sync is still running with Match exactly and this PC’s version winning, Use This PC’s Version asks you to try again after first sync finishes.
- When both sides already agree on a name’s capital letters, Sync Shark uses that spelling as the starting point for the next rename.
- Sync Shark can still show that a pair ran out of disk space or lost its account connection when the sync session ends.
- The connection screen shows why Sync Shark is stopping and no longer shows an old start failure after Sync Shark answers again. Starting again also clears the previous attempt’s answer.

### Speed

- When at least three eligible files are ready for upload, Sync Shark can send their contents together to Dropbox. This applies to nonempty files up to 80 KiB on their first try.

### Home

- During First Sync or Repair, Home shows which step is running, the count read on each side being checked, and elapsed time. During transfers, the activity card shows the direction, the number of files and, when available, overall progress through the plan. During First Sync or Repair, Home keeps the scan progress visible while a Dropbox read is waiting to retry. Home can keep showing overall sync progress across batches and Dropbox waits.
- Home explains when it is removing a folder because you unticked it or restoring a file from the Recovery Bin.
- In All Pairs, Home can show that a paused pair needs disk space, or that a pair with notices is paused until a stated time.

### Pairs and folder choices

- Changing a folder or account in the pair editor resets the first-sync choices. Filling in a side you had left blank keeps the choice you already made. Discard clears the draft choices.
- Pairs now shows and refreshes the sync status on each local pair card. A late reply to an earlier folder change no longer replaces the folder you are now editing.
- If a removal is already running inside a folder, Sync Shark won’t save a change that would keep the whole folder on the opposite side. The folder choices stay unchanged.
- If Sync Shark stopped before unlinking a removed pair with online-only files, the next start can finish removing its Windows link so the folder can be paired again.
- If you open a local pair from the tray or open its history from Explorer, Sync Shark asks about unsaved edits before switching back from another device.

### Ignore rules

- Use Settings > Ignore Rules to edit rules for all pairs. Each pair shows its own rules and the ones from Settings. Removing a rule asks for confirmation: files can sync again, and a deletion can remove an unchanged copy on the other side.
- The settings backup preview shows the ignore rules it will restore, or the rules it will add to restored pairs. Restoring settings keeps this PC’s name.

### Files

- In Files, New Folder is beside Upload Files and Upload Folder.
- Before deleting a folder in Files, Sync Shark checks that it still exists at the confirmed Dropbox path. Deleting a file requires its Dropbox version, including on the command line.

### Activity and notices

- Activity clears the read warning when it can read the page again, even if there are no rows to show.
- While viewing another device, Sync Shark shows when Dropbox has made it wait and when it will retry, if known. The pages refresh when more of that device’s history becomes available.

### Messages and command line

- Messages in the app, Setup and the command line are clearer.
- New commands include accounts list, settings ignores and settings bin-limit. ignores list marks inherited rules; ignores set edits only the pair’s own rules. For a Google Drive folder, pairs add and pairs account accept --parent-id.

### Setup

- Update Now starts Setup after the download is verified. If you have unsaved edits, Sync Shark asks about them before starting Setup.
- Windows uninstall now asks before removing Sync Shark. If you select “Also remove my app data from this PC”, it also removes your pairs, settings, history and logs, disconnects accounts and permanently deletes files from the Recovery Bin. Your synced files stay on this PC.

## Android 0.1.13

- If the sync service cannot start, Activity shows the problem and offers Retry instead of saying it is reading.
- Settings finishes counting the Recovery Bin even if a folder is removed during the count.
- Home updates the number of files transferring as it reads their progress, including when small uploads finish reading before a large one.
- When at least three eligible files are ready for upload, Sync Shark can send their contents together to Dropbox. This applies to nonempty files up to 80 KiB on their first try.
- Edit ignore rules for all pairs in Settings. Each pair shows the rules it inherits and its own rules. Save asks before a removal lets files sync again.
- Home, Pairs and Activity have a device button at the top. Choose another device there, and these pages show that device, and so does Notices when you open it there. Files and Settings do not change.
- A Windows PC with Sync Shark 0.4.115 or later is in the list once it has shared its activity through the same Dropbox account. Its pairs and notices need 0.4.116; before that you see only its activity. Android phones are not in the list yet.
- You can only look at another device, not change anything on it.
- When you choose a device, it is asked for its latest activity. Refresh behind the device button asks again.
- While another device is read for the first time, the page says that it is loading or that Dropbox is making it wait.
- The device button has a dot while another device is shown. Press and hold it to see the device's name and, if known, when its report last changed and its latest downloaded activity.
- Notices of another device shows only the ones that device sent, sometimes none, and says how many there are in all.
- A file or folder that you move or rename on the phone while Sync Shark is still reading other changes is no longer taken for a deletion.
- A folder that Sync Shark is not allowed to read is no longer taken for a file, so an ignore rule for file names no longer hides it.
- In Files, Delete is offered for a file only when its version in Dropbox is known.
- Starting a new first sync from a notice is skipped if the phone already shows that the pair has recovered.
- During a first sync or a Repair, Home shows how far the phone and Dropbox have been read, when the two are compared, and the time that has passed.
- With All Pairs chosen, Home shows for each busy pair what it is doing.
- When Sync Shark only looks through the phone for changes, Home says "Checking phone changes" instead of "Repair".
- If Activity cannot read the files that are syncing, its warning no longer goes at the next update of the page.
- In Settings, Bin on This Phone is now Recovery Bin: one group with the days that files are kept, where they are, and the size.
- Set a maximum size for the Recovery Bin in Settings, or leave it blank for no limit. It is 100 GB unless you change it.
- When Sync Shark starts, it removes the oldest items until the bin is at about its maximum size. It can stay over that size, for example when the next item is large. If your bin is larger than 100 GB, the first start after the update can already remove the oldest items.
- The size of the bin is shown without a tap. Tap it to count again.
- With large text, a path of only one name starts at its first word.
- Messages in Health Check, App Updates and other places are clearer.
- App Updates shows speed and time left only while the download runs.

## Android 0.1.12

- Action menus in the lists of pairs, notices, Activity entries and accounts open from the bottom, and long labels wrap.
- Large text has more room in screen titles and the Health Check card.
- The folder picker scrolls its path and hint with the list and starts each new folder at the top.
- You can change a single file's tick while only some folders are ticked, without moving the pair.
- If Sync Shark could not read a folder, Retry can pick up files moved there without uploading a second copy.
- Names ending in .syncshark-case that you chose yourself are kept.
- Activity keeps updating after you open folder history from the pair editor.
- Pages no longer have a subtitle. When Activity filters are on, press and hold the filter button to see the pair, period and kind of activity.
- On Home, the pair button shows a dot when you choose one of several pairs.
- In Files and on the folder pages, the path is one thin bar.
- Every entry in Home's pair picker has the pair sign.
- An older day chosen in Activity counts as a filter: the filter button has its dot, and press and hold shows the day.
- On Home, the exclamation mark button on the Sync Status card is grey while its notice count is unknown.
- When you delete many files in Dropbox at once, the phone should now remove them on the first try.
- The shared sync changes of 0.4.115 and 0.4.116.
- Already in 0.1.10, but not told then: when a file comes back in Dropbox, Sync Shark checks the copy in its bin before using it, and downloads the file if that copy cannot be used.

## 0.4.116

### Other devices

- Each device now also stores its pair folder names, their status and how many notices each pair has in "Sync Shark Activity"; anyone with access to that folder can read them. The notices themselves are stored up to a limit for each account, so a pair can have more notices than are listed.
- You choose a device at the top, like an account or a pair, and Home, Pairs, Notices and Activity show that device.
- Another device's pair says "Notices" or "Waiting for disk space" instead of "Needs attention".

### Syncing

- If you change a file and untick its folder at once, the change now reaches the side that keeps the folder before the other side's copy goes.
- A new file that takes the place of a synced folder is no longer replaced when a left-out item lies deeper in that folder in Dropbox.
- A new file that takes the place of a synced folder is no longer replaced when Dropbox keeps a subfolder of it for something that cannot be read, such as an online document.
- A file in a folder you have just unticked no longer comes back from the recovery bin.
- If you rename a file twice quickly, or a program saves by swapping files, Dropbox now keeps the file's history and links, except when a rename falls into the very moment in which Sync Shark looks at the file.
- Restoring a pair into another folder no longer adds it beside the same pair added meanwhile.
- An ignored notice stays ignored until its reason changes.
- After a start, each Dropbox account is asked for its sign-in once instead of twice before its first sync.
- If you change only the capitals of a name and rename the item again before Sync Shark has taken up the new capitals, Dropbox now gets one rename.
- If a stopped pair has recovered while Sync Shark asks whether to start it afresh, nothing is reset.

### Speed

- On Windows, the first look at a pair after a start reads the kept logs in larger pieces.
- When many files have notices, each refresh of their count reads far less.
- Large batches of changes are read from Sync Shark's database several times faster.
- The open window uses far less of the processor while nothing happens.

### Look

- The device choice is now a sign at the top of every page, beside the account choice, with a dot while another device is chosen.
- On Home, the pair choice shows the pairs sign.
- No page shows a second line under its title any more; the chosen device's name, report time, latest activity and folder are in the tip of the device sign.
- In Files, Delete is offered for a file only once its version in Dropbox is known.
- On Android, an older day in Activity counts as a filter, and the filter button has its dot.
- On Android, the bell on Home is grey while the number of notices is not known.

### Setup

- After each update, setup opens Sync Shark's window. If Windows refuses to start it, the update is installed all the same.
- If Windows refuses to move the program folder during an update because a file in it is open, setup now asks whether to retry or cancel. A silent setup cannot ask and ends with the error.

## 0.4.115

### Other devices

- On Windows, Activity can now show the history of your other devices: choose one under Device at the top. A device that uses the same Dropbox account appears there once it runs a version with this feature.
- For this, each such device keeps its history in a new folder, Sync Shark Activity, in your Dropbox. No pair syncs this folder. It shows as the last ignore rule of every pair, greyed out.
- You can give this device the name that your other devices show, in Settings > General or with `settings device-name --name`. On the command line, `activity --account <id> --device <id>` reads another device's history; `devices list` shows the IDs.

### Syncing

- On Windows, if you move a folder into an excluded folder or give it an ignored name, or move files there while Sync Shark is closed, Sync Shark tries to download each online-only file at its new location before deleting its Dropbox copy and shows a notice if the download fails.
- On Windows, new and moved files now sync while Sync Shark is running even if the pair folder is reached through a link to a parent folder.
- On Windows, if Sync Shark is refused access to a pair folder while it is running, only that pair waits, with a notice, and it goes on by itself once the folder can be read again. Other pairs on the same drive keep syncing.
- A file or folder you save under the name of an ignored item no longer deletes that item in Dropbox. It waits with a notice.
- When a file in Dropbox replaces a folder with an excluded item in a subfolder, the synced files of that subfolder now go to the recovery bin too.
- If a file in Dropbox belongs in a folder and this device has a file with that folder's name, the download waits until the name is free.
- If you save a change to the folder choices or ignore rules while Sync Shark is working, deletions and replacements it had planned but not started are decided again with your new choices.
- When you rename a folder and the other side has a file with its old name, the folder's exclusions and waiting first sync go with it. When you rename the file, they stay with the folder.
- If a file left out of sync is moved onto the name of a file that Sync Shark could not read, it stays left out.
- On Windows, a file left out of sync also stays left out when you rename it and its old name can no longer be read.
- When the last kept item in the old copy of a moved folder is deleted, sync goes on with that folder.
- If Sync Shark is refused when it follows a folder move from Dropbox, the original folder stays as it is until the move succeeds, also when the folder above it was deleted.
- When another device changes only the capitals of a name, this device takes the new capitals and no longer changes them back in Dropbox.
- If you delete a file or folder and put it back while Sync Shark is still busy uploading, it keeps its version history and shared links in Dropbox.
- A file that you move while Dropbox is still sending a long list of changes is less often taken for a deletion.
- On Windows, a file that a program is still writing is read once that program has closed it.
- On Windows, when the record of changes on the PC cannot be read to its end, other changes go on syncing. Deletions in Dropbox and the deletion, replacement or move of whole folders wait until it can be read.
- If a notice or a scan that is still to come cannot be saved, the pair tries again by itself instead of stopping.

### Folder choices and settings

- On Windows, after picking two folders you can go on changing single ticks. This may need a folder listing. Further clicks while it loads are ignored, and a failed listing shows an error without changing the ticks.
- On Windows, if you untick the second folder again, the pair keeps its original folder. As with every untick, that folder then stays only on the side where you unticked it.
- On Windows, when a folder that you kept on one side has come back on the other, a click on it changes what you see and is kept until you save.
- On Windows, Settings > General > Start with Windows now has one switch for sync and one for the tray icon. Turn on Sync to have it run after a restart. `settings start-with-windows` sets the same two switches on the command line.
- On Windows, the tray icon now connects by itself when Windows starts it before sync.
- On Windows, an old start entry of the tray icon no longer opens the window after sign-in.

### Files and Activity

- On Windows, "Search Activity by Name" in Files opens Activity with the name of the selected file.

### Messages and command line

- Error messages no longer show internal words or database text. The log keeps the exact error.
- The command line now refuses five more Dropbox batch commands that are over Dropbox's limits, before sending the batch.

## Android 0.1.11

- A notice that asks which version to keep lets you choose this phone's version or Dropbox's in the notice itself.
- Folder choices can still be changed in the Save window; if the folders changed meanwhile, nothing is saved and the page asks for a review.
- Home and Pairs say when Sync Shark waits for storage, and Home opens the storage settings.
- An open list of notices is up to date again after an action.
- Every pair shows as its last ignore rule, greyed out, that folders named Sync Shark Activity are never synced.
- The shared sync changes of 0.4.114.
- Known: a folder with a backslash in its name cannot be saved in the folder choices; some long menu entries and paths are cut off at large text.

## 0.4.114

### Syncing

- When a file in Dropbox takes the name of a folder on this device with something left out in it, unchanged files deleted in Dropbox can now go to Sync Shark's bin without waiting for the folder to go.
- New files and edits in that folder stay on this device while the Dropbox file waits, even during a first sync.
- The notice about a file and a folder sharing a name clears when either name goes away.
- Before following a folder deletion from Dropbox, Sync Shark checks the latest saved rules for files left out on this device.
- A renamed file takes only its own sync rule with it. A renamed folder still takes the rules for its contents. This does not undo rules moved by older versions.
- If a folder is deleted in Dropbox and Sync Shark cannot read something in it that Dropbox had, it waits before putting the folder back in Dropbox. A skipped link and old records beneath it do not make Sync Shark wait.
- When you rename a folder on this device, Sync Shark can now move it as a whole in Dropbox even if files were added or edited there. If edited files go along, a notice can tell you.
- After Dropbox asks it to slow down, Sync Shark waits for several successful transfers before allowing one more at a time.
- On Windows and Android, replacing a file no longer recreates its old folder if you renamed the folder before the replacement started.
- If a file that synced before could not be compared when you turned its folder back on with Respect deletes, and its two versions differ, Sync Shark keeps both until you choose one. Editing a copy does not settle the choice. Deleting one can delete both.
- When you move a folder, items left out of sync keep their exclusions at the old location too. A different item with the same name there can also be left out.
- When only one subfolder is included at each level, Sync Shark can skip listing the contents of the other folders in Dropbox during a partial scan.
- Folders named “Sync Shark Activity” are always left out of sync. That name alone does not stop a file from syncing.
- On Windows, while Sync Shark is running, it tries to download one of its online-only files before the file is moved to an excluded folder or an ignored name. If that download fails, the move is refused. If you move a whole folder there, the online-only files in it are not downloaded first.
- On Windows and Android, Sync Shark checks the download destination before clearing space in the recovery bin.
- On Windows, a missing pair folder is checked again even if there was no room to save its notice.
- When you save a file left out of sync, its replacement and the backup made by the editor can both stay out of sync.
- Editing a file at its new location no longer brings back its old folder choice.
- On Windows, if the record of changes on the PC is lost but the place in Dropbox is still known, Sync Shark can check the PC again and ask Dropbox only for changes.
- On Windows, Sync Shark no longer opens an online-only file for reading before it checks the version and the available space.
- If Sync Shark cannot write Activity, the pair waits and tries again before syncing more changes.
- If Sync Shark temporarily cannot open its database at startup, it retries instead of making you restart the app.
- On Android, Home and Pairs say when Sync Shark is waiting for storage.
- If a timed pause cannot end because the device is full, the pair shows that it is waiting for space.
- On Android, when a notice asks which version to keep, you can choose this device's version or Dropbox's.

### Folder choices and settings

- On Android, you can change folder choices in the Save window. If the folders changed in the meantime, nothing is saved and the page asks you to review your selections.
- When you choose Match exactly to sync again, the Save window warns that files added before it finishes can go to the recovery bin.
- On Windows, you can change folder choices in the Save window and see the list update before you confirm.
- Save now shows how many files are waiting to sync only when you choose Not synced. If a file cannot sync before a copy is removed, the message explains that existing copies stay in place.
- If saving settings and recovering them both fail, the log now keeps the original save error.
- On Android, Home can open storage settings even while a pair is waiting for space to end a timed pause.

### Accounts

- On Windows, you can connect a Google Drive account and browse its folders. Nothing in Google Drive syncs yet.

## Android 0.1.10

- New Files page: upload, download, search, rename, move, copy, delete, share links, earlier versions, previews.
- New look: Home, Pairs, Activity, Notices and Settings; failures are explained in plain words.
- The notification says what sync does and can pause or resume all pairs.
- The shared sync changes of 0.4.113.
- After this update 0.1.9 can no longer read the app's data.

## 0.4.113

### Syncing

- When both versions of a file changed and their times do not tell which is newer, Dropbox's version is kept and this device's version goes to Sync Shark's bin first. In a first sync, files of the same size without usable times are compared by content before that.
- When both sides changed and one has a file where the other has a folder of the same name, Dropbox's item is kept and this device's item goes to the bin first. A first sync does the same, unless your choice for it decides. When only one side changed, that change counts, as always.
- When a synced folder becomes a file in Dropbox, the folder on this device goes to the bin with its new and edited files, and a notice says so if there were any. Before, such a file kept the folder in place with a notice.
- When a synced folder becomes a file on this device while something in it is new or edited in Dropbox, the file goes to the bin with a notice and the folder comes back with all that Dropbox has in it. Before, both stayed as they were with a notice. While that folder syncs again with "this device wins" or "copy only", it can still be so.
- If the bin cannot take an item that lost such a conflict, the item stays and a notice says so. Of a folder, some files can already be in the bin.
- "Newest wins" now allows for a wrong clock on this device. Edits made within a few seconds of each other, or around a change of the clock, can still go the wrong way.
- On Windows, a file or folder that you move to a place where it cannot be read is no longer deleted in Dropbox. It is moved there once it can be read.
- If you move something into a folder that cannot be opened, it can be deleted in Dropbox. It stays on this device and is uploaded again once that folder can be opened.
- A link, or an online-only file of another cloud, that you rename or move stays in Dropbox under its old name until you change it.
- A folder that could not be opened for a while is no longer taken for another one, and its files are not deleted in Dropbox.
- When a folder that could not be opened was replaced by another one, the files in the new one sync once it can be opened.
- What you delete in a folder while it cannot be opened is deleted in Dropbox too, once the folder can be opened again. On Windows, something in it has to change first; on Android, the folder itself, for example its permissions.
- When you rename a folder and also move something else into it, the folder is still moved in one step on the other side, if nothing in it changed there.
- When you rename a folder and something else takes its old name at once, its files are moved in Dropbox and keep their older versions. In rare cases they are still deleted there and uploaded again.
- A file that you move is no longer deleted in Dropbox, alone or with its old folder, before it is there under its new name.
- On Windows, a synced file or folder that you move into a folder made at the same moment is moved in Dropbox too, and keeps its history there.
- The files of a folder that you move no longer go to the bin for a time. A file that is deleted, moved or renamed in Dropbox at that very moment can stay on this device until the next full Repair.
- While one file is uploaded by itself, other folder pairs of the same Dropbox account can go on changing things in Dropbox.
- When a large upload is interrupted or a file keeps growing, the finished files sent together with it no longer wait for it.
- When the connection breaks for a short time during the upload of a file above 150 MiB, the upload goes on from the part that Dropbox has. A break in the first part, and in some cases in the last one, still starts it again.
- A large file that another program changes while it is being uploaded is sent again as a whole.
- On Windows, other programs can save, rename and delete a file that is waiting to be uploaded. While it is being sent, Windows can still refuse that.
- A synced folder that you delete on this device during a first sync is deleted in Dropbox in one step, if nothing in it changed there.
- A folder deleted in Dropbox no longer comes back empty when a file in it only had a new date on this device. In the first sync of a whole pair with "Respect deletes", it no longer stays behind empty.
- A folder that you delete on one side is deleted on the other side too when an ignored item in it could not be read before you ignored it. Before, the folder came back empty.
- When you remove an ignore rule while a folder pair is stopped by an error or its account is disconnected, the files that the rule hid sync once the pair runs again.
- Just before Sync Shark deletes a folder in Dropbox, it checks again that the same folder is still in the same place.
- When a file arrives in a folder at the moment the folder is removed from this device, the file stays or goes to the bin with the folder.
- A folder deleted in Dropbox goes to the bin without its files being read first when their size and time are unchanged. Other files are checked, and an edited file is kept and uploaded.
- Cancelling a removal also stops a deletion that is still waiting to be sent to Dropbox.
- A deletion in Dropbox that is interrupted, because the connection drops, an answer is lost or Dropbox is busy, is finished later by itself.
- One item that cannot be synced, for example because of its name, no longer stops its folder pair or the other pairs on its drive. It gets a notice and everything else syncs.
- On Windows, one online-only file that cannot be opened, or whose name Windows refuses, no longer keeps its folder pair from starting.
- A synced item that you rename to a name the other side cannot use is no longer deleted there.
- A file that is renamed in Dropbox to a name your device cannot use stays on the device for as long as Dropbox has it, and goes to the bin when it is deleted there.
- A rename or move that is refused or has to wait is no longer tried again without a pause.
- A file that could not be read is looked at again at each try and syncs once it can be read. A new version of a file starts without the failed tries of the old one.
- On Windows, an online-only file that could not be read is put back, and no longer deleted in Dropbox, when Windows has removed it or lost the folder pair's registration.
- On Windows, an online-only file that has to be uploaded, for example because Dropbox no longer has it, is downloaded first and then uploaded.
- On Windows, a file you keep on this PC is replaced by a new version only once that version has arrived completely, and not while another program is reading it. Activity shows one download for it.
- On Windows, Dropbox changes keep arriving while Windows cannot say where its list of file changes ends. Deletions in Dropbox and changes that delete, move or replace a whole folder wait until then.
- On Windows, when reading the recent file changes fails, Sync Shark tries the same read again before it scans the folder on the PC.
- On Windows, when Windows has lost the record of changes for a folder pair, Sync Shark scans the folder on the PC and no longer lists the whole Dropbox folder too. Pairs with online-only files are still compared in full.
- On Windows, the folder pair stops with a notice when its drive was put back to an earlier state and Windows' list of file changes shows it.
- When Dropbox asks Sync Shark to slow down, the folder pair no longer starts over. It waits as long as Dropbox says and goes on.
- When your Dropbox account moves to another space, for example because you join a team, its folder pairs stop and a notice tells you to reconnect the account.
- After you reconnect that account, a folder pair whose Dropbox folder is still the same compares everything once and goes on by itself. If it is another folder, you are asked.
- When one folder pair cannot start, it is switched off and shows why, and the other pairs start.
- When the end of a timed pause cannot be saved, for example because the disk is full, Sync Shark tries again by itself, and the folder pair goes on syncing once it is saved.
- On Windows, when a drive is full, the bin deletes its oldest files to make room for a download, but only when that makes enough room. A download that does not fit gets a notice.
- When Sync Shark stops in the middle of a conflict between a file and a folder of the same name, the one that won is no longer deleted at the next start.
- When a folder pair is paused or Sync Shark stops while large files are still downloading, the files that are already finished keep their conflict notices and are not compared again.
- When a folder pair is paused or Sync Shark stops while the files of a deleted folder go to the bin one by one, a file that is already there is taken back from the bin, not downloaded, when it comes back to Dropbox.
- On Windows, Sync Shark less often keeps you from renaming, moving or deleting a folder inside a folder pair while it lists that folder.
- On Windows, files that already match on both sides get their Explorer tick several at a time, no longer one after the other.

### Folders and ticks

- The seven kinds of helper files that Sync Shark always left out without showing it (.DS_Store, .dropbox, .dropbox.attr, desktop.ini, thumbs.db and names that start with ~$ or .~) now stand as ignore rules in every folder pair, new and existing, and you can remove them. Nothing new syncs unless you do. An older version of Sync Shark cannot read the settings or a backup that this one saved.
- A file or folder you left out stays left out when you rename or move it, also while Sync Shark is busy or closed and when something else takes its old name.
- When you rename a folder and make a new one with its old name, a file or folder in it that you left out is no longer deleted or changed on the other side.
- When you rename a folder that holds something you left out, the folder is renamed on the other side in one step, with the left-out item in it. Before, the old folder could stay there or come back.
- A file that you renamed to the name of a left-out item and back, and then ticked again, is uploaded again. It no longer goes to the bin.
- What takes the old name of a left-out item now syncs at once, with everything in it. If the other side still has the left-out item under that name, the name stays left out.
- Saving folder ticks does what the ticks on the screen say, whichever you clicked first.
- The question before a Save gives a number of files only for what it removes or copies itself, counted on the side that it takes them from. A single file counts as one.
- When you tick only part of a folder that did not sync, the rest of it stays as it was, and nothing of it is copied and removed again. What you add to the folder later syncs, also when you ticked an item on one side only. The question before the Save shows each item with the state it has now and its new one.
- Ticking a folder ticks everything in it, and unticking it unticks everything.
- The top folder of a pair shows a dash as soon as something in it is unticked. A click on the dash ticks everything on that side.
- Ticking a left-out file or folder that only one side has syncs it.
- A new folder pair no longer leaves out an item only because just one side has it. Your ignore rules, and on Windows what Dropbox's own app ignores, are still left out.
- On Windows, a new folder pair leaves out what Dropbox's own app was told to ignore. You can tick it later.
- When you untick a folder on one side while something in it still has to sync, it syncs first and the other copy goes after that. Until then you can tick it again.
- Before you save a folder as "Not synced", the question says how many changes in it have not synced yet. They are not synced then, and the files stay where they are.
- On Windows, unticking a folder on the PC no longer makes you wait for its online-only files. They are marked "Always keep on this PC" and downloaded in the background. A file that cannot be downloaded stays in Dropbox.
- When you keep an item on one side only, the other copy is taken away only while both sides have the same version. A copy that differs stays and is reported. The copy on the side you keep always stays.
- While a folder is still being taken off one side, its ticks cannot be changed, and a sentence says so.
- A removal that has started goes on until it is done, also when you tick the folder above it or set that folder to "Not synced".
- A folder that you tick again right after its copy was taken off one side is copied back without a question. Before, a question could come up, and one of its answers deleted the copy you had kept.
- A folder kept on one side only no longer asks which side wins when you tick it again, also when something appeared on its other side: files that only one side has are copied to the other, and of a file that differs the newest version wins.
- A file that a program has open no longer holds up the rest when its folder is taken off the PC. It stays and is reported.
- From the moment you save a folder as "Not synced", nothing new in it is sent, downloaded or deleted. A removal in it that has already started is still finished.
- A file that still waits for its upload or download when you leave its folder out is no longer uploaded or downloaded. A file that is being sent or received at that moment can still be finished. A waiting file that Sync Shark takes back from its bin, or that you chose to keep on this device, can still come.
- While a folder is in its first sync, or syncs again, what you edit, rename or delete there goes to the other side like any other change if the item has already synced.
- During a first sync with "Respect deletes", a new file under the name of one you just moved or deleted stays and goes to Dropbox.
- With "Respect deletes", a file that only this device has is uploaded as new, with a notice, when Dropbox refuses for good to give the history of its name.
- When a folder syncs again with "Keep everything", a file that you deleted on one side meanwhile is copied back.
- When a folder syncs again with "Match exactly", the copies on the side you chose stay and are copied back. What only the other side has is removed: from this device to the bin, or from Dropbox.
- When a folder syncs again with "Match exactly" and, after its scan, a file in it becomes a folder or a folder becomes a file on the side that does not win, that change now goes to the other side. Until now the new item was deleted.
- When several folders sync again in one Save, each keeps the choice made for it.
- A folder that you tick again and that cannot be opened on this device is skipped with a notice and no longer stops its pair. When Dropbox cannot list it, the pair can still wait.
- When you turn a folder back on with "Respect deletes", Sync Shark may be unable to read or watch that folder or a folder inside it, or to read an individual file. For affected files that were in sync before you turned the folder off, your choice of winning side does not apply. When syncing resumes, the version edited since the last sync wins. If both changed, the newer version wins, or Dropbox wins if the times are equal or unreliable. A replaced copy goes to the recovery bin on this device or stays in Dropbox history for as long as Dropbox keeps it.
- The first-sync choices say in plain words which files are copied, which are removed and how "Newest wins" decides.
- On Windows, creating or moving a pair asks about the first sync and your folder ticks in one box, which says what your choices will do.
- The question before a folder is removed names the folder and says where to look for removed copies.
- A Save whose ticks change nothing no longer asks you to confirm folder changes.
- When the folders of a pair were changed elsewhere before you save its ticks, the app says so.
- While a Save or a removal lists or downloads a folder, you can go on working with other folder pairs.
- A folder pair with the same account and the same two folders as another one is refused as "Already paired". Pairs that overlap can still be added.
- On Windows, Sync Shark asks before it downloads online-only files because you add a pair around them, move their pair or start a new first sync. The question says how many files there are and their size. On the command line, --download agrees.
- A new pair is suggested as "New pair 2", "New pair 3" and so on when "New pair" is taken.
- A Dropbox folder whose name Windows refuses, such as "Notes: 2024", can be chosen for a folder pair.
- A Dropbox folder whose name is only a blank character can be opened in the folder tree and left out.
- Changing whether new files are online-only no longer scans the whole pair.
- The two actions for a changed pair folder are now called "Accept Folders and Keep History…" and "Accept Folders and Start a New First Sync…".
- On Windows, choosing a folder for a pair takes that folder, also when only one item in it is ticked.
- On Windows, the pair editor says why a Save failed or why a folder cannot be chosen now, and keeps your changes.
- On Windows, a folder that cannot be read in Dropbox no longer marks the folder on the PC as failed.
- On Windows, the search for a Dropbox folder starts when you press Enter.
- On Windows, the pair editor says "Choose PC Folder" and "File or Folder Rule", and "Common Rules" is an icon.
- On Windows, accepting or resetting a pair's folders does nothing when they were changed elsewhere while the question was open.
- On Windows, a folder that needs more room than the question before a Save has can be scrolled to its last line.

### Notices

- On Windows and Android, a notice that Dropbox's version was used after a conflict can put this device's version back with "Use This PC's Version" or "Use This Phone's Version". The Dropbox version goes to the bin, unless it was online-only. This works while this device's version is still in the bin and the file has not changed since. Older notices do not offer it.
- On Android, many notices show a short reason in the list. Tap one to read the whole text; the menu of its row has all its actions.
- "Retry" on a folder or item that could not be read now looks into that one folder or item again, on both sides.
- "Retry" tries at once, also when the whole pair or its drive is waiting for the next try, and it starts a pair that has stopped with a problem.
- "Retry" is grey while its folder pair is paused, waits for the network or has stopped because its drive was restored.
- On Windows, a notice about a changed pair folder offers the two actions that resolve it.
- On Windows, the path of a notice about a name that Windows cannot use opens the item's folder on dropbox.com.
- On Windows and Android, "Exclude", "Keep in Dropbox Only" and "Keep Not Synced" work on notices of several reasons and several folder pairs at once, when all of them allow it.
- When a folder pair gets other folders after your click, an action on one of its notices that changes what syncs, such as "Exclude", is refused.
- On Windows, an action on one notice no longer hides the error of another.
- On Windows, a file you chose to always ignore can no longer be deleted for good from an old notice.
- A notice about which version won a conflict no longer disappears at once by itself.
- A conflict notice no longer says that an online-only file is in the bin.
- When an item is renamed to a name the other side cannot use and something else takes its old name, the new name gets its own notice.
- What you left out no longer shows a notice that it could not be read or was skipped.
- A notice that a file could not be read goes away when you delete the file.
- When an ignore rule covers an item that could not be read, its notice goes away with the next complete scan of the pair. It stays while the other side has an item of the same name that the rule does not cover. Items below a folder that could not be read keep their notice. Adding a rule to a pair that is syncing starts that scan.
- The notice that a Dropbox account is not connected goes away when you connect it again.
- The notice that a pair's Dropbox folder was replaced stays when Sync Shark starts while the folder on the PC cannot be read.
- When a file from Dropbox replaces a folder and something in the folder cannot go yet, the notice names that item.
- When Sync Shark cannot tell whether a rename from a notice was done, it says that it is unconfirmed.
- The notice about a download with the wrong version says that sync tries again by itself.
- A notice about a name no longer says that you renamed the item in Dropbox when you did it on the device.
- When Dropbox refuses something, the notice says why. When Dropbox is full, it says that sync tries again once there is space.
- A file that cannot free its space now shows the reason.
- When the notices of one folder pair cannot be read, those of the other pairs are still shown.
- The notice that stopped a pair now counts on the Notices page and can be chosen in its filter.
- On Windows, Notices says when stopped drives or preserved saves cannot be read.
- Notices say where ignored notices are, and when a filter hides everything.
- The question before a file is deleted permanently names its full path.
- On Android, an item whose name the phone cannot use, for example because it is too long, can be renamed in Dropbox from its notice.
- On Android, the notice about a link in a synced folder calls it a link, no longer an item that could not be read.
- On Windows and Android, when all notices you chose are gone before the question, the app says so.

### Home, Pairs and Activity

- "Sync Now" is now "Repair", and "Sync All Now" is "Repair All".
- Many buttons and menu entries are now written in title case, and more of them have the same text on Windows and Android.
- A pair that is red only for its open notices says "Notices", no longer "Needs attention".
- Home names the file that a pair waits for, or the folder that could not be read and on which side.
- When a file comes back from the bin, Home shows it as a move on this device, no longer at times as a rename.
- When Dropbox asks Sync Shark to slow down, Home says "Dropbox is busy. Sync Shark tries again by itself."
- In Activity, a running AutoSync says since when it watches, and a completed run shows only its totals.
- When you scroll back from older finished rows to the newest rows in Activity, a sync that started and was paused meanwhile is now shown; past files in progress alone, it can still be missing. If Sync Shark cannot list the logs at that moment, Activity says so and "Retry" opens the list again.
- A finished sync or Repair in Activity names only what happened, failures first, or says "No changes".
- When a folder pair is stopped during an upload, the uploads that Dropbox has already confirmed are shown in Activity and count as synced.
- "Cancel" is no longer offered for a Repair that Sync Shark would have to start again at once.
- A Repair that you started can now also be cancelled while the first sync of a folder pair is still going on. The first sync then goes on as if you had not started the Repair. While Sync Shark makes the first scan that a new pair needs, there is still no Cancel.
- A Repair that you cancelled is shown as "Cancelled" in the tray menu, no longer as "Failed".
- Names with a colon are shown in full in Activity.
- The note about history that could not be read no longer names "Retry" where there is none.
- An account without a readable name shows its ID, so two such accounts can be told apart.
- On Windows, Home starts on "All Pairs" when you have more than one pair.
- On Windows, Home counts past a damaged log, shows its good lines and reads it again by itself.
- On Windows, Activity shows new rows of every chosen pair and of a running sync by itself. When one log cannot be read, the others go on, and "Retry" reads that log again.
- On Windows, the details of a run no longer open beside an empty list while Sync Shark is not running.
- On Windows, the details of a failed move in Activity say "Move".
- On Windows, when the search index of a log cannot be written, Activity searches that log directly until Sync Shark restarts.
- On Windows, "Repair" is grey while its folder pair is paused.
- On Windows, Home shows a question mark when the number of open notices is not known.
- On Windows, Home shows a question mark instead of 0 for the changes when it could not read any of their history and has no earlier numbers to show.
- On Windows, the open tray window follows new notices, the new day and the pair you filter by.
- On Windows, the tray menu no longer shows "Not available yet" under every pair.
- On Windows, the tray icon stays sharp when the screen scaling changes.
- On Windows, opening Sync Shark from the tray shows the page you last had open, no longer always Pairs.
- On Windows, the "Check again" button is gone, because the window reads again by itself.
- On Windows, the app says when the start failed and offers to start again. When you open it a second time on a busy PC, it waits for the answer of the open app and no longer calls a slow answer a failure.
- On Windows, a technical failure is said in plain words, and its details are in the log.
- On Windows, clickable paths have the colour of the other text, and marked rows in high contrast use the text colour that Windows has for them. A name you are typing stays open while you use its menu or another program, and the details stay open while you scroll the list.
- On Home, the number of moved or removed items has a thousands separator. The question before a change of folder ticks says "1 file", no longer "1 files".

### Files

- Files shows which items failed, and the others go on. On Windows, moving or copying items into one of themselves is still refused as a whole, and Files does not say why.
- When Sync Shark was not running, the items of an action count as failed and can be tried again, as do the items that a cancelled "Retry" had not reached. Other items that were not sent, because you cancelled or an answer was lost, count as cancelled; an item whose own answer was lost counts as unknown.
- On Windows, "Retry" asks again before it repeats a delete or restore.
- On Windows, the list stays in place after an action, and an item that is gone leaves the search results.
- On Windows, a file that Windows cannot open no longer closes Sync Shark.
- On Windows, the details of a file can be scrolled.
- On Windows, pictures and icons that could not be loaded are no longer asked for at each scroll.
- On Windows, the totals of an action begin with the word on its button.
- "Preview" is no longer offered on a folder whose name ends like a file type.
- Files says "All Accounts", as Home says "All Pairs".
- When Sync Shark is stopped during a download from the Files page, its next start deletes the unfinished file.
- On Windows and Android, "Copy Link" counts a link as completed only once it is on the clipboard. When the clipboard refuses, the items count as failed, and "Retry" copies all their links together.

### Settings, accounts and updates

- Settings has a Backup section. "Save Backup" keeps a copy of your pairs and settings; "Restore" shows what a copy holds, then brings back exactly that: its settings, the missing pairs and, on Windows, the missing Dropbox drives. Existing pairs are not changed, and files found on only one side are kept.
- Only one backup or restore runs at a time.
- A copy from Windows can be restored on the phone and the other way round. A pair whose folder is missing asks for one.
- On Windows, the first setup asks for administrator approval when something still needs it. Without it, everything except the Explorer menu is installed, and you can approve later in Settings.
- On Windows, the list of themes shows "AMOLED" and "High contrast" instead of internal names.
- On Windows, "Disconnect" asks before it disconnects a Dropbox account.
- For a Dropbox team account, the used space belongs to the total that is shown beside it.
- Emptying the bin permanently deletes what is in it when Sync Shark lists it, right after you confirm. A version that arrives later stays; one that arrives before the bin is listed is deleted too.
- Emptying the bin no longer touches the "Recycle Bin" folder on removable drives.
- The size of the bin is shown in a unit that fits it, such as KB, MB or GB.
- A settings file from a newer version of Sync Shark is called newer, no longer unreadable.
- On Windows, a settings file that holds the phone's choice for mobile data is accepted, and the choice stays in the file.
- When the settings cannot be saved, the earlier ones stay. When Sync Shark is stopped while it saves them, its next start brings back the settings that match your folder pairs, or says that it cannot.
- When the database was lost and you add a folder pair again, its old definition is removed from the settings and from later backups.
- When the disk is full, Sync Shark says so when it opens, saves or copies its database.
- A database made by a version older than 0.4.64 is refused as unsupported.
- On Windows, the files of a finished, failed or interrupted update are deleted when the app starts. Files that are still in use stay until a later start.
- On Windows, setup reads the database last when it checks the backup. This can make the first start after an update faster.
- On Windows, setup shows its errors and warnings in a message and stops when it cannot read the installed version. After a failed attempt it removes what it unpacked, or names the folder that it has to leave behind.
- On Windows, the app writes the details of a failure to a new log at each start, and they are part of "Export Diagnostics".
- On Windows, the question to try again after settings could not be saved is titled "Sync Shark".

### Dropbox drive on Windows

- In Settings, the letter and the name of a Dropbox drive can be changed only while the drive is off.
- A folder on the drive opens without starting its list again each time something changes in another folder.
- A program can still save or delete a file that is renamed while the program has it open.
- A program can no longer delete a folder on the drive that still holds something.
- A file that was kept on the PC but not uploaded is listed in Notices also when its place in Dropbox could not be recorded. If the note that Sync Shark keeps beside such a file cannot be read, the file is not listed.
- When the drive cannot start, the app shows the reason. Quitting Sync Shark ends a download of the drive support; once Windows is installing it, quitting waits until that has finished.
- Switching off the drive also removes its name from File Explorer.

### Command line and log

- `settings save` and `settings restore` save and restore a copy of your pairs and settings. `settings restore` starts at once, without showing what the copy holds. For a pair whose folder is missing, run it again with `--pair` and `--local`.
- `diagnostics export` saves the logs to a text file in Downloads and prints its path.
- `setup approve` asks again for the administrator approval of setup.
- `notices use-this-version` puts this PC's version back after a conflict, as long as that version is still in the bin and the file has not changed since.
- `logs` shows when a run started and ended, how long it took and what it did.
- `dropbox api` reports a refusal by Dropbox as refused, with exit code 2 instead of 1.
- `settings theme` and `settings status-icons` take only the spellings that the help lists, such as `high-contrast`.
- Failures are explained in a sentence, also when the online-only files of a pair cannot be downloaded before it is removed.
- An ignore rule with a misspelled type is refused.
- After a pair is removed, the command line says that your files were not deleted.
- A name with a line break or another control character stays on one line.
- The line below a notice names `retry` only where the notice offers it.
- Ctrl+C ends `activity` and `drives list` while they wait.
- The log says more about unconfirmed changes in Dropbox, waits and refused commands. It also notes where you go in Files, without the names of folders and accounts; other lines of the log can hold the paths of your files.
- On Windows, the log also notes when you press a button that only reads, such as "Refresh Account" or "Retry", without the name of an account or folder.

### Android

- The new Files page shows what is in your Dropbox, with small pictures, and follows changes there.
- In Files you can upload files or a folder, download to a folder that you choose, search, rename, move, copy, delete and share links.
- Back in Files returns to the place where you were before, and the menu of the page goes forward again.
- Files shows the versions that Dropbox keeps of a file. You can download each of them or make it the current one.
- "Load preview" shows the first page of a document or plays a video.
- A pin on the Files page lets its top part slide away while you scroll down.
- The notification says what sync is doing, and a tap opens Sync Shark. When you have pairs, it offers "Pause All" or "Resume All", also for pairs that you paused one by one, and says when that failed or could not be confirmed. "Quit" stops syncing until you open the app again.
- The notification changes at most once every five seconds.
- The notification shows the Sync Shark fin with the sign of what sync is doing, and the fin in the icon style you chose when you open it.
- On Honor phones, sync can show as "Working" in the pill at the top of the screen and on the lock screen. This starts on; "Show sync in Magic Capsule" in Settings turns it off, and a backup keeps your choice.
- Home has a new status card that says what each pair is doing, pauses or resumes the chosen pair and opens the notices. Folders are now on Pairs, and the last sync is in Health Check.
- Home and Activity show the files that are syncing now, and how much of a file is done when its size is known. On Home, "Retry in N s" counts down.
- During a first sync, Home counts "files and folders checked".
- Home shows "?" when the number of open notices is not known.
- When a log cannot be read or is damaged, Home still counts the rest, says that the numbers are partial and reads that log again by itself.
- Home no longer has "Sync Now". "Repair" and "Cancel Repair" are in the menu of each pair on Pairs.
- Pairs shows the status and both folders of each pair, in the order of the names of the pairs.
- Pairs has "Repair All", and the menu of a pair copies its folder and its Dropbox link, opens it on dropbox.com and starts a new pair from it.
- Settings can pause all pairs for 30 minutes, until tomorrow or until you resume.
- A timed pause ends at the time that its choice named.
- The pair editor has one main button at the bottom, a card for each side and a list of ignore rules with common rules to add.
- The question before a pair is created or moved names what will be removed.
- Choosing a folder looks the same for the phone and for Dropbox. A folder that cannot be read says why and offers "Retry", and a search starts when you press search.
- The pair editor and the folder choosers no longer build every row of a folder with thousands of items before they show it.
- Starting a new first sync of a pair from a notice, and ticking a folder again that was left out on both sides, ask who wins and what happens to files on one side. "Sync Again" on a notice no longer asks.
- When you move a folder and another one takes its old name, its files are now moved in Dropbox too where that is possible, instead of being sent again. Files moved that way keep their links and history.
- Unsaved ticks and choices are kept after a cancelled Save or when the page is rebuilt, and "Discard Changes" sets all of them back.
- When a pair was changed elsewhere while its page was open, the page shows the pair as it is now and says why.
- The tick on the top folder of a pair works again as soon as you take back an unsaved name.
- The list on the Exclusions tab shows what the Save will do to a folder when you changed a folder above it.
- Choosing "Apply" for a folder on the Exclusions tab without changing its state no longer drops the ticks you made inside it.
- A folder that joins the sync again starts with the usual first-sync choices, also when the page stayed open after an earlier save.
- Changes made while a pair is being saved are held off, and a second press on Save no longer creates the pair twice.
- Activity has a heading for each day, one row for equal waits, the reason on a failed row and a way back to the latest day.
- The search in Activity takes some spellings as different. For example, "ss" no longer finds "ß".
- "Check again" in Activity is now "Retry", and the app-private bin is called "bin".
- A log that cannot be read no longer keeps new rows of the other pairs out of Activity, and removing a pair no longer leaves Activity on its runs.
- The last page of Activity no longer goes blank when the status of a folder pair changes.
- "Always Ignore This File" and "Always Ignore This Folder" hide all notices of an item, which still syncs. "Undo" right after it brings them back.
- A notice about the folder pair itself no longer hides the actions for the others, and an open notice list keeps following changes.
- When Sync Shark stops answering during an action on many notices, the sheet says how many were done.
- A file that the bin cannot take can be deleted permanently from its notice, after a question.
- Failures are explained in the same plain words as on Windows and name Android instead of Windows. Sync Shark no longer closes when a settings page of the phone cannot be opened.
- Settings stands in cards, says what the phone blocks and lets you choose how many days the bin keeps files.
- When the notes of a version cannot be loaded, Settings offers "Try Again".
- Settings shows when the app last looked for an update, also when it got no answer, and says that the app is up to date only after a check that found it so.
- Settings measures the bin only when you tap "See Size" or empty the bin.
- Each Dropbox account in Settings shows its status, number of pairs, storage and plan. Its menu refreshes it, copies its connection ID and opens it on Dropbox.
- The question before you disconnect a Dropbox account is shorter and names the account.
- Settings lists the Dropbox accounts of your folder pairs first, also those that are no longer connected.
- Settings and Files show an account that is not connected but still has folder pairs, also when the list of pairs arrives late. In Settings, its menu refreshes it and copies its connection ID.
- The choice for mobile data is kept with your other settings. Your present choice is taken over.
- The theme and icon style that you saved are shown from the first screen on.
- Health Check names the pairs and counts problems and checks.
- Update files that are no longer needed are deleted, and an update that was refused can be tried again or removed.
- A folder that you make right after you deleted a file, or a file after a folder, is no longer taken for the deleted one.
- A file that is arriving from Dropbox is no longer taken for deleted, and one that another app changes before it is in place is no longer taken for Dropbox's version.
- A version that is still in the bin is used instead of a new download, and is not deleted while it is being brought back.
- When a folder syncs again during other changes, Sync Shark reads only that folder, no longer the whole pair.
- When the phone cannot watch any more folders, the log says so. When a pair cannot sync for that reason, Activity says so too.
- A folder that you delete or move no longer stays in Dropbox because Sync Shark cannot look at another folder. A folder that you move to a place that Sync Shark cannot open is deleted in Dropbox, stays on your phone, and is uploaded again once it can be opened.
- The log says what was synced, what failed and why, and why the phone refused to open or watch a folder.
- The log also notes when you press a button that only reads, such as "Refresh" or "Retry", without the names of folders and accounts.
- If sync cannot start, the app now always says so and offers "Refresh" instead of loading without end.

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
