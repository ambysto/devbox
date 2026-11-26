# 03 — Containers

## Runtimes

Docker Desktop, Colima, OrbStack, and any Docker-compatible context with a local socket. DevBox detects which are installed and which are running and never starts or stops a runtime.

| Runtime | Socket (macOS) | Disk image on the Mac |
|---|---|---|
| Docker Desktop | `~/.docker/run/docker.sock`, then `/var/run/docker.sock` | `~/Library/Containers/com.docker.docker/Data/vms/0/data/Docker.raw` |
| Colima | `~/.colima/<profile>/docker.sock` | `~/.colima/_lima/<instance>/disk`, `~/.colima/_lima/_disks/<instance>/datadisk`, where `<instance>` is `colima` for the profile `default` and `colima-<profile>` for any other (checked on Colima 0.10.3) |
| OrbStack | `~/.orbstack/run/docker.sock` | OrbStack's data image |

A socket is claimed once, by its resolved path: `/var/run/docker.sock` and `~/.docker/run/docker.sock` are often links to Colima's or OrbStack's socket and must not be reported as Docker Desktop.

Contexts that point to a remote host (ssh, tcp) are listed but not measured.

Windows note: Docker Desktop with WSL2 (`\\.\pipe\docker_engine`; disk `ext4.vhdx`).

## Reading (never changes anything)

- Through the runtime's Docker Engine API on the measured socket, read-only requests only; the API version is read first and used for every request.
- `/system/df` is read in both shapes the Engine has used (top-level `Images`/`Containers`/`Volumes`/`BuildCache`, and `ImageUsage.Items` …). A volume size of `-1` means "not computed". Dangling images come from `/images/json?filters={"dangling":["true"]}`.
- Counts (running and stopped containers) on every refresh; **sizes** (images, containers, volumes, build cache) on demand and at most every 5 minutes, cached with the time they were read, because computing them is slow inside the VM.
- Disk images on the Mac are sparse: their size is the space they **occupy**, not their nominal size.

## Actions

Every action runs the runtime's own command-line tool, addressed to the measured socket, on **explicit ids**, and the confirmation shows the exact command before it runs:

| Action | Command |
|---|---|
| Stop a container | `docker -H unix://<socket> kill --signal=TERM <id>`, then wait up to 10 s and report (a polite stop without escalation) |
| Remove stopped containers | `docker -H … rm <ids>` (volumes are kept) |
| Remove dangling images | `docker -H … image rm <ids>` |
| Clear build cache | `docker -H … builder prune -f`; the size shown is the build cache nothing is using, an **upper bound**: without `-a` the command keeps cache that is still referenced, and it reports what it actually freed |
| Remove a volume | `docker -H … volume rm <name>` — one named volume at a time, never pre-selected |

Never used: `system prune`, `-a`/`--all` on prunes, `--volumes`, `docker stop` (it forces after a timeout).

## After an action

Report what the command says it removed or reclaimed, and separately "Mac disk: before → after". Space freed inside the VM does not shrink the disk image on the Mac until the VM discards it; the report says so in one line.

## Windows v1 notes

- **Runtime discovery (`RuntimeDetector.cs`):** Detects Docker Desktop named pipes (`\\.\pipe\dockerDesktopLinuxEngine`, `\\.\pipe\docker_engine`), WSL/Lima/Colima Unix sockets, and `%USERPROFILE%\.docker\contexts\meta\*\meta.json`. Remote `ssh://` and non-loopback `tcp://` contexts are excluded from local mutations; duplicate endpoints are deduplicated by canonical pipe/socket path.
- **VM disk metering (`VmDiskMeter.cs`):** Reads actual allocated bytes of sparse WSL2 virtual disks (`%LOCALAPPDATA%\Docker\wsl\disk\docker_data.vhdx`, `%LOCALAPPDATA%\Docker\wsl\data\ext4.vhdx`) via Win32 `GetCompressedFileSizeW` without opening or hydrating the `.vhdx` file.
- **Engine queries (`EngineClient.cs`):** Read-only HTTP/1.1 `GET` over `NamedPipeClientStream` or `UnixDomainSocketEndPoint` (`/version`, `/containers/json?all=1`, and 5-minute cached `/system/df` + `/images/json?filters={"dangling":["true"]}`).
- **Safe CLI mutations (`ContainerActions.cs`):** Spawns a path-validated `docker.exe` with `UseShellExecute = false` and an explicit argument list starting with `["-H", runtime.EndpointUri, ...]`:
  - Stop container: `docker -H <endpoint> kill --signal=TERM <id>`
  - Remove stopped containers: `docker -H <endpoint> rm <id1> <id2> ...`
  - Remove dangling images: `docker -H <endpoint> image rm <id1> <id2> ...`
  - Clear build cache: `docker -H <endpoint> builder prune -f`
  - Remove one unused volume: `docker -H <endpoint> volume rm <volumeName>`
  - Every ID/volume name is validated (`1..128` chars, alphanumeric start, no leading `-` or whitespace). All removal confirmations have no default destructive button (`RequiresNoDefaultButton = true`).
