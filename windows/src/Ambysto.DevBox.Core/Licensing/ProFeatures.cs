using System;
using System.Collections.Generic;
using Ambysto.DevBox.Core.Agents;
using Ambysto.DevBox.Core.Containers;
using Ambysto.DevBox.Core.Ports;
using Ambysto.DevBox.Core.Pro;
using Ambysto.DevBox.Core.Units;

namespace Ambysto.DevBox.Core.Licensing;

/// <summary>Decides which background alerts a refresh raises (docs/spec/05-free-pro.md, Pro). The real one is in the private module.</summary>
public interface IDevBoxAlertEvaluator
{
    /// <summary>Resets the baseline when the entitlement changes.</summary>
    void OnEntitlementChanged(bool isPro);

    /// <summary>The alerts raised by this refresh; none when <paramref name="isPro"/> is false.</summary>
    IReadOnlyList<DevBoxAlert> Evaluate(
        IReadOnlyList<PortListenerRow> portRows,
        IReadOnlyList<EngineCountsSnapshot> runtimes,
        IReadOnlyList<AgentSessionRow> agentSessions,
        DateTimeOffset nowUtc,
        bool isPro,
        bool runawayAlertEnabled = true,
        bool containerStorageAlertEnabled = true,
        bool newPublicListenerAlertEnabled = true,
        long containerStorageThresholdBytes = ByteFormatter.TwentyGiB);
}

/// <summary>The 7-day history of ports and sessions (Pro). The real one is in the private module.</summary>
public interface IHistoryStore
{
    /// <summary>The folder that holds one file per day.</summary>
    string HistoryDirectoryPath { get; }

    /// <summary>Deletes the files older than the retention; returns how many.</summary>
    int PruneOldFiles(DateOnly today);

    /// <summary>Records a snapshot when the port set changed or the interval has passed; true when one was written.</summary>
    bool RecordIfDue(DateTimeOffset nowUtc, IReadOnlyList<PortListenerRow> ports, IReadOnlyList<AgentSessionRow> sessions);

    /// <summary>The snapshots of the last seven days.</summary>
    IReadOnlyList<HistorySnapshotEntry> ReadLastSevenDays(DateOnly today);
}

/// <summary>The three Pro features, behind one seam. The public build has <see cref="NoProFeatures"/>; a release build adds the
/// private module, which implements this. The licence check, the key box and the controls a key unlocks stay in the public code and
/// decide only whether the locked state shows.</summary>
public interface IProFeatures
{
    /// <summary>False when this build holds no Pro features.</summary>
    bool Available { get; }

    /// <summary>A background-alert evaluator; null when unavailable.</summary>
    IDevBoxAlertEvaluator? CreateAlertEvaluator();

    /// <summary>The history store for <paramref name="historyDirectoryPath"/>; null when unavailable.</summary>
    IHistoryStore? CreateHistoryStore(string historyDirectoryPath);

    /// <summary>The readout of what is running as Markdown; null when unavailable.</summary>
    string? FormatMarkdown(
        DateTimeOffset nowUtc,
        IReadOnlyList<PortListenerRow> ports,
        IReadOnlyList<EngineCountsSnapshot> runtimes,
        IReadOnlyDictionary<string, EngineSizesSnapshot> sizesByRuntimeId,
        IReadOnlyList<AgentSessionRow> agents);

    /// <summary>The readout of what is running as JSON; null when unavailable.</summary>
    string? FormatJson(
        DateTimeOffset nowUtc,
        IReadOnlyList<PortListenerRow> ports,
        IReadOnlyList<EngineCountsSnapshot> runtimes,
        IReadOnlyDictionary<string, EngineSizesSnapshot> sizesByRuntimeId,
        IReadOnlyList<AgentSessionRow> agents);
}

/// <summary>The public build: no Pro feature is available, whatever the key says.</summary>
public sealed class NoProFeatures : IProFeatures
{
    /// <summary>The one instance.</summary>
    public static NoProFeatures Instance { get; } = new();

    private NoProFeatures()
    {
    }

    /// <inheritdoc />
    public bool Available => false;

    /// <inheritdoc />
    public IDevBoxAlertEvaluator? CreateAlertEvaluator() => null;

    /// <inheritdoc />
    public IHistoryStore? CreateHistoryStore(string historyDirectoryPath) => null;

    /// <inheritdoc />
    public string? FormatMarkdown(DateTimeOffset nowUtc, IReadOnlyList<PortListenerRow> ports, IReadOnlyList<EngineCountsSnapshot> runtimes, IReadOnlyDictionary<string, EngineSizesSnapshot> sizesByRuntimeId, IReadOnlyList<AgentSessionRow> agents) => null;

    /// <inheritdoc />
    public string? FormatJson(DateTimeOffset nowUtc, IReadOnlyList<PortListenerRow> ports, IReadOnlyList<EngineCountsSnapshot> runtimes, IReadOnlyDictionary<string, EngineSizesSnapshot> sizesByRuntimeId, IReadOnlyList<AgentSessionRow> agents) => null;
}
