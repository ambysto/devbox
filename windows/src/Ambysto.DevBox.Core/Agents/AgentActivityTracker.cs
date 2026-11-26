using System;
using System.Collections.Generic;

namespace Ambysto.DevBox.Core.Agents;

public sealed class AgentActivityTracker
{
    public const double BusyCpuThresholdPercent = 10.0;
    public const double RunawayCpuThresholdPercent = 90.0;
    public static readonly TimeSpan BusyWindow = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan FiveMinWindow = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan RunawayWindow = TimeSpan.FromMinutes(10);
    public const double RequiredRunawayCoverageRatio = 0.90;

    private readonly Dictionary<string, List<CpuIntervalSample>> _historyBySession = new(StringComparer.Ordinal);

    public (AgentSessionStatus Status, bool IsCpuRunaway, double? Avg30s, double? Avg5m) RecordAndEvaluate(
        string sessionKey,
        DateTimeOffset timestampUtc,
        double? intervalSeconds,
        double? totalCpuPercent)
    {
        if (string.IsNullOrWhiteSpace(sessionKey) ||
            intervalSeconds is null ||
            intervalSeconds.Value <= 0 ||
            totalCpuPercent is null)
        {
            return (AgentSessionStatus.Idle, false, null, null);
        }

        if (!_historyBySession.TryGetValue(sessionKey, out var samples))
        {
            samples = new List<CpuIntervalSample>();
            _historyBySession[sessionKey] = samples;
        }

        var durationSec = intervalSeconds.Value;
        var startUtc = timestampUtc.AddSeconds(-durationSec);
        samples.Add(new CpuIntervalSample(startUtc, timestampUtc, durationSec, totalCpuPercent.Value));

        var cutoff10m = timestampUtc - RunawayWindow;
        samples.RemoveAll(s => s.EndUtc <= cutoff10m);

        var (avg30s, _) = ComputeWindowAverage(samples, timestampUtc - BusyWindow, timestampUtc);
        var (avg5m, _) = ComputeWindowAverage(samples, timestampUtc - FiveMinWindow, timestampUtc);
        var (avg10m, covered10mSec, allAboveRunaway) = ComputeRunawayWindow(samples, cutoff10m, timestampUtc);

        var status = avg30s is double a30 && a30 > BusyCpuThresholdPercent
            ? AgentSessionStatus.Busy
            : AgentSessionStatus.Idle;

        var requiredSec = RunawayWindow.TotalSeconds * RequiredRunawayCoverageRatio;
        var isCpuRunaway = covered10mSec >= requiredSec &&
                           allAboveRunaway &&
                           avg10m is double a10 &&
                           a10 >= RunawayCpuThresholdPercent;

        return (status, isCpuRunaway, avg30s, avg5m);
    }

    private static (double? WeightedAverage, double CoveredSeconds) ComputeWindowAverage(
        List<CpuIntervalSample> samples,
        DateTimeOffset windowStartUtc,
        DateTimeOffset windowEndUtc)
    {
        double weightedSum = 0;
        double coveredSec = 0;

        foreach (var s in samples)
        {
            var overlapStart = s.StartUtc > windowStartUtc ? s.StartUtc : windowStartUtc;
            var overlapEnd = s.EndUtc < windowEndUtc ? s.EndUtc : windowEndUtc;
            var overlap = (overlapEnd - overlapStart).TotalSeconds;
            if (overlap > 0)
            {
                weightedSum += overlap * s.CpuPercent;
                coveredSec += overlap;
            }
        }

        if (coveredSec <= 0)
        {
            return (null, 0);
        }

        return (weightedSum / coveredSec, coveredSec);
    }

    private static (double? WeightedAverage, double CoveredSeconds, bool AllAboveThreshold) ComputeRunawayWindow(
        List<CpuIntervalSample> samples,
        DateTimeOffset windowStartUtc,
        DateTimeOffset windowEndUtc)
    {
        double weightedSum = 0;
        double coveredSec = 0;
        var allAbove = true;

        foreach (var s in samples)
        {
            var overlapStart = s.StartUtc > windowStartUtc ? s.StartUtc : windowStartUtc;
            var overlapEnd = s.EndUtc < windowEndUtc ? s.EndUtc : windowEndUtc;
            var overlap = (overlapEnd - overlapStart).TotalSeconds;
            if (overlap > 0)
            {
                weightedSum += overlap * s.CpuPercent;
                coveredSec += overlap;
                if (s.CpuPercent < RunawayCpuThresholdPercent)
                {
                    allAbove = false;
                }
            }
        }

        if (coveredSec <= 0)
        {
            return (null, 0, false);
        }

        return (weightedSum / coveredSec, coveredSec, allAbove);
    }

    private readonly record struct CpuIntervalSample(
        DateTimeOffset StartUtc,
        DateTimeOffset EndUtc,
        double DurationSeconds,
        double CpuPercent);
}
