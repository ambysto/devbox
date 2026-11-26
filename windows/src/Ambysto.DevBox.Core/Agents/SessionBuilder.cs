using System;
using System.Collections.Generic;
using Ambysto.DevBox.Core.Ports;
using Ambysto.DevBox.Core.Units;
using Ambysto.Kit.Processes;

namespace Ambysto.DevBox.Core.Agents;

public static class SessionBuilder
{
    public static IReadOnlyList<AgentSessionRow> BuildSessions(
        ProcessSample sample,
        DateTimeOffset nowUtc,
        AgentActivityTracker activityTracker,
        string? userProfilePath = null,
        string? windowsDirectory = null,
        long runawayMemoryThresholdBytes = ByteFormatter.FourGiB)
    {
        if (sample is null)
        {
            throw new ArgumentNullException(nameof(sample));
        }

        if (activityTracker is null)
        {
            throw new ArgumentNullException(nameof(activityTracker));
        }

        var processesByPid = new Dictionary<int, ProcessRecord>();
        foreach (var proc in sample.AllProcesses)
        {
            if (proc.IsReadable)
            {
                processesByPid[proc.Identity.ProcessId] = proc;
            }
        }

        var sampledByPid = new Dictionary<int, SampledProcess>();
        foreach (var sp in sample.Processes)
        {
            if (sp.Process.IsReadable)
            {
                sampledByPid[sp.Process.Identity.ProcessId] = sp;
            }
        }

        var recognitions = new Dictionary<int, AgentRecognition>();
        foreach (var kvp in processesByPid)
        {
            var rec = AgentCatalog.Recognize(kvp.Value, windowsDirectory);
            if (rec is not null)
            {
                recognitions[kvp.Key] = rec;
            }
        }

        if (recognitions.Count == 0)
        {
            return Array.Empty<AgentSessionRow>();
        }

        // Identify session roots: a recognized agent process is a root unless its parent is a recognized agent of the SAME tool
        // (which folds wrapper launchers like `claude --dangerously-skip-permissions` -> `claude` into one session).
        var rootByRecognizedPid = new Dictionary<int, int>();
        foreach (var kvp in recognitions)
        {
            var pid = kvp.Key;
            var rec = kvp.Value;
            var proc = processesByPid[pid];
            if (proc.ParentProcessId is int parentPid &&
                recognitions.TryGetValue(parentPid, out var parentRec) &&
                parentRec.Tool == rec.Tool)
            {
                // Fold into the top-most same-tool parent
                var cursorPid = parentPid;
                var visited = new HashSet<int> { pid, cursorPid };
                while (processesByPid.TryGetValue(cursorPid, out var pProc) &&
                       pProc.ParentProcessId is int grandPid &&
                       visited.Add(grandPid) &&
                       recognitions.TryGetValue(grandPid, out var grandRec) &&
                       grandRec.Tool == rec.Tool)
                {
                    cursorPid = grandPid;
                }

                rootByRecognizedPid[pid] = cursorPid;
            }
            else
            {
                rootByRecognizedPid[pid] = pid;
            }
        }

        // Roll every process in processesByPid up to its NEAREST recognized agent ancestor
        var membersByRootPid = new Dictionary<int, List<ProcessRecord>>();
        foreach (var kvp in rootByRecognizedPid)
        {
            var rootPid = kvp.Value;
            if (!membersByRootPid.ContainsKey(rootPid))
            {
                membersByRootPid[rootPid] = new List<ProcessRecord>();
            }
        }

        foreach (var proc in processesByPid.Values)
        {
            var assignedRoot = FindNearestSessionRootPid(proc, processesByPid, rootByRecognizedPid);
            if (assignedRoot is int rPid && membersByRootPid.TryGetValue(rPid, out var list))
            {
                list.Add(proc);
            }
        }

        var rootPids = new List<int>(membersByRootPid.Keys);
        rootPids.Sort();

        var results = new List<AgentSessionRow>(rootPids.Count);
        double? intervalSeconds = null;
        foreach (var sp in sample.Processes)
        {
            if (sp.Deltas is { IntervalNanoseconds: > 0 } deltas)
            {
                intervalSeconds = deltas.IntervalNanoseconds / 1_000_000_000.0;
                break;
            }
        }

        foreach (var rootPid in rootPids)
        {
            var rootProc = processesByPid[rootPid];
            var rootRec = recognitions[rootPid];
            var members = membersByRootPid[rootPid];
            members.Sort(static (a, b) => a.Identity.ProcessId.CompareTo(b.Identity.ProcessId));

            var nodes = new List<AgentProcessNode>(members.Count);
            long totalMemory = 0;
            double sumCpu = 0;
            var hasCpuSample = false;

            foreach (var m in members)
            {
                var mem = m.Usage?.MemoryBytes ?? 0L;
                totalMemory += mem;
                double? procCpu = null;
                if (sampledByPid.TryGetValue(m.Identity.ProcessId, out var sp) && sp.CpuPercent is double c)
                {
                    procCpu = c;
                    sumCpu += c;
                    hasCpuSample = true;
                }

                nodes.Add(new AgentProcessNode(m.Identity, m.Name, m.ExecutablePath, procCpu, mem));
            }

            double? currentCpu = intervalSeconds is not null && hasCpuSample ? sumCpu : null;
            var sessionKey = $"{rootRec.Tool}:{rootProc.Identity.ProcessId}:{rootProc.Identity.StartTimeTicks}";

            var (status, isCpuRunaway, avg30s, avg5m) = activityTracker.RecordAndEvaluate(
                sessionKey,
                nowUtc,
                intervalSeconds,
                currentCpu);

            var isMemRunaway = totalMemory > runawayMemoryThresholdBytes;
            var isRunaway = isCpuRunaway || isMemRunaway;
            string? runawayReason = null;
            if (isCpuRunaway && isMemRunaway)
            {
                runawayReason = "High CPU (>= 90% for 10m) and memory (> 4 GB)";
            }
            else if (isCpuRunaway)
            {
                runawayReason = "CPU >= 90% for 10 minutes";
            }
            else if (isMemRunaway)
            {
                runawayReason = $"Memory {ByteFormatter.FormatBytes(totalMemory)} exceeds {ByteFormatter.FormatBytes(runawayMemoryThresholdBytes)}";
            }

            // Orphaned codex app-server check: if root is codex app-server and its parent is not a live process in the snapshot,
            // treat it as an orphaned user session that can be stopped directly.
            var managedByApp = rootRec.ManagedByApp;
            if (rootRec.IsCodexAppServer)
            {
                var hasLiveParent = rootProc.ParentProcessId is int pPid && processesByPid.ContainsKey(pPid);
                if (!hasLiveParent)
                {
                    managedByApp = null;
                }
            }

            var canStopSession = managedByApp is null;

            DateTimeOffset startTimeUtc = nowUtc;
            if (rootProc.Identity.StartTimeTicks > 0)
            {
                try
                {
                    startTimeUtc = DateTimeOffset.FromFileTime(rootProc.Identity.StartTimeTicks);
                }
                catch
                {
                    startTimeUtc = nowUtc;
                }
            }

            var uptime = nowUtc > startTimeUtc ? nowUtc - startTimeUtc : TimeSpan.Zero;
            var project = ProjectResolver.ResolveProjectDisplay(rootProc.WorkingDirectory, userProfilePath);

            results.Add(new AgentSessionRow(
                sessionKey,
                rootRec.Tool,
                rootRec.DisplayLabel,
                rootProc.Identity,
                rootProc.Name,
                project,
                rootProc.WorkingDirectory,
                startTimeUtc,
                uptime,
                currentCpu,
                avg30s,
                avg5m,
                totalMemory,
                nodes.Count,
                status,
                isRunaway,
                runawayReason,
                managedByApp,
                canStopSession,
                nodes));
        }

        return results;
    }

    private static int? FindNearestSessionRootPid(
        ProcessRecord proc,
        IReadOnlyDictionary<int, ProcessRecord> processesByPid,
        IReadOnlyDictionary<int, int> rootByRecognizedPid)
    {
        var visited = new HashSet<int>();
        ProcessRecord? current = proc;
        while (current is not null && visited.Add(current.Identity.ProcessId))
        {
            if (rootByRecognizedPid.TryGetValue(current.Identity.ProcessId, out var rootPid))
            {
                return rootPid;
            }

            if (current.ParentProcessId is not int parentPid ||
                !processesByPid.TryGetValue(parentPid, out var parent))
            {
                break;
            }

            current = parent;
        }

        return null;
    }
}
