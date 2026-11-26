# 02 — Stopping a process

DevBox is the only Ambysto app that sends a signal to another process. It sends one kind only: the polite stop request (macOS note: `SIGTERM`, what Ctrl-C asks for). It never forces, never stops by port number, and never escalates.

## Target

- The confirmation shows the process, its parent chain up to the shell, the project, the command line and the port.
- If the listening process is run by a **runner or watcher** that would start it again (npm, pnpm, yarn, bun, turbo, nodemon, `tsx watch`, framework dev servers), or several processes share the listening socket (a master and its workers), the **parent** is offered as the target instead. Still the polite stop only.
- The climb from the listener to a parent passes through a shell that only wraps a command (`sh -c "next dev"`), never through an interactive shell: a runner above a shell is not this server's runner. A parent is offered only if it belongs to the user and is itself allowed as a target.
- A program the system runs as a service (a system folder, or Apple-signed and run as a `com.apple.*` job, spec 01 rule 1) is never a target, even if the user owns the process. An Apple command-line tool the user started (`python3`, `ssh`) is the user's own and can be stopped.
- Never a target: shells, terminal multiplexers (tmux, screen), remote login daemons, terminal apps, the system's process manager (pid 1), DevBox itself.

## Refusals (checked before any signal is sent)

- The process belongs to another user or to the system.
- The row's classification (01) is not "plain process of the user".
- The process is not the same one that was shown: identity is the pair (process id, start time), checked again right before sending.

## After sending

Wait up to 10 seconds, checking every quarter second by identity (a finished process that has not been collected yet counts as stopped). Then check the port again and report one of:

- "Stopped. Port N is free."
- "Stopped, but port N is open again — <process> started it again." (with that process's own row)
- "Still running after 10 s — it may be saving its work; check its terminal."

Never a second, stronger signal.

## Agent sessions (04)

The session's processes are recorded before the stop. Those still running afterwards are listed, each with its own Stop. Sessions run by another app (Claude Code inside the Claude desktop app) are marked "managed by <App>" and point to that app.

Windows note: request a close (`WM_CLOSE` for windowed processes, `CTRL_BREAK_EVENT` for console process groups); never `TerminateProcess`.

### Windows v1 implementation details
- **Polite stop only (`Stopper.cs`):** Posts `WM_CLOSE` to any top-level windows owned by the target PID and delivers `CTRL_BREAK_EVENT` (`GenerateConsoleCtrlEvent`) to the target process group (`AttachConsole` + `CTRL_BREAK_EVENT` + `CTRL_C_EVENT` + `FreeConsole` when the caller has no console window). Never calls `TerminateProcess`, `.Kill()`, `EndTask`, `WM_QUIT`, or `taskkill`.
- **Runner / watcher climb & 2-listener guard:** Climbs from the listener through non-interactive command-wrapper shells (`cmd /c`, `pwsh -c`, `.cmd`/`.bat`/`.ps1` scripts) to a dev runner/watcher (`npm`, `pnpm`, `yarn`, `bun`, `turbo`, `nodemon`, `tsx`, `concurrently`, `vite`, `next`, `webpack`, `dotnet watch`), stopping before interactive shells and stopping before any ancestor that parents a listener on another port.
- **Protected processes:** Never stops `PID <= 4`, `SessionId == 0`, `%SystemRoot%` processes, `explorer.exe`, shells (`cmd.exe`, `powershell.exe`, `pwsh.exe`, `WindowsTerminal.exe`, `OpenConsole.exe`, `conhost.exe`), WSL host infrastructure (`wsl.exe`, `wslservice.exe`, `wslhost.exe`), or `AmbystoDevBox.exe`.
- **Identity re-check:** Verifies `ProcessIdentity` (`(Pid, StartTimeTicks)`) right before sending the polite stop signal (`Stopper`) and verifies both `ProcessIdentity` and `ExecutablePath` before posting `WM_CLOSE` (`AppQuitter`).
