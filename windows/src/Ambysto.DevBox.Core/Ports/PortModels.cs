using System;
using System.Collections.Generic;
using Ambysto.Kit.Processes;

namespace Ambysto.DevBox.Core.Ports;

public enum ListenerAddressClass
{
    ThisPCOnly,
    OneNetwork,
    AllNetworks
}

public enum ListenerRoleKind
{
    UnreadableOrOtherUser,
    SystemProgram,
    ContainerForwarder,
    PartOfApp,
    BackgroundService,
    PlainUserProcess
}

public sealed record ServiceInfo(
    string ServiceName,
    string DisplayName,
    int ProcessId);

public sealed record VisibleWindowInfo(nint Hwnd, int ProcessId);

public sealed record ListenerClassification(
    ListenerRoleKind Role,
    bool CanStopProcess,
    bool CanStopContainer,
    bool CanQuitApp,
    string? ContainerId,
    string? ContainerName,
    string? ContainerRuntimeId,
    string? OwningAppName,
    int? OwningAppRootPid,
    string? ServiceName,
    string? CopyableServiceCommand,
    string? SystemHint);

public sealed record PortListenerRow(
    int ProcessId,
    ProcessIdentity? ProcessIdentity,
    string ProcessName,
    bool IsOwnerReadable,
    ushort Port,
    IReadOnlyList<string> Addresses,
    ListenerAddressClass AddressClass,
    string AddressDisplayLabel,
    string? Project,
    string? WorkingDirectory,
    string? CommandLine,
    DateTimeOffset? StartTimeUtc,
    double? CpuPercent,
    long? MemoryBytes,
    ListenerClassification Classification);

public sealed record PortScanResult(
    IReadOnlyList<PortListenerRow> Rows,
    int ListeningServerCount,
    int OpenToNetworkCount);
