using System;
using System.Collections.Generic;
using Ambysto.DevBox.Core.Agents;
using Ambysto.DevBox.Core.Ports;

namespace Ambysto.DevBox.Core.Pro;

// The data the Pro features and the public app share. The features themselves are in the private module.

public enum DevBoxAlertKind
{
    RunawaySession,
    ContainerStorage,
    NewPublicListener
}

public sealed record DevBoxAlert(
    DevBoxAlertKind Kind,
    string SubjectKey,
    string Title,
    string Body,
    DateTimeOffset TriggeredAtUtc);

public sealed record HistoryPortItem(
    ushort Port,
    string ProcessName,
    ListenerAddressClass Reachability,
    string? Project);

public sealed record HistorySessionItem(
    AgentToolKind Tool,
    string? Project,
    double? CpuPercent,
    long MemoryBytes);

public sealed record HistorySnapshotEntry(
    DateTimeOffset TimestampUtc,
    IReadOnlyList<HistoryPortItem> Ports,
    IReadOnlyList<HistorySessionItem> Sessions);
