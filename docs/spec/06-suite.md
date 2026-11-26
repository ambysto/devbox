# The Ambysto suite readout

Platform-neutral. DevBox's part in the Ambysto Kit's merged suite bar (the Kit's `docs/spec/suite-bar.md` is the contract; Kit 0.4). When two or more Ambysto apps run, one readout shows them all and each app's own menu-bar icon becomes optional.

## What DevBox publishes

Counts only. The record is readable by every local process of the user, so it never carries a name, path, port, process id, address, command line, project, container or agent name.

| Metric | Label | Value | Level |
|---|---|---|---|
| servers | Servers | listening servers (the popover's count) | ok |
| exposed | Open to network | of those, listening on all networks | ok |
| containers | Containers | running containers; **left out** when no container runtime answered in the last refresh | ok |
| agents | Agents busy | busy agent sessions | alert while a runaway session exists |

The record's level: **alert** while a runaway session exists; **notice** while Pro alerts went unseen (05: the icon would be marked); otherwise ok. The record stays fresh for 30 s and is rewritten after every refresh (5 s with the window open, 60 s otherwise) and as a heartbeat every 15 s; with the window closed the numbers can be up to a minute old.

**Watchdog.** If DevBox has not refreshed for 150 s while it still runs, it publishes the record without numbers, keeping its last level (a runaway warning stays), until the next refresh, so old counts never stay on screen.

## DevBox's own icon and window

- With the readout active, DevBox's own icon is hidden unless "Show my own menu bar icon" is on (Settings → Menu bar).
- The readout's **Open** shows DevBox's window on the Ports tab. Opening DevBox again (Finder, Spotlight) also shows the window, so DevBox is reachable even when its icon is hidden or was dragged out of the menu bar.

## Windows note

The same counts and rules in the notification area; the readout's folder and lock follow the Kit's Windows notes.

### Windows v1 implementation details
- **Glance path:** Writes `%LOCALAPPDATA%\Ambysto\Suite\glances\devbox.json` atomically via `AtomicFile.Write` after checking `FileFacts.Read` to refuse reparse points.
- **QA override (`SuiteFolderArgument.cs`):** `--suite-folder <path>` is accepted only when the resolved path lies strictly inside `Path.GetTempPath()` and is not a reparse point.
- **Privacy & 150 s watchdog (`SuiteGlanceWriter.cs`):** Publishes only the 4 fixed labels (`Servers`, `Open to network`, `Containers`, `Agents busy`) and integer counts. If `nowUtc - lastRefreshUtc >= 150 s`, `Metrics` is cleared to `[]` while keeping `Level`.
