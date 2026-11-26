# 01 — Ports and servers

Platform-neutral. macOS specifics are in "macOS note" lines; Windows equivalents in "Windows note" lines.

## What is listed

Every TCP socket in the LISTEN state on the machine:

- **The user's own processes:** port, addresses, process name, project, full command line, start time, CPU and memory.
- **Root's and other users' processes:** port, addresses and process name only (when known). Display-only.

One row per **(process, port)**; a process listening on IPv4 and IPv6 for the same port is one row with both addresses. UDP is not listed.

macOS note: the user's sockets come from the process table (per-process socket descriptors, TCP state LISTEN); other users' listeners from `netstat -anv -p tcp`, which needs no administrator rights. Windows note: `GetExtendedTcpTable` with owner PIDs.

## Address classes

| Class | When | Shown as |
|---|---|---|
| This Mac only | every address is loopback (`127.0.0.0/8`, `::1`) | "This Mac only" |
| One network | bound to a specific non-loopback interface address | "Network <address>" |
| All networks | bound to the wildcard (`0.0.0.0`, `::`) | "All networks" |

## Project

The project of a process is the nearest folder above its working directory that holds a `.git` entry; otherwise the working directory itself. Shown with the home folder as `~`. If the system refuses access to a folder (privacy protection), the raw path is shown instead of guessing.

## What a row may offer (decided in this order, before any ownership check)

0. **Container runtime forwarder** is recognised before the system-program rule, because Colima publishes ports through Apple's own `ssh` (title `ssh: …/.colima/_lima/<profile>/ssh.sock [mux]`). It is listed as rule 2 below.
1. **System program** (a program the operating system runs as a service: macOS note — under `/System`, `/usr/libexec`, `/usr/sbin`, `/Library/Apple`, or signed by Apple **and** run by launchd as a `com.apple.*` job): never actionable. A command-line tool from Apple that the user started (`python3`, `ssh -L`, `nc`, `ruby`) is the user's own process, rule 5. *(Narrowed by the owner, 2026-10-11, from "signed by Apple".)* Known cases show their real fix (AirPlay Receiver on ports 5000 and 7000 → "System Settings → General → AirDrop & Handoff → AirPlay Receiver").
2. **Container runtime forwarder** (the process that publishes a container's port on the host: Colima, Docker Desktop, OrbStack): the row shows the **container** that publishes the port and offers "stop container" (03). The runtime itself is never offered.
3. **Part of an app** (a desktop app's own process, or a helper that the app runs: macOS note — an `application.*` launchd job, or a program run by one from the same app bundle): "Part of <App> — quit <App>", a graceful quit with confirmation. A program that merely lives inside an app bundle but was started by the user is the user's own: Command Line Tools' `python3` runs as `Python.app` and no app runs it.
4. **A background service** (macOS note: a LaunchAgent in the user's launchd domain other than `com.apple.*`; whether it is kept alive is read, not changed): the row shows the command that stops the service, as text the user can copy — `brew services stop <name>` for Homebrew services, otherwise `launchctl bootout gui/<uid>/<label>`. DevBox never runs it. The service role covers the whole tree the job started, through command wrappers (`sh -c "…"`, `zsh -lc "…"`) but not through an interactive shell: a server in a terminal tab is the user's own even when a service hosts the terminal. Windows note: a Windows service or scheduled task → the Services console.
5. **A plain process of the user**: **Stop** (02).

## Search

A search box answers "what is on port N?": the matching row, or "nothing is listening on N".

## Windows v1 notes

- **TCP listeners:** Enumerated via `GetExtendedTcpTable` (`AF_INET` + `AF_INET6`, `TCP_TABLE_OWNER_PID_LISTENER`) wrapped by `Ambysto.Kit.Process` (`ListeningSockets.ReadAll()`). Sockets sharing `(ProcessId, Port)` across IPv4 and IPv6 collapse into one row.
- **Address labels:** `127.0.0.1` / `::1` → `"This PC only"`; `0.0.0.0` / `::` → `"All networks"`; single interface address → `"Network <ip>"`.
- **Service lookup:** Active Win32 services are read via `OpenSCManagerW(SC_MANAGER_ENUMERATE_SERVICE)` + `EnumServicesStatusExW(SC_ENUM_PROCESS_INFO)` (`advapi32.dll`) so non-elevated standard users can resolve service-managed PIDs; the copyable command is `Stop-Service -Name '<ServiceName>'`.
- **System program vs user CLI tools:** Processes with `PID <= 4`, `SessionId == 0`, or paths under `%SystemRoot%\System32`, `%SystemRoot%\SysWOW64`, `%SystemRoot%\WinSxS`, or `%ProgramFiles%\WindowsApps` are `SystemProgram` unless the executable is a user-started CLI tool (`ssh.exe`, `curl.exe`, `tar.exe`, `python.exe`, `python3.exe`, `node.exe`) running in `SessionId > 0`.
- **Container forwarders:** `com.docker.backend.exe`, `vpnkit.exe`, `wslrelay.exe`, `wslhost.exe`, `docker-proxy.exe`, and `ssh.exe` forwarding `.colima`/`_lima`/`docker.sock` are classified as `ContainerForwarder` before `SystemProgram`.
