# 05 — Free and Pro

Model: like WinRAR. Free is fully usable forever. Product id: `devbox`.

| Feature | Free | Pro |
|---|---|---|
| Ports and servers, Containers, AI agents | ✓ | ✓ |
| Stop (02), container actions (03) | ✓ | ✓ |
| Runaway flag in the list | ✓ | ✓ |
| Background alerts | | ✓ |
| Export (Markdown, JSON) of what is running | | ✓ |
| History of ports and sessions, last 7 days | | ✓ |

## Alerts (Pro)

| Alert | Fires when | Default |
|---|---|---|
| Runaway session | 04 → runaway | on |
| Container storage | the runtime's disk image occupies more than the threshold | 20 GB |
| New public listener | a new process starts listening on all networks | on |

Each alert kind has a 30-minute cooldown per subject (a session, a runtime, a listener). Alerts only inform; they never stop anything.

- **Permission.** Notification permission is requested once: when Pro is turned on with a key (the alerts are on by default, so this is the user's own action) or when the user switches an alert on. Never at launch. If notifications are not allowed, the menu-bar icon is marked until the window or popover is opened; while the Ambysto suite readout hides DevBox's own icon, DevBox's row there is raised to *notice* instead (06).
- **New public listener.** The first reading after launch (or after Pro is turned on) only records which processes already listen on all networks; only listeners that appear afterwards raise an alert. The record follows the machine even while the alert is off, so switching it on later is not a burst of alerts.
- **Container storage** compares the space the runtime's disk image occupies on the Mac with the threshold (default 20 GB).
- **Runaway session** uses 04; the monitor's cooldown is only spent while the alert is on.

## Export (Pro)

Markdown or JSON of what is running now: ports (process, project, command, how far it is reachable, container), container runtimes (counts, disk, containers), agent sessions (tool, project, status, CPU, memory). The user chooses where it is saved. Nothing is sent anywhere.

## History (Pro)

The last 7 days of what was listening and which sessions ran: one reading every 5 minutes, and at once when the set of listening ports changes. Ports (number, process, how far it is reachable, project) and sessions (tool, project, CPU, memory) only; no command lines, no environment.

Stored as daily JSON Lines files `yyyy-MM-dd.jsonl` in `~/Library/Application Support/Ambysto DevBox/History` (folder 0700, files 0600), on this Mac only. At launch, day files older than the 7 days are deleted. This is the only place DevBox deletes anything, and only regular files with exactly that name pattern in that folder.

## Purchase reminder

Shown only when a purchase page exists (none in the launch phase), at most once per launch, never during an action, dismissed with one click. Pro-only controls in Free carry one quiet "Pro" label, nothing more.

## License

Pro is unlocked only by an Ambysto license key that verifies offline and lists `devbox` (Ambysto Kit license spec). Release builds have no other way to Pro.

## Windows v1 notes

- **License storage:** Activated keys are stored via `AtomicFile.Write` at `%LOCALAPPDATA%\Ambysto\DevBox\license.key` and verified offline with `Ambysto.Kit.License` (`Product.DevBox`, `"devbox"`).
- **7-day history (`HistoryStore.cs`):** Stored as daily JSONL files `%LOCALAPPDATA%\Ambysto\DevBox\History\yyyy-MM-dd.jsonl` (refusing if the History directory is a reparse point). `PruneOldFiles` deletes only regular, non-reparse `yyyy-MM-dd.jsonl` files strictly older than 7 days via Win32 `DeleteFileW`.
- **Privacy invariant:** Neither `HistoryStore` nor `DevBoxExporter` (Markdown/JSON) ever writes process `CommandLine`.
- **Uninstaller:** Uninstalling the per-user MSI leaves `%LOCALAPPDATA%\Ambysto\DevBox\History` untouched.
