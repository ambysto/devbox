using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Ambysto.DevBox.Core.Agents;
using Ambysto.DevBox.Core.Ports;
using Ambysto.DevBox.Core.Stop;
using Ambysto.Kit.Processes;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Ambysto.DevBox.Core.Tests;

[TestClass]
public sealed class StopperAndAppQuitterTests
{
    private const string TestSid = "S-1-5-21-1000-2000-3000-1001";
    private const string WindowsDir = @"C:\Windows";
    private const int DevBoxPid = 9999;

    private static ProcessRecord MakeProcess(
        int pid,
        string name,
        string? exePath,
        string? commandLine,
        int? parentPid = null,
        int sessionId = 1,
        long startTicks = 133700000000000000L,
        IReadOnlyList<string>? args = null)
    {
        var counters = new ProcessCounters(40L * 1024L * 1024L, 500_000_000L, 0L, 0L);
        return ProcessRecord.Readable(
            new ProcessIdentity(pid, startTicks),
            parentPid,
            name,
            sessionId,
            TestSid,
            exePath,
            @"C:\Users\alice\work\demo",
            commandLine,
            args ?? Array.Empty<string>(),
            counters);
    }

    private static PortListenerRow MakePortRow(
        ProcessRecord proc,
        ushort port,
        ListenerRoleKind role = ListenerRoleKind.PlainUserProcess,
        bool isOwnerReadable = true)
    {
        var classification = new ListenerClassification(
            role,
            CanStopProcess: role == ListenerRoleKind.PlainUserProcess,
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

        return new PortListenerRow(
            proc.Identity.ProcessId,
            isOwnerReadable ? proc.Identity : null,
            proc.Name,
            isOwnerReadable,
            port,
            new[] { "127.0.0.1" },
            ListenerAddressClass.ThisPCOnly,
            "This PC only",
            "demo",
            proc.WorkingDirectory,
            proc.CommandLine,
            DateTimeOffset.UtcNow,
            1.0,
            40L * 1024L * 1024L,
            classification);
    }

    [TestMethod]
    public void BuildStopPlan_RefusesUnreadableNonPlainAndProtectedProcesses()
    {
        var stopper = new Stopper(new FakeVerifier(), new FakePoliteStopSender(), DevBoxPid, WindowsDir);

        var nodeProc = MakeProcess(1001, "node.exe", @"C:\Program Files\nodejs\node.exe", "node server.js");
        var processes = new Dictionary<int, ProcessRecord> { [1001] = nodeProc };

        var unreadableRow = MakePortRow(nodeProc, 3000, ListenerRoleKind.UnreadableOrOtherUser, isOwnerReadable: false);
        var unreadablePlan = stopper.BuildStopPlan(unreadableRow, processes);
        Assert.IsFalse(unreadablePlan.IsAllowed);
        Assert.AreEqual(StopOutcomeStatus.RefusedNotUserOwned, unreadablePlan.RefusalStatus);

        var serviceRow = MakePortRow(nodeProc, 3000, ListenerRoleKind.BackgroundService, isOwnerReadable: true);
        var servicePlan = stopper.BuildStopPlan(serviceRow, processes);
        Assert.IsFalse(servicePlan.IsAllowed);
        Assert.AreEqual(StopOutcomeStatus.RefusedNotPlainUserProcess, servicePlan.RefusalStatus);

        var pwshProc = MakeProcess(1002, "pwsh.exe", @"C:\Program Files\PowerShell\7\pwsh.exe", "pwsh.exe");
        processes[1002] = pwshProc;
        var protectedRow = MakePortRow(pwshProc, 3000, ListenerRoleKind.PlainUserProcess, isOwnerReadable: true);
        var protectedPlan = stopper.BuildStopPlan(protectedRow, processes);
        Assert.IsFalse(protectedPlan.IsAllowed);
        Assert.AreEqual(StopOutcomeStatus.RefusedProtectedProcess, protectedPlan.RefusalStatus);
    }

    [TestMethod]
    public void BuildStopPlan_ClimbsThroughCommandWrapperToRunnerAndStopsBeforeInteractiveShell()
    {
        // Tree: outerRunner (2000) -> interactivePwsh (2001) -> npmRunner (2002) -> cmdWrapper (2003) -> leafNode (2004)
        // Must climb from 2004 through 2003 to 2002 (npm), and MUST NOT climb past interactivePwsh (2001) to 2000 (hand mutation c).
        var outerRunner = MakeProcess(
            2000,
            "node.exe",
            @"C:\Program Files\nodejs\node.exe",
            "node node_modules/turbo/bin/turbo run dev");
        var interactivePwsh = MakeProcess(
            2001,
            "pwsh.exe",
            @"C:\Program Files\PowerShell\7\pwsh.exe",
            @"""C:\Program Files\PowerShell\7\pwsh.exe""",
            parentPid: 2000,
            args: new[] { @"C:\Program Files\PowerShell\7\pwsh.exe" });
        var npmRunner = MakeProcess(
            2002,
            "node.exe",
            @"C:\Program Files\nodejs\node.exe",
            @"node ""C:\Program Files\nodejs\node_modules\npm\bin\npm-cli.js"" run dev",
            parentPid: 2001);
        var cmdWrapper = MakeProcess(
            2003,
            "cmd.exe",
            @"C:\Windows\System32\cmd.exe",
            @"cmd.exe /d /s /c ""vite""",
            parentPid: 2002,
            args: new[] { "cmd.exe", "/d", "/s", "/c", "vite" });
        var leafNode = MakeProcess(
            2004,
            "node.exe",
            @"C:\Program Files\nodejs\node.exe",
            "node dist/server.js",
            parentPid: 2003);

        var processes = new Dictionary<int, ProcessRecord>
        {
            [2000] = outerRunner,
            [2001] = interactivePwsh,
            [2002] = npmRunner,
            [2003] = cmdWrapper,
            [2004] = leafNode
        };

        var stopper = new Stopper(new FakeVerifier(), new FakePoliteStopSender(), DevBoxPid, WindowsDir);
        var row = MakePortRow(leafNode, 3000);
        var plan = stopper.BuildStopPlan(row, processes);

        Assert.IsTrue(plan.IsAllowed);
        Assert.IsTrue(plan.EscalatedToRunnerParent);
        Assert.AreEqual(npmRunner.Identity, plan.TargetIdentity);

        // Also test when leaf is directly under interactive shell with a runner above the interactive shell:
        // outerRunner (2000) -> interactivePwsh (2001) -> directNode (2005)
        var directNode = MakeProcess(
            2005,
            "node.exe",
            @"C:\Program Files\nodejs\node.exe",
            "node index.js",
            parentPid: 2001);
        processes[2005] = directNode;
        var directPlan = stopper.BuildStopPlan(MakePortRow(directNode, 3001), processes);
        Assert.IsTrue(directPlan.IsAllowed);
        Assert.IsFalse(directPlan.EscalatedToRunnerParent);
        Assert.AreEqual(directNode.Identity, directPlan.TargetIdentity);
    }

    [TestMethod]
    public void BuildStopPlan_TwoListenerGuard_DoesNotClimbToSharedParentOnAnotherPort()
    {
        var sharedRunner = MakeProcess(
            3000,
            "node.exe",
            @"C:\Program Files\nodejs\node.exe",
            "node node_modules/concurrently/dist/bin/concurrently.js");
        var child3000 = MakeProcess(
            3001,
            "node.exe",
            @"C:\Program Files\nodejs\node.exe",
            "node api-server.js",
            parentPid: 3000);
        var child4000 = MakeProcess(
            3002,
            "node.exe",
            @"C:\Program Files\nodejs\node.exe",
            "node web-server.js",
            parentPid: 3000);

        var processes = new Dictionary<int, ProcessRecord>
        {
            [3000] = sharedRunner,
            [3001] = child3000,
            [3002] = child4000
        };

        var row3000 = MakePortRow(child3000, 3000);
        var row4000 = MakePortRow(child4000, 4000);
        var allRows = new List<PortListenerRow> { row3000, row4000 };

        var stopper = new Stopper(new FakeVerifier(), new FakePoliteStopSender(), DevBoxPid, WindowsDir);
        var plan = stopper.BuildStopPlan(row3000, processes, allRows);

        Assert.IsTrue(plan.IsAllowed);
        Assert.IsFalse(plan.EscalatedToRunnerParent);
        Assert.AreEqual(child3000.Identity, plan.TargetIdentity);
    }

    [TestMethod]
    public async Task ExecuteStopAsync_RechecksIdentityBeforeSendingAndReportsAllThreeOutcomes()
    {
        var targetProc = MakeProcess(
            4001,
            "node.exe",
            @"C:\Program Files\nodejs\node.exe",
            "node server.js",
            startTicks: 100_000L);
        var processes = new Dictionary<int, ProcessRecord> { [4001] = targetProc };
        var row = MakePortRow(targetProc, 3000);

        // 1. Identity changed right before signaling (kills hand mutation a)
        var changedProc = MakeProcess(
            4001,
            "node.exe",
            @"C:\Program Files\nodejs\node.exe",
            "node server.js",
            startTicks: 200_000L);
        var verifierChanged = new FakeVerifier
        {
            ReadProcessFunc = id => id.ProcessId == 4001 && id.StartTimeTicks == 100_000L ? changedProc : null
        };
        var senderChanged = new FakePoliteStopSender();
        var stopperChanged = new Stopper(
            verifierChanged,
            senderChanged,
            DevBoxPid,
            WindowsDir,
            TimeSpan.FromMilliseconds(60),
            TimeSpan.FromMilliseconds(15));
        var plan = stopperChanged.BuildStopPlan(row, processes);

        var resultChanged = await stopperChanged.ExecuteStopAsync(plan);
        Assert.AreEqual(StopOutcomeStatus.RefusedIdentityChanged, resultChanged.Status);
        Assert.AreEqual(0, senderChanged.SignaledIdentities.Count);

        // 2. Target exits and port 3000 is free -> StoppedPortFree
        var aliveOnFirstCheck = true;
        var verifierFree = new FakeVerifier
        {
            ReadProcessFunc = id =>
            {
                if (id != targetProc.Identity)
                {
                    return null;
                }

                if (aliveOnFirstCheck)
                {
                    aliveOnFirstCheck = false;
                    return targetProc;
                }

                return null;
            },
            ReadSocketsFunc = _ => Array.Empty<ListeningSocket>()
        };
        var senderFree = new FakePoliteStopSender();
        var stopperFree = new Stopper(
            verifierFree,
            senderFree,
            DevBoxPid,
            WindowsDir,
            TimeSpan.FromMilliseconds(100),
            TimeSpan.FromMilliseconds(15));

        var resultFree = await stopperFree.ExecuteStopAsync(plan);
        Assert.AreEqual(StopOutcomeStatus.StoppedPortFree, resultFree.Status);
        Assert.AreEqual("Stopped. Port 3000 is free.", resultFree.Message);
        Assert.AreEqual(1, senderFree.SignaledIdentities.Count);

        // 3. Target exits, but port 3000 is immediately reopened by nodemon -> StoppedPortReopened
        var aliveBeforeSignal = true;
        var respawnedProc = MakeProcess(
            4002,
            "nodemon",
            @"C:\Program Files\nodejs\node.exe",
            "nodemon server.js",
            startTicks: 300_000L);
        var verifierReopened = new FakeVerifier
        {
            ReadProcessFunc = id =>
            {
                if (id == targetProc.Identity && aliveBeforeSignal)
                {
                    aliveBeforeSignal = false;
                    return targetProc;
                }

                return null;
            },
            ReadSnapshotFunc = () => new ProcessSnapshot(new[] { respawnedProc }, 0),
            ReadSocketsFunc = _ => new[]
            {
                new ListeningSocket(
                    4002,
                    respawnedProc.Identity,
                    "nodemon",
                    true,
                    3000,
                    SocketAddressFamily.IPv4,
                    "127.0.0.1",
                    SocketAddressClass.Loopback)
            }
        };
        var senderReopened = new FakePoliteStopSender();
        var stopperReopened = new Stopper(
            verifierReopened,
            senderReopened,
            DevBoxPid,
            WindowsDir,
            TimeSpan.FromMilliseconds(100),
            TimeSpan.FromMilliseconds(15));

        var resultReopened = await stopperReopened.ExecuteStopAsync(plan);
        Assert.AreEqual(StopOutcomeStatus.StoppedPortReopened, resultReopened.Status);
        Assert.AreEqual("Stopped, but port 3000 is open again — nodemon started it again.", resultReopened.Message);

        // 4. Target still running after timeout -> StillRunningAfterTimeout
        var verifierTimeout = new FakeVerifier
        {
            ReadProcessFunc = id => id == targetProc.Identity ? targetProc : null,
            ReadSocketsFunc = _ => new[]
            {
                new ListeningSocket(
                    4001,
                    targetProc.Identity,
                    "node.exe",
                    true,
                    3000,
                    SocketAddressFamily.IPv4,
                    "127.0.0.1",
                    SocketAddressClass.Loopback)
            }
        };
        var senderTimeout = new FakePoliteStopSender();
        var stopperTimeout = new Stopper(
            verifierTimeout,
            senderTimeout,
            DevBoxPid,
            WindowsDir,
            TimeSpan.FromMilliseconds(60),
            TimeSpan.FromMilliseconds(15));

        var resultTimeout = await stopperTimeout.ExecuteStopAsync(plan);
        Assert.AreEqual(StopOutcomeStatus.StillRunningAfterTimeout, resultTimeout.Status);
        Assert.AreEqual("Still running after 10 s — it may be saving its work; check its terminal.", resultTimeout.Message);
    }

    [TestMethod]
    public async Task ExecuteStopSessionAsync_RefusesAppManagedAndSignalsRootFirstThenReverseMembers()
    {
        var rootId = new ProcessIdentity(5000, 100L);
        var child1Id = new ProcessIdentity(5001, 101L);
        var child2Id = new ProcessIdentity(5002, 102L);

        var rootProc = MakeProcess(5000, "claude.exe", @"C:\Users\alice\.local\bin\claude.exe", "claude", startTicks: 100L);
        var child1Proc = MakeProcess(5001, "node.exe", @"C:\Program Files\nodejs\node.exe", "node mcp1.js", parentPid: 5000, startTicks: 101L);
        var child2Proc = MakeProcess(5002, "node.exe", @"C:\Program Files\nodejs\node.exe", "node mcp2.js", parentPid: 5000, startTicks: 102L);

        var managedSession = new AgentSessionRow(
            "cursor:5000",
            AgentToolKind.Cursor,
            "Cursor",
            rootId,
            "Cursor.exe",
            null,
            null,
            DateTimeOffset.UtcNow,
            TimeSpan.FromMinutes(5),
            2.0,
            2.0,
            2.0,
            100_000_000L,
            1,
            AgentSessionStatus.Idle,
            false,
            null,
            ManagedByApp: "Cursor",
            CanStopSession: false,
            new[] { new AgentProcessNode(rootId, "Cursor.exe", @"C:\Users\alice\AppData\Local\Programs\cursor\Cursor.exe", 2.0, 100_000_000L) });

        var sender = new FakePoliteStopSender();
        var verifier = new FakeVerifier();
        var stopper = new Stopper(verifier, sender, DevBoxPid, WindowsDir, TimeSpan.FromMilliseconds(60), TimeSpan.FromMilliseconds(15));

        var refusedResult = await stopper.ExecuteStopSessionAsync(managedSession);
        Assert.AreEqual(StopOutcomeStatus.RefusedManagedByApp, refusedResult.Status);
        Assert.AreEqual(0, sender.SignaledIdentities.Count);

        // Stoppable session where child2 survives until timeout
        var stoppableSession = new AgentSessionRow(
            "claude:5000",
            AgentToolKind.ClaudeCode,
            "Claude Code",
            rootId,
            "claude.exe",
            "demo",
            @"C:\Users\alice\work\demo",
            DateTimeOffset.UtcNow,
            TimeSpan.FromMinutes(10),
            5.0,
            5.0,
            5.0,
            200_000_000L,
            3,
            AgentSessionStatus.Idle,
            false,
            null,
            ManagedByApp: null,
            CanStopSession: true,
            new[]
            {
                new AgentProcessNode(rootId, "claude.exe", rootProc.ExecutablePath, 1.0, 80_000_000L),
                new AgentProcessNode(child1Id, "node.exe", child1Proc.ExecutablePath, 2.0, 60_000_000L),
                new AgentProcessNode(child2Id, "node.exe", child2Proc.ExecutablePath, 2.0, 60_000_000L)
            });

        var signaledSet = new HashSet<ProcessIdentity>();
        verifier.ReadProcessFunc = id =>
        {
            if (id == child2Id)
            {
                return child2Proc; // child2 survives even after being signaled
            }

            if (signaledSet.Contains(id))
            {
                return null;
            }

            if (id == rootId)
            {
                return rootProc;
            }

            if (id == child1Id)
            {
                return child1Proc;
            }

            return null;
        };
        sender.OnSignal = id => signaledSet.Add(id);

        var sessionResult = await stopper.ExecuteStopSessionAsync(stoppableSession);
        Assert.AreEqual(StopOutcomeStatus.StillRunningAfterTimeout, sessionResult.Status);
        Assert.AreEqual(3, sender.SignaledIdentities.Count);
        Assert.AreEqual(rootId, sender.SignaledIdentities[0]);
        Assert.AreEqual(child2Id, sender.SignaledIdentities[1]);
        Assert.AreEqual(child1Id, sender.SignaledIdentities[2]);
        Assert.AreEqual(1, sessionResult.SurvivingProcesses.Count);
        Assert.AreEqual(child2Id, sessionResult.SurvivingProcesses[0].Identity);
    }

    [TestMethod]
    public void AppQuitter_RechecksIdentityAndExecutablePathAndRefusesProtectedApps()
    {
        var appIdentity = new ProcessIdentity(6100, 500_000L);
        var expectedExe = @"C:\Users\alice\AppData\Local\Programs\TablePlus\TablePlus.exe";
        var liveApp = MakeProcess(6100, "TablePlus.exe", expectedExe, "TablePlus.exe", startTicks: 500_000L);

        var windowEnum = new FakeWindowEnumerator(new[] { new VisibleWindowInfo((nint)0x5001, 6100) });

        // 1. Identity changed -> RefusedIdentityChanged (kills hand mutation h)
        var changedTicksProc = MakeProcess(6100, "TablePlus.exe", expectedExe, "TablePlus.exe", startTicks: 999_999L);
        var closeVerifier1 = new FakeWindowCloseVerifier(_ => changedTicksProc);
        var quitter1 = new AppQuitter(windowEnum, closeVerifier1, DevBoxPid, WindowsDir);
        var res1 = quitter1.RequestGracefulQuit(appIdentity, expectedExe, "TablePlus");
        Assert.AreEqual(QuitOutcomeStatus.RefusedIdentityChanged, res1.Status);
        Assert.AreEqual(0, closeVerifier1.ClosedHwnds.Count);

        // 2. ExecutablePath changed -> RefusedExecutablePathChanged (kills hand mutation h)
        var wrongExeProc = MakeProcess(6100, "TablePlus.exe", @"C:\Temp\evil.exe", "evil.exe", startTicks: 500_000L);
        var closeVerifier2 = new FakeWindowCloseVerifier(_ => wrongExeProc);
        var quitter2 = new AppQuitter(windowEnum, closeVerifier2, DevBoxPid, WindowsDir);
        var res2 = quitter2.RequestGracefulQuit(appIdentity, expectedExe, "TablePlus");
        Assert.AreEqual(QuitOutcomeStatus.RefusedExecutablePathChanged, res2.Status);
        Assert.AreEqual(0, closeVerifier2.ClosedHwnds.Count);

        // 3. Protected app (explorer.exe) -> RefusedProtectedOrSystemApp
        var explorerIdentity = new ProcessIdentity(6200, 500_000L);
        var explorerExe = @"C:\Windows\explorer.exe";
        var explorerProc = MakeProcess(6200, "explorer.exe", explorerExe, "explorer.exe", startTicks: 500_000L);
        var explorerWindowEnum = new FakeWindowEnumerator(new[] { new VisibleWindowInfo((nint)0x6001, 6200) });
        var closeVerifier3 = new FakeWindowCloseVerifier(_ => explorerProc);
        var quitter3 = new AppQuitter(explorerWindowEnum, closeVerifier3, DevBoxPid, WindowsDir);
        var res3 = quitter3.RequestGracefulQuit(explorerIdentity, explorerExe, "Explorer");
        Assert.AreEqual(QuitOutcomeStatus.RefusedProtectedOrSystemApp, res3.Status);
        Assert.AreEqual(0, closeVerifier3.ClosedHwnds.Count);

        // 4. Valid GUI app -> PostedClose
        var closeVerifier4 = new FakeWindowCloseVerifier(id => id == appIdentity ? liveApp : null);
        var quitter4 = new AppQuitter(windowEnum, closeVerifier4, DevBoxPid, WindowsDir);
        var res4 = quitter4.RequestGracefulQuit(appIdentity, expectedExe, "TablePlus");
        Assert.AreEqual(QuitOutcomeStatus.PostedClose, res4.Status);
        Assert.AreEqual(1, res4.WindowsSignaled);
        Assert.AreEqual(1, closeVerifier4.ClosedHwnds.Count);
    }

    [TestMethod]
    [TestCategory("Console")]
    public void LiveWindowsCatalogs_EnumerateActiveServicesAndTopLevelWindows()
    {
        var serviceCatalog = new ServiceCatalog();
        var servicesByPid = serviceCatalog.ReadActiveServicesByPid();
        Assert.IsNotNull(servicesByPid);
        Assert.IsTrue(servicesByPid.Count > 0, "Expected at least one active Windows service via EnumServicesStatusExW.");

        var windowEnumerator = new WindowEnumerator();
        var windows = windowEnumerator.GetVisibleTopLevelWindows();
        Assert.IsNotNull(windows);
    }

    private sealed class FakePoliteStopSender : IPoliteStopSender
    {
        public List<ProcessIdentity> SignaledIdentities { get; } = new();
        public Action<ProcessIdentity>? OnSignal { get; set; }

        public bool SendPoliteStop(ProcessIdentity targetIdentity)
        {
            SignaledIdentities.Add(targetIdentity);
            OnSignal?.Invoke(targetIdentity);
            return true;
        }
    }

    private sealed class FakeVerifier : IProcessIdentityVerifier
    {
        public Func<ProcessIdentity, ProcessRecord?> ReadProcessFunc { get; set; } = _ => null;
        public Func<ProcessSnapshot, IReadOnlyList<ListeningSocket>> ReadSocketsFunc { get; set; } = _ => Array.Empty<ListeningSocket>();
        public Func<ProcessSnapshot> ReadSnapshotFunc { get; set; } = () => new ProcessSnapshot(Array.Empty<ProcessRecord>(), 0);

        public ProcessRecord? ReadProcess(ProcessIdentity identity) => ReadProcessFunc(identity);
        public IReadOnlyList<ListeningSocket> ReadAllListeningSockets(ProcessSnapshot snapshot) => ReadSocketsFunc(snapshot);
        public ProcessSnapshot ReadSnapshot() => ReadSnapshotFunc();
    }

    private sealed class FakeWindowEnumerator : IWindowEnumerator
    {
        private readonly IReadOnlyList<VisibleWindowInfo> _windows;

        public FakeWindowEnumerator(IReadOnlyList<VisibleWindowInfo> windows)
        {
            _windows = windows;
        }

        public IReadOnlyList<VisibleWindowInfo> GetVisibleTopLevelWindows() => _windows;
    }

    private sealed class FakeWindowCloseVerifier : IWindowCloseVerifier
    {
        private readonly Func<ProcessIdentity, ProcessRecord?> _readProcess;

        public FakeWindowCloseVerifier(Func<ProcessIdentity, ProcessRecord?> readProcess)
        {
            _readProcess = readProcess;
        }

        public List<nint> ClosedHwnds { get; } = new();

        public ProcessRecord? ReadProcess(ProcessIdentity identity) => _readProcess(identity);

        public bool PostCloseMessage(nint hwnd)
        {
            ClosedHwnds.Add(hwnd);
            return true;
        }
    }
}
