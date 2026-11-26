using System;
using System.Collections.Generic;
using System.IO;
using Ambysto.DevBox.Core.Containers;
using Ambysto.DevBox.Core.Ports;
using Ambysto.Kit.Processes;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Ambysto.DevBox.Core.Tests;

[TestClass]
public sealed class PortsAndClassifierTests
{
    private const string TestSid = "S-1-5-21-1000-2000-3000-1001";
    private const string WindowsDir = @"C:\Windows";
    private const int DevBoxPid = 9999;

    private static ProcessRecord MakeReadableProcess(
        int pid,
        string name,
        string? exePath,
        string? commandLine,
        int? parentPid = null,
        int sessionId = 1,
        string? workingDir = @"C:\Users\alice\work\demo",
        long startTicks = 133700000000000000L,
        IReadOnlyList<string>? args = null)
    {
        var counters = new ProcessCounters(50L * 1024L * 1024L, 1_000_000_000L, 0L, 0L);
        return ProcessRecord.Readable(
            new ProcessIdentity(pid, startTicks),
            parentPid,
            name,
            sessionId,
            TestSid,
            exePath,
            workingDir,
            commandLine,
            commandLine is null ? null : (args ?? Array.Empty<string>()),
            counters);
    }

    [TestMethod]
    public void BuildPortRows_CollapsesIpv4AndIpv6AndComputesExposureAndCounts()
    {
        var nodeProc = MakeReadableProcess(
            pid: 1200,
            name: "node.exe",
            exePath: @"C:\Program Files\nodejs\node.exe",
            commandLine: "node server.js");
        var pythonProc = MakeReadableProcess(
            pid: 1300,
            name: "python.exe",
            exePath: @"C:\Users\alice\AppData\Local\Programs\Python\Python312\python.exe",
            commandLine: "python -m http.server 8000");
        var lanProc = MakeReadableProcess(
            pid: 1400,
            name: "vite.exe",
            exePath: @"C:\Users\alice\work\demo\node_modules\.bin\vite.exe",
            commandLine: "vite --host 192.168.1.50");
        var svchostProc = MakeReadableProcess(
            pid: 800,
            name: "svchost.exe",
            exePath: @"C:\Windows\System32\svchost.exe",
            commandLine: "svchost.exe -k netsvcs",
            sessionId: 0);
        var unreadableProc = ProcessRecord.Unreadable(
            new ProcessIdentity(4, 133700000000000000L),
            null,
            "System",
            0);

        var sampled = new List<SampledProcess>
        {
            new(nodeProc, null, 2.5, null, null, null, null, false),
            new(pythonProc, null, 1.0, null, null, null, null, false),
            new(lanProc, null, 0.5, null, null, null, null, false),
            new(svchostProc, null, 0.0, null, null, null, null, false)
        };
        var allProcs = new List<ProcessRecord> { nodeProc, pythonProc, lanProc, svchostProc, unreadableProc };
        var sample = new ProcessSample(sampled, allProcs, 1, 1_000_000_000L);

        var sockets = new List<ListeningSocket>
        {
            new(1200, nodeProc.Identity, "node.exe", true, 3000, SocketAddressFamily.IPv4, "127.0.0.1", SocketAddressClass.Loopback),
            new(1200, nodeProc.Identity, "node.exe", true, 3000, SocketAddressFamily.IPv6, "::1", SocketAddressClass.Loopback),
            new(1300, pythonProc.Identity, "python.exe", true, 8000, SocketAddressFamily.IPv4, "0.0.0.0", SocketAddressClass.Any),
            new(1300, pythonProc.Identity, "python.exe", true, 8000, SocketAddressFamily.IPv6, "::1", SocketAddressClass.Loopback),
            new(1400, lanProc.Identity, "vite.exe", true, 5173, SocketAddressFamily.IPv4, "192.168.1.50", SocketAddressClass.Specific),
            new(800, svchostProc.Identity, "svchost.exe", true, 135, SocketAddressFamily.IPv4, "0.0.0.0", SocketAddressClass.Any),
            new(4, null, "System", false, 445, SocketAddressFamily.IPv4, "0.0.0.0", SocketAddressClass.Any)
        };

        var scanner = new PortScanner(
            new FakeServiceCatalog(),
            new FakeWindowEnumerator(),
            DevBoxPid,
            @"C:\Users\alice",
            WindowsDir);

        var result = scanner.BuildPortRows(sample, sockets, Array.Empty<PublishedPortBinding>());

        Assert.AreEqual(5, result.Rows.Count);
        // Only the 3 user servers count toward ListeningServerCount (svchost and System are excluded)
        Assert.AreEqual(3, result.ListeningServerCount);
        // Port 8000 (AllNetworks) and Port 5173 (OneNetwork) are open to network; system ports 135/445 are excluded
        Assert.AreEqual(2, result.OpenToNetworkCount);

        var port3000 = FindRowByPort(result.Rows, 3000);
        Assert.AreEqual(1200, port3000.ProcessId);
        Assert.AreEqual(2, port3000.Addresses.Count);
        Assert.AreEqual(ListenerAddressClass.ThisPCOnly, port3000.AddressClass);
        Assert.AreEqual("This PC only", port3000.AddressDisplayLabel);

        var port5173 = FindRowByPort(result.Rows, 5173);
        Assert.AreEqual(ListenerAddressClass.OneNetwork, port5173.AddressClass);
        Assert.AreEqual("Network 192.168.1.50", port5173.AddressDisplayLabel);

        var port8000 = FindRowByPort(result.Rows, 8000);
        Assert.AreEqual(ListenerAddressClass.AllNetworks, port8000.AddressClass);
        Assert.AreEqual("All networks", port8000.AddressDisplayLabel);
    }

    [TestMethod]
    public void FilterByQuery_MatchesPortProcessProjectContainerAndFormatsEmptyPortMessage()
    {
        var classificationUser = new ListenerClassification(
            ListenerRoleKind.PlainUserProcess,
            CanStopProcess: true,
            CanStopContainer: false,
            CanQuitApp: false,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null);
        var classificationContainer = new ListenerClassification(
            ListenerRoleKind.ContainerForwarder,
            CanStopProcess: false,
            CanStopContainer: true,
            CanQuitApp: false,
            "abc123456789",
            "redis-cache",
            "docker-desktop",
            null,
            null,
            null,
            null,
            null);

        var rows = new List<PortListenerRow>
        {
            new(
                1200,
                new ProcessIdentity(1200, 100L),
                "node.exe",
                true,
                3000,
                new[] { "127.0.0.1" },
                ListenerAddressClass.ThisPCOnly,
                "This PC only",
                "my-webapp",
                @"C:\Users\alice\work\my-webapp",
                "node index.js",
                DateTimeOffset.UtcNow,
                1.0,
                1024L,
                classificationUser),
            new(
                2200,
                new ProcessIdentity(2200, 200L),
                "com.docker.backend.exe",
                true,
                6379,
                new[] { "0.0.0.0" },
                ListenerAddressClass.AllNetworks,
                "All networks",
                null,
                null,
                null,
                DateTimeOffset.UtcNow,
                0.2,
                2048L,
                classificationContainer)
        };

        var (allRows, emptyNull) = PortScanner.FilterByQuery(rows, null);
        Assert.AreEqual(2, allRows.Count);
        Assert.IsNull(emptyNull);

        var (byPort, msgPort) = PortScanner.FilterByQuery(rows, "3000");
        Assert.AreEqual(1, byPort.Count);
        Assert.AreEqual((ushort)3000, byPort[0].Port);
        Assert.IsNull(msgPort);

        var (byProject, msgProject) = PortScanner.FilterByQuery(rows, "my-webapp");
        Assert.AreEqual(1, byProject.Count);
        Assert.AreEqual(1200, byProject[0].ProcessId);
        Assert.IsNull(msgProject);

        var (byContainer, msgContainer) = PortScanner.FilterByQuery(rows, "redis-cache");
        Assert.AreEqual(1, byContainer.Count);
        Assert.AreEqual((ushort)6379, byContainer[0].Port);
        Assert.IsNull(msgContainer);

        var (unusedPort, unusedMsg) = PortScanner.FilterByQuery(rows, "5432");
        Assert.AreEqual(0, unusedPort.Count);
        Assert.AreEqual("Nothing is listening on port 5432.", unusedMsg);
    }

    [TestMethod]
    public void ProjectResolver_FindsGitRootShortensHomeAndHandlesAccessDenied()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"devbox-proj-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            var repoDir = Path.Combine(tempRoot, "work", "my-service");
            var nestedDir = Path.Combine(repoDir, "src", "api");
            Directory.CreateDirectory(Path.Combine(repoDir, ".git"));
            Directory.CreateDirectory(nestedDir);

            var resolved = ProjectResolver.ResolveProjectDisplay(nestedDir, tempRoot);
            Assert.AreEqual("my-service", resolved);

            var nonGitDir = Path.Combine(tempRoot, "scratch", "notes");
            Directory.CreateDirectory(nonGitDir);
            var shortened = ProjectResolver.ResolveProjectDisplay(nonGitDir, tempRoot);
            Assert.IsNotNull(shortened);
            StringAssert.Contains(shortened, "~");
            StringAssert.Contains(shortened, "notes");

            Assert.IsNull(ProjectResolver.ResolveProjectDisplay(tempRoot, tempRoot));
            Assert.IsNull(ProjectResolver.ResolveProjectDisplay(@"C:\", tempRoot));
            Assert.IsNull(ProjectResolver.ResolveProjectDisplay(null, tempRoot));

            var accessDeniedFallback = ProjectResolver.ResolveProjectDisplay(
                @"C:\Users\alice\secret\app",
                @"C:\Users\alice",
                _ => throw new UnauthorizedAccessException("Simulated privacy restriction"));
            Assert.IsNotNull(accessDeniedFallback);
            StringAssert.Contains(accessDeniedFallback, "app");
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [TestMethod]
    public void ProtectedProcessRules_ProtectsShellsTerminalsExplorerSystemAndDevBox()
    {
        var pid4 = MakeReadableProcess(4, "System", null, null, sessionId: 0);
        Assert.IsTrue(ProtectedProcessRules.IsProtectedProcess(pid4, DevBoxPid, WindowsDir));

        var session0 = MakeReadableProcess(1500, "custom.exe", @"C:\App\custom.exe", "custom.exe", sessionId: 0);
        Assert.IsTrue(ProtectedProcessRules.IsProtectedProcess(session0, DevBoxPid, WindowsDir));

        var selfProc = MakeReadableProcess(DevBoxPid, "node.exe", @"C:\Program Files\nodejs\node.exe", "node.exe");
        Assert.IsTrue(ProtectedProcessRules.IsProtectedProcess(selfProc, DevBoxPid, WindowsDir));

        var winSysProc = MakeReadableProcess(2000, "svchost.exe", @"C:\Windows\System32\svchost.exe", "svchost.exe");
        Assert.IsTrue(ProtectedProcessRules.IsProtectedProcess(winSysProc, DevBoxPid, WindowsDir));

        var protectedNames = new[]
        {
            "explorer.exe",
            "pwsh.exe",
            "powershell.exe",
            "cmd.exe",
            "WindowsTerminal.exe",
            "OpenConsole.exe",
            "conhost.exe",
            "wsl.exe",
            "wslservice.exe",
            "wslhost.exe",
            "AmbystoDevBox.exe"
        };

        foreach (var name in protectedNames)
        {
            var proc = MakeReadableProcess(3000, name, $@"C:\Program Files\Test\{name}", name);
            Assert.IsTrue(
                ProtectedProcessRules.IsProtectedProcess(proc, DevBoxPid, WindowsDir),
                $"Expected {name} to be protected.");
        }

        var plainNode = MakeReadableProcess(4000, "node.exe", @"C:\Program Files\nodejs\node.exe", "node server.js");
        Assert.IsFalse(ProtectedProcessRules.IsProtectedProcess(plainNode, DevBoxPid, WindowsDir));
    }

    [TestMethod]
    public void ProtectedProcessRules_DistinguishesInteractiveShellFromWrapperAndRecognizesRunners()
    {
        var interactivePwsh = MakeReadableProcess(
            3100,
            "pwsh.exe",
            @"C:\Program Files\PowerShell\7\pwsh.exe",
            @"""C:\Program Files\PowerShell\7\pwsh.exe""",
            args: new[] { @"C:\Program Files\PowerShell\7\pwsh.exe" });
        Assert.IsTrue(ProtectedProcessRules.IsInteractiveOrWrapperShell(interactivePwsh, out var isWrapper1));
        Assert.IsFalse(isWrapper1);

        var wrapperCmd = MakeReadableProcess(
            3200,
            "cmd.exe",
            @"C:\Windows\System32\cmd.exe",
            @"cmd.exe /c ""npm run dev""",
            args: new[] { "cmd.exe", "/c", "npm run dev" });
        Assert.IsTrue(ProtectedProcessRules.IsInteractiveOrWrapperShell(wrapperCmd, out var isWrapper2));
        Assert.IsTrue(isWrapper2);

        var wrapperPwsh = MakeReadableProcess(
            3300,
            "pwsh.exe",
            @"C:\Program Files\PowerShell\7\pwsh.exe",
            "pwsh.exe -Command vite",
            args: new[] { "pwsh.exe", "-Command", "vite" });
        Assert.IsTrue(ProtectedProcessRules.IsInteractiveOrWrapperShell(wrapperPwsh, out var isWrapper3));
        Assert.IsTrue(isWrapper3);

        var runners = new (string Name, string Cmd)[]
        {
            ("node.exe", @"node ""C:\Program Files\nodejs\node_modules\npm\bin\npm-cli.js"" run dev"),
            ("pnpm.exe", "pnpm dev"),
            ("yarn.exe", "yarn start"),
            ("bun.exe", "bun run dev"),
            ("turbo.exe", "turbo run dev"),
            ("node.exe", "node node_modules/nodemon/bin/nodemon.js server.js"),
            ("node.exe", "node node_modules/tsx/dist/cli.mjs watch src/index.ts"),
            ("node.exe", "node node_modules/concurrently/dist/bin/concurrently.js"),
            ("node.exe", "node node_modules/vite/bin/vite.js"),
            ("node.exe", "node node_modules/next/dist/bin/next dev"),
            ("node.exe", "node node_modules/webpack/bin/webpack.js serve"),
            ("dotnet.exe", "dotnet watch run")
        };

        foreach (var (name, cmd) in runners)
        {
            var proc = MakeReadableProcess(4100, name, $@"C:\Tools\{name}", cmd);
            Assert.IsTrue(ProtectedProcessRules.IsRunnerOrWatcher(proc), $"Expected runner recognition for: {cmd}");
        }

        var leafNode = MakeReadableProcess(4200, "node.exe", @"C:\Program Files\nodejs\node.exe", "node dist/server.js");
        Assert.IsFalse(ProtectedProcessRules.IsRunnerOrWatcher(leafNode));
    }

    [TestMethod]
    public void ListenerClassifier_EnforcesStrictFiveStepOrder()
    {
        // Step 1 before Step 2: OpenSSH under C:\Windows\System32 forwarding a container / colima port
        var sshForwarder = MakeReadableProcess(
            5001,
            "ssh.exe",
            @"C:\Windows\System32\OpenSSH\ssh.exe",
            @"ssh.exe -F NUL -L 5432:127.0.0.1:5432 C:\Users\alice\.colima\_lima\default\ssh.sock");
        var bindings = new List<PublishedPortBinding>
        {
            new(5432, 5432, "0.0.0.0", "deadbeef1234", "pg-local", "colima")
        };
        var processes = new Dictionary<int, ProcessRecord> { [5001] = sshForwarder };

        var step1Result = ListenerClassifier.Classify(
            5001,
            5432,
            isOwnerReadable: true,
            sshForwarder,
            processes,
            new Dictionary<int, IReadOnlyList<ServiceInfo>>(),
            Array.Empty<VisibleWindowInfo>(),
            bindings,
            DevBoxPid,
            WindowsDir);

        Assert.AreEqual(ListenerRoleKind.ContainerForwarder, step1Result.Role);
        Assert.IsFalse(step1Result.CanStopProcess);
        Assert.IsTrue(step1Result.CanStopContainer);
        Assert.AreEqual("deadbeef1234", step1Result.ContainerId);
        Assert.AreEqual("pg-local", step1Result.ContainerName);

        // Step 2a: Unreadable process -> UnreadableOrOtherUser
        var step2Unreadable = ListenerClassifier.Classify(
            4,
            445,
            isOwnerReadable: false,
            ownerProcess: null,
            processes,
            new Dictionary<int, IReadOnlyList<ServiceInfo>>(),
            Array.Empty<VisibleWindowInfo>(),
            Array.Empty<PublishedPortBinding>(),
            DevBoxPid,
            WindowsDir);
        Assert.AreEqual(ListenerRoleKind.UnreadableOrOtherUser, step2Unreadable.Role);
        Assert.IsFalse(step2Unreadable.CanStopProcess);

        // Step 2b: System32 svchost -> SystemProgram
        var svchost = MakeReadableProcess(888, "svchost.exe", @"C:\Windows\System32\svchost.exe", "svchost.exe", sessionId: 0);
        processes[888] = svchost;
        var step2System = ListenerClassifier.Classify(
            888,
            135,
            isOwnerReadable: true,
            svchost,
            processes,
            new Dictionary<int, IReadOnlyList<ServiceInfo>>(),
            Array.Empty<VisibleWindowInfo>(),
            Array.Empty<PublishedPortBinding>(),
            DevBoxPid,
            WindowsDir);
        Assert.AreEqual(ListenerRoleKind.SystemProgram, step2System.Role);
        Assert.IsFalse(step2System.CanStopProcess);

        // Step 2 exception: User-started ssh.exe tunnel in Session 1 (not container forwarder) -> PlainUserProcess
        var userSsh = MakeReadableProcess(
            5002,
            "ssh.exe",
            @"C:\Windows\System32\OpenSSH\ssh.exe",
            "ssh.exe -L 9000:internal.example.com:80 alice@bastion",
            sessionId: 1);
        processes[5002] = userSsh;
        var userSshResult = ListenerClassifier.Classify(
            5002,
            9000,
            isOwnerReadable: true,
            userSsh,
            processes,
            new Dictionary<int, IReadOnlyList<ServiceInfo>>(),
            Array.Empty<VisibleWindowInfo>(),
            Array.Empty<PublishedPortBinding>(),
            DevBoxPid,
            WindowsDir);
        Assert.AreEqual(ListenerRoleKind.PlainUserProcess, userSshResult.Role);
        Assert.IsTrue(userSshResult.CanStopProcess);

        // Step 3: GUI app owning a visible window -> PartOfApp
        var guiApp = MakeReadableProcess(
            6000,
            "TablePlus.exe",
            @"C:\Users\alice\AppData\Local\Programs\TablePlus\TablePlus.exe",
            "TablePlus.exe");
        var guiHelper = MakeReadableProcess(
            6001,
            "TablePlusHelper.exe",
            @"C:\Users\alice\AppData\Local\Programs\TablePlus\TablePlusHelper.exe",
            "TablePlusHelper.exe",
            parentPid: 6000);
        processes[6000] = guiApp;
        processes[6001] = guiHelper;
        var visibleWindows = new List<VisibleWindowInfo> { new((nint)0x10010, 6000) };

        var step3Result = ListenerClassifier.Classify(
            6001,
            5500,
            isOwnerReadable: true,
            guiHelper,
            processes,
            new Dictionary<int, IReadOnlyList<ServiceInfo>>(),
            visibleWindows,
            Array.Empty<PublishedPortBinding>(),
            DevBoxPid,
            WindowsDir,
            _ => "TablePlus");
        Assert.AreEqual(ListenerRoleKind.PartOfApp, step3Result.Role);
        Assert.IsTrue(step3Result.CanQuitApp);
        Assert.IsFalse(step3Result.CanStopProcess);
        Assert.AreEqual(6000, step3Result.OwningAppRootPid);
        Assert.AreEqual("TablePlus", step3Result.OwningAppName);

        // Step 3 negative (hand mutation d): node.exe inside WindowsTerminal.exe (which owns a visible window) is PlainUserProcess, NOT PartOfApp
        var winTerm = MakeReadableProcess(
            7000,
            "WindowsTerminal.exe",
            @"C:\Program Files\WindowsApps\Microsoft.WindowsTerminal\WindowsTerminal.exe",
            "WindowsTerminal.exe");
        var pwsh = MakeReadableProcess(
            7001,
            "pwsh.exe",
            @"C:\Program Files\PowerShell\7\pwsh.exe",
            "pwsh.exe",
            parentPid: 7000);
        var nodeInTerminal = MakeReadableProcess(
            7002,
            "node.exe",
            @"C:\Program Files\nodejs\node.exe",
            "node dev-server.js",
            parentPid: 7001);
        processes[7000] = winTerm;
        processes[7001] = pwsh;
        processes[7002] = nodeInTerminal;
        var termWindows = new List<VisibleWindowInfo> { new((nint)0x20020, 7000) };

        var nodeInTermResult = ListenerClassifier.Classify(
            7002,
            3000,
            isOwnerReadable: true,
            nodeInTerminal,
            processes,
            new Dictionary<int, IReadOnlyList<ServiceInfo>>(),
            termWindows,
            Array.Empty<PublishedPortBinding>(),
            DevBoxPid,
            WindowsDir);
        Assert.AreEqual(ListenerRoleKind.PlainUserProcess, nodeInTermResult.Role);
        Assert.IsTrue(nodeInTermResult.CanStopProcess);
        Assert.IsFalse(nodeInTermResult.CanQuitApp);

        // Step 4: Background service in servicesByPid -> BackgroundService with copyable Stop-Service command
        var pgProc = MakeReadableProcess(
            8000,
            "postgres.exe",
            @"C:\Program Files\PostgreSQL\16\bin\postgres.exe",
            "postgres.exe -D data");
        processes[8000] = pgProc;
        var servicesByPid = new Dictionary<int, IReadOnlyList<ServiceInfo>>
        {
            [8000] = new List<ServiceInfo> { new("postgresql-x64-16", "PostgreSQL Server 16", 8000) }
        };

        var step4Result = ListenerClassifier.Classify(
            8000,
            5433,
            isOwnerReadable: true,
            pgProc,
            processes,
            servicesByPid,
            Array.Empty<VisibleWindowInfo>(),
            Array.Empty<PublishedPortBinding>(),
            DevBoxPid,
            WindowsDir);
        Assert.AreEqual(ListenerRoleKind.BackgroundService, step4Result.Role);
        Assert.IsFalse(step4Result.CanStopProcess);
        Assert.AreEqual("postgresql-x64-16", step4Result.ServiceName);
        Assert.AreEqual("Stop-Service -Name 'postgresql-x64-16'", step4Result.CopyableServiceCommand);
    }

    private static PortListenerRow FindRowByPort(IReadOnlyList<PortListenerRow> rows, ushort port)
    {
        foreach (var row in rows)
        {
            if (row.Port == port)
            {
                return row;
            }
        }

        Assert.Fail($"Row for port {port} was not found.");
        return null!;
    }

    private sealed class FakeServiceCatalog : IServiceCatalog
    {
        public IReadOnlyDictionary<int, IReadOnlyList<ServiceInfo>> ReadActiveServicesByPid() =>
            new Dictionary<int, IReadOnlyList<ServiceInfo>>();
    }

    private sealed class FakeWindowEnumerator : IWindowEnumerator
    {
        public IReadOnlyList<VisibleWindowInfo> GetVisibleTopLevelWindows() =>
            Array.Empty<VisibleWindowInfo>();
    }
}
