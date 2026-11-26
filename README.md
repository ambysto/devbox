# Ambysto DevBox

A development machine runs more than you remember: servers on ports you forgot, containers that fill the disk, and AI coding
agents that keep working in the background. DevBox shows what is running and holding on to resources, and lets you stop things
safely, only after you confirm. This repository holds the Windows app (Windows 11 24H2 or later, x64); the behaviour is
described in [`docs/spec/`](docs/spec/) without reference to any operating system.

- **Ports and servers:** which processes listen on which ports, and for which project.
- **Containers:** what your container runtimes keep on disk, with a fixed set of container actions.
- **AI agents:** which coding agents are busy, and a polite stop for a session.

## Free and Pro

DevBox is open source and free to use. Free covers ports and servers, containers, AI agents, Stop and the container actions, and
the runaway flag in the list. Pro adds background alerts, export of what is running (Markdown and JSON) and a 7-day history of
ports and sessions; a licence key unlocks them and you enter it in About. The full table is in
[`docs/spec/05-free-pro.md`](docs/spec/05-free-pro.md). Pro is paid only if you are happy to pay: "We only charge when you are
happy to pay."

Where the Pro code lives:

- Background alerts, the export and the history are implemented in a separate private module that is not in this repository. A
  build from this repository has them locked.
- The licence check and the controls it unlocks are in this repository. The key is verified offline. Like any check in open
  source code, it can be edited out of your own build, but that would only switch on controls whose features are not in this
  repository; what a licence gets you is the signed build with the features, updates and support, and it is paid on trust.

A signed build with everything comes through the normal download and licence route on https://devbox.ambysto.com/ .

## Build

This builds DevBox without the Pro module. You need Windows 11 and the .NET 10 SDK, with Visual Studio or the `dotnet` command
line.

```sh
dotnet build windows/Ambysto.DevBox.slnx -c Release
dotnet test windows/Ambysto.DevBox.slnx -c Release --filter "TestCategory!=Console&TestCategory!=ProDebug"
```

The Console test suite needs an interactive session, so the command above leaves it out.

The app depends on three packages of the Ambysto Kit (`Ambysto.Kit.License`, `Ambysto.Kit.Safety`, `Ambysto.Kit.Process`) by exact
version, from nuget.org. The Kit source is at https://github.com/ambysto/ambysto-kit .

## Safety rules

- DevBox sends only the polite stop (a close message or a Ctrl-Break), to your own processes and only after you confirm. It never
  force-kills, never touches system processes or other users' processes, and runs only a fixed set of container actions.
- The container actions never use `system prune`, `--volumes`, `--all`, `--force` or `--until`.

## Contributing

Issues and pull requests are welcome. A change to what DevBox may stop or run must update the specs in `docs/spec/` in the same
pull request. `scripts/windows-choke-points.sh` lists the places where each sensitive call may live (a tripwire) and must pass.

## Licence

Apache License 2.0, see [LICENSE](LICENSE) and [NOTICE](NOTICE). For the "Ambysto" name and logo, see [TRADEMARK.md](TRADEMARK.md).
