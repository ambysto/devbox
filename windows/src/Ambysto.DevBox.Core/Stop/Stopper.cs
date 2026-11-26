using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Ambysto.DevBox.Core.Agents;
using Ambysto.DevBox.Core.Ports;
using Ambysto.Kit.Processes;

namespace Ambysto.DevBox.Core.Stop;

public sealed class Win32ProcessIdentityVerifier : IProcessIdentityVerifier
{
    private readonly ProcessReader _reader = new();
    private readonly ListeningSockets _sockets = new();

    public ProcessRecord? ReadProcess(ProcessIdentity identity) => _reader.Read(identity);

    public IReadOnlyList<ListeningSocket> ReadAllListeningSockets(ProcessSnapshot snapshot) =>
        _sockets.ReadAll(snapshot);

    public ProcessSnapshot ReadSnapshot() => _reader.ReadSnapshot();
}

public sealed class Stopper
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan DefaultPollInterval = TimeSpan.FromMilliseconds(250);

    private const uint CTRL_C_EVENT = 0;
    private const uint CTRL_BREAK_EVENT = 1;
    private const uint WM_CLOSE = 0x0010;

    private readonly IProcessIdentityVerifier _verifier;
    private readonly IPoliteStopSender _politeStopSender;
    private readonly int _currentDevBoxProcessId;
    private readonly string? _windowsDirectory;
    private readonly TimeSpan _timeout;
    private readonly TimeSpan _pollInterval;

    public Stopper(
        IProcessIdentityVerifier verifier,
        IPoliteStopSender politeStopSender,
        int currentDevBoxProcessId,
        string? windowsDirectory = null,
        TimeSpan? timeout = null,
        TimeSpan? pollInterval = null)
    {
        _verifier = verifier ?? throw new ArgumentNullException(nameof(verifier));
        _politeStopSender = politeStopSender ?? throw new ArgumentNullException(nameof(politeStopSender));
        _currentDevBoxProcessId = currentDevBoxProcessId;
        _windowsDirectory = windowsDirectory;
        _timeout = timeout ?? DefaultTimeout;
        _pollInterval = pollInterval ?? DefaultPollInterval;
    }

    public static IPoliteStopSender CreateWin32PoliteStopSender(IWindowEnumerator? windowEnumerator = null) =>
        new Win32PoliteStopSender(windowEnumerator ?? new WindowEnumerator());

    public StopTargetPlan BuildStopPlan(
        PortListenerRow row,
        IReadOnlyDictionary<int, ProcessRecord> processesByPid,
        IReadOnlyList<PortListenerRow>? allPortRows = null)
    {
        var fallbackIdentity = row.ProcessIdentity ?? new ProcessIdentity(Math.Max(1, row.ProcessId), 1L);

        if (!row.IsOwnerReadable ||
            row.ProcessIdentity is null ||
            !processesByPid.TryGetValue(row.ProcessId, out var listenerProc) ||
            !listenerProc.IsReadable ||
            listenerProc.Identity != row.ProcessIdentity.Value)
        {
            return new StopTargetPlan(
                fallbackIdentity,
                row.ProcessName,
                null,
                row.CommandLine,
                row.Project,
                row.Port,
                EscalatedToRunnerParent: false,
                Array.Empty<string>(),
                IsAllowed: false,
                StopOutcomeStatus.RefusedNotUserOwned,
                "Process is not owned by the current user or is no longer readable.");
        }

        if (row.Classification.Role != ListenerRoleKind.PlainUserProcess)
        {
            return new StopTargetPlan(
                listenerProc.Identity,
                listenerProc.Name,
                listenerProc.ExecutablePath,
                listenerProc.CommandLine,
                row.Project,
                row.Port,
                EscalatedToRunnerParent: false,
                new[] { listenerProc.Name },
                IsAllowed: false,
                StopOutcomeStatus.RefusedNotPlainUserProcess,
                "Only plain user processes can be stopped directly.");
        }

        if (IsDisallowedTarget(listenerProc))
        {
            return new StopTargetPlan(
                listenerProc.Identity,
                listenerProc.Name,
                listenerProc.ExecutablePath,
                listenerProc.CommandLine,
                row.Project,
                row.Port,
                EscalatedToRunnerParent: false,
                new[] { listenerProc.Name },
                IsAllowed: false,
                StopOutcomeStatus.RefusedProtectedProcess,
                "Protected system, shell, or DevBox processes cannot be stopped.");
        }

        var otherPortAncestorPids = CollectOtherPortAncestorPids(row.Port, allPortRows, processesByPid);
        var chosenTarget = listenerProc;
        var chain = new List<string> { listenerProc.Name };
        var pendingNames = new List<string>();
        var visited = new HashSet<int> { listenerProc.Identity.ProcessId };

        var current = listenerProc;
        while (current.ParentProcessId is int parentPid &&
               visited.Add(parentPid) &&
               processesByPid.TryGetValue(parentPid, out var parent) &&
               parent.IsReadable)
        {
            if (otherPortAncestorPids.Contains(parent.Identity.ProcessId))
            {
                break;
            }

            if (ProtectedProcessRules.IsInteractiveOrWrapperShell(parent, out var isWrapper))
            {
                if (!isWrapper)
                {
                    // Stop climbing immediately before any interactive shell
                    break;
                }

                // Command wrapper (e.g. cmd.exe /c): may pass through only if a runner/watcher ancestor exists above it
                pendingNames.Add(parent.Name);
                current = parent;
                continue;
            }

            if (IsDisallowedTarget(parent))
            {
                break;
            }

            if (ProtectedProcessRules.IsRunnerOrWatcher(parent) || IsSameBinaryMaster(listenerProc, parent))
            {
                foreach (var pending in pendingNames)
                {
                    chain.Add(pending);
                }

                pendingNames.Clear();
                chain.Add(parent.Name);
                chosenTarget = parent;
                current = parent;
                continue;
            }

            break;
        }

        var escalated = chosenTarget.Identity != listenerProc.Identity;
        return new StopTargetPlan(
            chosenTarget.Identity,
            chosenTarget.Name,
            chosenTarget.ExecutablePath,
            chosenTarget.CommandLine,
            row.Project,
            row.Port,
            escalated,
            chain,
            IsAllowed: true,
            RefusalStatus: null,
            RefusalReason: null);
    }

    public async Task<StopExecutionResult> ExecuteStopAsync(
        StopTargetPlan plan,
        CancellationToken cancellationToken = default)
    {
        if (!plan.IsAllowed)
        {
            var status = plan.RefusalStatus ?? StopOutcomeStatus.RefusedNotPlainUserProcess;
            return new StopExecutionResult(
                status,
                plan.Port,
                plan.TargetIdentity,
                plan.RefusalReason ?? "Refused to stop target process.");
        }

        // Re-check ProcessIdentity (PID + StartTimeTicks) right before sending polite stop signal
        var liveBeforeSignal = _verifier.ReadProcess(plan.TargetIdentity);
        if (liveBeforeSignal is null ||
            !liveBeforeSignal.IsReadable ||
            liveBeforeSignal.Identity != plan.TargetIdentity)
        {
            return new StopExecutionResult(
                StopOutcomeStatus.RefusedIdentityChanged,
                plan.Port,
                plan.TargetIdentity,
                "Refused: process exited or PID was reused before the stop signal was sent.");
        }

        if (IsDisallowedTarget(liveBeforeSignal))
        {
            return new StopExecutionResult(
                StopOutcomeStatus.RefusedProtectedProcess,
                plan.Port,
                plan.TargetIdentity,
                "Refused: target process is protected.");
        }

        if (!_politeStopSender.SendPoliteStop(plan.TargetIdentity))
        {
            return new StopExecutionResult(
                StopOutcomeStatus.SendSignalFailed,
                plan.Port,
                plan.TargetIdentity,
                "Could not deliver polite stop signal to the process.");
        }

        var stopwatch = Stopwatch.StartNew();
        while (true)
        {
            var stillAlive = _verifier.ReadProcess(plan.TargetIdentity);
            var targetExited = stillAlive is null || stillAlive.Identity != plan.TargetIdentity;

            var snapshot = _verifier.ReadSnapshot();
            var sockets = _verifier.ReadAllListeningSockets(snapshot);
            var portBinding = FindSocketOnPort(sockets, plan.Port);

            if (targetExited && portBinding is null)
            {
                return new StopExecutionResult(
                    StopOutcomeStatus.StoppedPortFree,
                    plan.Port,
                    plan.TargetIdentity,
                    $"Stopped. Port {plan.Port} is free.");
            }

            if (targetExited && portBinding is not null && portBinding.ProcessIdentity != plan.TargetIdentity)
            {
                var reopenedName = string.IsNullOrWhiteSpace(portBinding.ProcessName)
                    ? $"PID {portBinding.ProcessId}"
                    : portBinding.ProcessName;
                return new StopExecutionResult(
                    StopOutcomeStatus.StoppedPortReopened,
                    plan.Port,
                    plan.TargetIdentity,
                    $"Stopped, but port {plan.Port} is open again — {reopenedName} started it again.");
            }

            if (stopwatch.Elapsed >= _timeout)
            {
                if (targetExited && portBinding is not null)
                {
                    var reopenedName = string.IsNullOrWhiteSpace(portBinding.ProcessName)
                        ? $"PID {portBinding.ProcessId}"
                        : portBinding.ProcessName;
                    return new StopExecutionResult(
                        StopOutcomeStatus.StoppedPortReopened,
                        plan.Port,
                        plan.TargetIdentity,
                        $"Stopped, but port {plan.Port} is open again — {reopenedName} started it again.");
                }

                return new StopExecutionResult(
                    StopOutcomeStatus.StillRunningAfterTimeout,
                    plan.Port,
                    plan.TargetIdentity,
                    "Still running after 10 s — it may be saving its work; check its terminal.");
            }

            await Task.Delay(_pollInterval, cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task<SessionStopResult> ExecuteStopSessionAsync(
        AgentSessionRow session,
        CancellationToken cancellationToken = default)
    {
        if (session.ManagedByApp is not null || !session.CanStopSession)
        {
            return new SessionStopResult(
                StopOutcomeStatus.RefusedManagedByApp,
                session.SessionKey,
                $"Managed by {session.ManagedByApp ?? "application"} — quit {session.ManagedByApp ?? "the app"} to end this session.",
                Array.Empty<ProcessRecord>());
        }

        var orderedMembers = new List<AgentProcessNode>(session.MemberProcesses.Count);
        AgentProcessNode? rootNode = null;
        foreach (var node in session.MemberProcesses)
        {
            if (node.Identity == session.RootIdentity)
            {
                rootNode = node;
                break;
            }
        }

        if (rootNode is not null)
        {
            orderedMembers.Add(rootNode);
        }
        else
        {
            orderedMembers.Add(new AgentProcessNode(session.RootIdentity, session.RootProcessName, null, null, 0L));
        }

        for (var i = session.MemberProcesses.Count - 1; i >= 0; i--)
        {
            var member = session.MemberProcesses[i];
            if (member.Identity != session.RootIdentity)
            {
                orderedMembers.Add(member);
            }
        }

        var anySignaled = false;
        foreach (var node in orderedMembers)
        {
            var live = _verifier.ReadProcess(node.Identity);
            if (live is null || !live.IsReadable || live.Identity != node.Identity)
            {
                continue;
            }

            if (node.ExecutablePath is not null &&
                live.ExecutablePath is not null &&
                !string.Equals(node.ExecutablePath, live.ExecutablePath, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (IsDisallowedTarget(live))
            {
                continue;
            }

            if (_politeStopSender.SendPoliteStop(node.Identity))
            {
                anySignaled = true;
            }
        }

        if (!anySignaled)
        {
            return new SessionStopResult(
                StopOutcomeStatus.RefusedIdentityChanged,
                session.SessionKey,
                "Session processes already exited or changed identity before signaling.",
                Array.Empty<ProcessRecord>());
        }

        var stopwatch = Stopwatch.StartNew();
        while (true)
        {
            var survivors = new List<ProcessRecord>();
            foreach (var node in orderedMembers)
            {
                var live = _verifier.ReadProcess(node.Identity);
                if (live is not null && live.Identity == node.Identity)
                {
                    survivors.Add(live);
                }
            }

            if (survivors.Count == 0)
            {
                return new SessionStopResult(
                    StopOutcomeStatus.StoppedPortFree,
                    session.SessionKey,
                    $"Stopped {session.DisplayLabel} session.",
                    Array.Empty<ProcessRecord>());
            }

            if (stopwatch.Elapsed >= _timeout)
            {
                return new SessionStopResult(
                    StopOutcomeStatus.StillRunningAfterTimeout,
                    session.SessionKey,
                    "Still running after 10 s — some processes in the session did not exit.",
                    survivors);
            }

            await Task.Delay(_pollInterval, cancellationToken).ConfigureAwait(false);
        }
    }

    private bool IsDisallowedTarget(ProcessRecord process)
    {
        if (process.Identity.ProcessId <= 4 ||
            process.Identity.ProcessId == _currentDevBoxProcessId ||
            process.SessionId == 0)
        {
            return true;
        }

        var baseName = ProtectedProcessRules.StripExeSuffix(process.Name);
        if (process.SessionId > 0 &&
            (string.Equals(baseName, "ssh", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(baseName, "curl", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(baseName, "tar", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(baseName, "python", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(baseName, "python3", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(baseName, "node", StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        return ProtectedProcessRules.IsProtectedProcess(process, _currentDevBoxProcessId, _windowsDirectory);
    }

    private static bool IsSameBinaryMaster(ProcessRecord child, ProcessRecord parent)
    {
        if (!string.IsNullOrWhiteSpace(child.ExecutablePath) &&
            !string.IsNullOrWhiteSpace(parent.ExecutablePath))
        {
            return string.Equals(child.ExecutablePath, parent.ExecutablePath, StringComparison.OrdinalIgnoreCase);
        }

        return string.Equals(
            ProtectedProcessRules.StripExeSuffix(child.Name),
            ProtectedProcessRules.StripExeSuffix(parent.Name),
            StringComparison.OrdinalIgnoreCase);
    }

    private static HashSet<int> CollectOtherPortAncestorPids(
        ushort targetPort,
        IReadOnlyList<PortListenerRow>? allPortRows,
        IReadOnlyDictionary<int, ProcessRecord> processesByPid)
    {
        var set = new HashSet<int>();
        if (allPortRows is null)
        {
            return set;
        }

        foreach (var row in allPortRows)
        {
            if (row.Port == targetPort)
            {
                continue;
            }

            var visited = new HashSet<int>();
            var currentPid = row.ProcessId;
            while (visited.Add(currentPid))
            {
                set.Add(currentPid);
                if (!processesByPid.TryGetValue(currentPid, out var proc) ||
                    proc.ParentProcessId is not int parentPid)
                {
                    break;
                }

                currentPid = parentPid;
            }
        }

        return set;
    }

    private static ListeningSocket? FindSocketOnPort(IReadOnlyList<ListeningSocket> sockets, ushort port)
    {
        foreach (var s in sockets)
        {
            if (s.Port == port)
            {
                return s;
            }
        }

        return null;
    }

    private sealed class Win32PoliteStopSender : IPoliteStopSender
    {
        private readonly IWindowEnumerator _windowEnumerator;
        private readonly ProcessReader _reader = new();

        public Win32PoliteStopSender(IWindowEnumerator windowEnumerator)
        {
            _windowEnumerator = windowEnumerator;
        }

        public bool SendPoliteStop(ProcessIdentity targetIdentity)
        {
            var live = _reader.Read(targetIdentity);
            if (live is null || !live.IsReadable || live.Identity != targetIdentity)
            {
                return false;
            }

            var pid = targetIdentity.ProcessId;
            var signaledWindow = false;
            foreach (var win in _windowEnumerator.GetVisibleTopLevelWindows())
            {
                if (win.ProcessId == pid)
                {
                    if (PostMessageW(win.Hwnd, WM_CLOSE, nint.Zero, nint.Zero))
                    {
                        signaledWindow = true;
                    }
                }
            }

            var signaledConsole = SendConsoleStopSignal((uint)pid);
            return signaledWindow || signaledConsole;
        }

        private static bool SendConsoleStopSignal(uint targetPid)
        {
            if (GetConsoleWindow() != nint.Zero)
            {
                // Caller already owns a console (e.g. test runner): send CTRL_BREAK_EVENT to target process group only.
                return GenerateConsoleCtrlEvent(CTRL_BREAK_EVENT, targetPid);
            }

            if (!AttachConsole(targetPid))
            {
                return false;
            }

            try
            {
                _ = SetConsoleCtrlHandler(nint.Zero, true);
                var sentBreak = GenerateConsoleCtrlEvent(CTRL_BREAK_EVENT, targetPid);
                var sentCtrlC = GenerateConsoleCtrlEvent(CTRL_C_EVENT, 0);
                return sentBreak || sentCtrlC;
            }
            finally
            {
                _ = FreeConsole();
                _ = SetConsoleCtrlHandler(nint.Zero, false);
            }
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint GetConsoleWindow();

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AttachConsole(uint dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FreeConsole();

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetConsoleCtrlHandler(nint HandlerRoutine, [MarshalAs(UnmanagedType.Bool)] bool Add);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GenerateConsoleCtrlEvent(uint dwCtrlEvent, uint dwProcessGroupId);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessageW(nint hWnd, uint Msg, nint wParam, nint lParam);
}
