# 04 — AI agents and dev tools

## Catalog

Sessions are recognised by **executable path and command line**, never by process name alone. Anything shipped with the operating system is excluded (macOS note: a text-input service named `CursorUIViewService` exists under `/System` and is not Cursor). The catalog is data and is updated with each release.

| Tool | Recognised by (macOS note) |
|---|---|
| Claude Code | native installer `~/.local/share/claude/versions/<version>` (its process name is the version); Homebrew cask; npm global (`node …/@anthropic-ai/claude-code/cli.js`); started by the Claude desktop app (`…/Claude/claude-code/<version>/…/claude`, often under a small wrapper process that is folded into the session). The Claude desktop app itself is not a session. |
| Codex | `~/.codex/packages/standalone/releases/<version>/bin/codex`, and its `app-server` daemon (own process group; shown with the session that started it) |
| Cursor | agent processes of `/Applications/Cursor.app`, `cursor-agent` |
| Gemini CLI | the `gemini` command-line tool |
| Aider | `aider` run by Python |

## Session

The recognised root process and all its descendants (by parent process id), as one session. Project: the root's working directory, resolved as in 01.

- A process belongs to the **nearest root above it**: a Claude Code session started in Cursor's terminal is its own session and is not counted again under Cursor.
- A launcher that sits above a root (the Claude app's `disclaimer --pgroup`) is folded into that session; its CPU and memory are counted.
- Codex's app server is part of the session that started it. One left without its CLI is shown on its own.
- An application's session (Cursor) has no project. Sessions run by another app say so (`managed by <App>`) and are not stopped by DevBox (02).
- Only the user's own processes are considered. Files and command lines of other users are never read.
- Process names are never enough: the user's own script called `claude` or `codex` is not a session.

## Busy, idle, runaway

A light sampler runs every 60 seconds at all times (every 5 seconds while the window is open).

- **Busy:** the session's total CPU is above 10% of one core over the last 30 seconds; otherwise idle.
- Each reading is the CPU over the interval since the previous one; averages are weighted by interval length. A session's first reading has no known interval and does not count on its own, so one reading is never "busy" or a "runaway".
- **Runaway:** the session's total CPU is at least 90% of one core over a sliding 10-minute window (the readings must cover at least 90% of it), or its memory is above the threshold (default 4 GB). Flagged in the list; a Pro alert with a 30-minute cooldown per session.

## Stop session

See 02 → "Agent sessions".

Windows note: the same catalog idea with Windows install paths; process tree from a process snapshot.

### Windows v1 implementation details
- **Catalog (`AgentCatalog.cs`):** Matches both executable path and command line across Windows install locations (`%USERPROFILE%\.local\bin`, `%USERPROFILE%\.claude`, `%LOCALAPPDATA%\AnthropicClaude`, `%APPDATA%\npm`, `%USERPROFILE%\scoop\apps`, `%USERPROFILE%\.cargo\bin`, `%LOCALAPPDATA%\Microsoft\WindowsApps\OpenAI.Codex*`, `%LOCALAPPDATA%\Programs\cursor`, Python `Scripts\aider.exe` / `-m aider`). Rejects `SessionId == 0`, `%SystemRoot%` binaries, and name-only decoys outside recognized install roots.
- **Session roll-up (`SessionBuilder.cs`):** Rolls each descendant process up to its nearest recognized agent root ancestor, folds wrapper launchers (`--dangerously-skip-permissions`, `--yolo`) into their child session, marks Cursor-managed and live Codex desktop app sessions as app-managed (`CanStopSession = false`), and allows stopping orphaned `codex app-server` sessions (`CanStopSession = true`).
- **Activity & runaway (`AgentActivityTracker.cs`):** First sample has no CPU delta and reports `Idle` (`null` CPU). Busy when 30-second duration-weighted average CPU `> 10%`; Runaway when 10-minute sliding window has `>= 90%` coverage at `>= 90%` CPU or session working set exceeds `4 GiB` (`4 * 1024^3` bytes).
