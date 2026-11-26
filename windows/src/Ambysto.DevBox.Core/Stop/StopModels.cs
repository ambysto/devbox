using System.Collections.Generic;
using Ambysto.DevBox.Core.Ports;
using Ambysto.Kit.Processes;

namespace Ambysto.DevBox.Core.Stop;

public enum StopOutcomeStatus
{
    StoppedPortFree,
    StoppedPortReopened,
    StillRunningAfterTimeout,
    RefusedNotUserOwned,
    RefusedNotPlainUserProcess,
    RefusedProtectedProcess,
    RefusedIdentityChanged,
    RefusedManagedByApp,
    SendSignalFailed
}

public sealed record StopTargetPlan(
    ProcessIdentity TargetIdentity,
    string TargetProcessName,
    string? TargetExecutablePath,
    string? TargetCommandLine,
    string? Project,
    ushort Port,
    bool EscalatedToRunnerParent,
    IReadOnlyList<string> ParentChainDisplay,
    bool IsAllowed,
    StopOutcomeStatus? RefusalStatus,
    string? RefusalReason);

public sealed record StopExecutionResult(
    StopOutcomeStatus Status,
    ushort Port,
    ProcessIdentity TargetIdentity,
    string Message,
    PortListenerRow? ReopenedByRow = null);

public sealed record SessionStopResult(
    StopOutcomeStatus Status,
    string SessionId,
    string Message,
    IReadOnlyList<ProcessRecord> SurvivingProcesses);

public interface IPoliteStopSender
{
    bool SendPoliteStop(ProcessIdentity targetIdentity);
}

public interface IProcessIdentityVerifier
{
    ProcessRecord? ReadProcess(ProcessIdentity identity);
    IReadOnlyList<ListeningSocket> ReadAllListeningSockets(ProcessSnapshot snapshot);
    ProcessSnapshot ReadSnapshot();
}

public enum QuitOutcomeStatus
{
    PostedClose,
    RefusedNotGuiApp,
    RefusedProtectedOrSystemApp,
    RefusedIdentityChanged,
    RefusedExecutablePathChanged,
    RefusedNoVisibleWindows,
    PostMessageFailed
}

public sealed record QuitResult(
    QuitOutcomeStatus Status,
    int WindowsSignaled,
    string Message);

public interface IWindowCloseVerifier
{
    ProcessRecord? ReadProcess(ProcessIdentity identity);
    bool PostCloseMessage(nint hwnd);
}
