using System;
using System.Collections.Generic;
using Ambysto.DevBox.Core.Containers;
using Ambysto.Kit.Processes;

namespace Ambysto.DevBox.Core.Ports;

public sealed class PortScanner
{
    private readonly IServiceCatalog _serviceCatalog;
    private readonly IWindowEnumerator _windowEnumerator;
    private readonly int _currentDevBoxProcessId;
    private readonly string? _userProfilePath;
    private readonly string? _windowsDirectory;

    public PortScanner(
        IServiceCatalog serviceCatalog,
        IWindowEnumerator windowEnumerator,
        int currentDevBoxProcessId,
        string? userProfilePath = null,
        string? windowsDirectory = null)
    {
        _serviceCatalog = serviceCatalog ?? throw new ArgumentNullException(nameof(serviceCatalog));
        _windowEnumerator = windowEnumerator ?? throw new ArgumentNullException(nameof(windowEnumerator));
        _currentDevBoxProcessId = currentDevBoxProcessId;
        _userProfilePath = userProfilePath;
        _windowsDirectory = windowsDirectory;
    }

    public PortScanResult BuildPortRows(
        ProcessSample sample,
        IReadOnlyList<ListeningSocket> sockets,
        IReadOnlyList<PublishedPortBinding> containerPortBindings)
    {
        var processesByPid = new Dictionary<int, ProcessRecord>();
        foreach (var p in sample.AllProcesses)
        {
            processesByPid[p.Identity.ProcessId] = p;
        }

        var sampledByPid = new Dictionary<int, SampledProcess>();
        foreach (var sp in sample.Processes)
        {
            sampledByPid[sp.Process.Identity.ProcessId] = sp;
        }

        var servicesByPid = _serviceCatalog.ReadActiveServicesByPid();
        var visibleWindows = _windowEnumerator.GetVisibleTopLevelWindows();

        var groups = new Dictionary<(int Pid, ushort Port), List<ListeningSocket>>();
        var groupKeys = new List<(int Pid, ushort Port)>();

        foreach (var sock in sockets)
        {
            if (sock.Port == 0)
            {
                continue;
            }

            var key = (sock.ProcessId, sock.Port);
            if (!groups.TryGetValue(key, out var list))
            {
                list = new List<ListeningSocket>();
                groups[key] = list;
                groupKeys.Add(key);
            }

            list.Add(sock);
        }

        groupKeys.Sort(static (a, b) =>
        {
            var cmp = a.Port.CompareTo(b.Port);
            return cmp != 0 ? cmp : a.Pid.CompareTo(b.Pid);
        });

        var rows = new List<PortListenerRow>(groupKeys.Count);
        var listeningServerCount = 0;
        var openToNetworkCount = 0;

        foreach (var key in groupKeys)
        {
            var groupSockets = groups[key];
            var first = groupSockets[0];
            var isReadable = false;
            ProcessIdentity? identity = null;
            var addressSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var addresses = new List<string>();
            var hasAny = false;
            string? firstSpecificIp = null;

            foreach (var s in groupSockets)
            {
                if (s.IsOwnerReadable)
                {
                    isReadable = true;
                }

                if (identity is null && s.ProcessIdentity is not null)
                {
                    identity = s.ProcessIdentity;
                }

                if (!string.IsNullOrWhiteSpace(s.Address) && addressSet.Add(s.Address))
                {
                    addresses.Add(s.Address);
                }

                if (s.AddressClass == SocketAddressClass.Any)
                {
                    hasAny = true;
                }
                else if (s.AddressClass == SocketAddressClass.Specific && firstSpecificIp is null)
                {
                    firstSpecificIp = s.Address;
                }
            }

            addresses.Sort(StringComparer.OrdinalIgnoreCase);

            ListenerAddressClass addrClass;
            string addrLabel;
            if (hasAny)
            {
                addrClass = ListenerAddressClass.AllNetworks;
                addrLabel = "All networks";
            }
            else if (firstSpecificIp is not null)
            {
                addrClass = ListenerAddressClass.OneNetwork;
                addrLabel = $"Network {firstSpecificIp}";
            }
            else
            {
                addrClass = ListenerAddressClass.ThisPCOnly;
                addrLabel = "This PC only";
            }

            processesByPid.TryGetValue(key.Pid, out var ownerProc);
            if (ownerProc is not null && !ownerProc.IsReadable)
            {
                ownerProc = null;
            }

            sampledByPid.TryGetValue(key.Pid, out var sampledProc);

            var classification = ListenerClassifier.Classify(
                key.Pid,
                key.Port,
                isReadable,
                ownerProc,
                processesByPid,
                servicesByPid,
                visibleWindows,
                containerPortBindings,
                _currentDevBoxProcessId,
                _windowsDirectory);

            var project = ownerProc is not null
                ? ProjectResolver.ResolveProjectDisplay(ownerProc.WorkingDirectory, _userProfilePath)
                : null;

            DateTimeOffset? startUtc = null;
            if (identity is ProcessIdentity id && id.StartTimeTicks > 0)
            {
                try
                {
                    startUtc = DateTimeOffset.FromFileTime(id.StartTimeTicks);
                }
                catch
                {
                    startUtc = null;
                }
            }

            var procName = ownerProc?.Name ?? first.ProcessName ?? $"PID {key.Pid}";
            var cpuPercent = sampledProc?.CpuPercent;
            var memBytes = ownerProc?.Usage?.MemoryBytes;

            var row = new PortListenerRow(
                key.Pid,
                identity,
                procName,
                isReadable,
                key.Port,
                addresses,
                addrClass,
                addrLabel,
                project,
                ownerProc?.WorkingDirectory,
                ownerProc?.CommandLine,
                startUtc,
                cpuPercent,
                memBytes,
                classification);

            rows.Add(row);

            if (isReadable &&
                classification.Role != ListenerRoleKind.SystemProgram &&
                classification.Role != ListenerRoleKind.UnreadableOrOtherUser)
            {
                listeningServerCount++;
                if (addrClass != ListenerAddressClass.ThisPCOnly)
                {
                    openToNetworkCount++;
                }
            }
        }

        return new PortScanResult(rows, listeningServerCount, openToNetworkCount);
    }

    public static (IReadOnlyList<PortListenerRow> Filtered, string? EmptyPortMessage) FilterByQuery(
        IReadOnlyList<PortListenerRow> rows,
        string? query)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return (rows, null);
        }

        var trimmed = query.Trim();
        var isPortNumber = ushort.TryParse(trimmed, out var parsedPort) && parsedPort >= 1;

        var matched = new List<PortListenerRow>();
        foreach (var row in rows)
        {
            if (isPortNumber && row.Port == parsedPort)
            {
                matched.Add(row);
                continue;
            }

            if (row.Port.ToString().Contains(trimmed, StringComparison.OrdinalIgnoreCase) ||
                row.ProcessName.Contains(trimmed, StringComparison.OrdinalIgnoreCase) ||
                (row.Project is not null && row.Project.Contains(trimmed, StringComparison.OrdinalIgnoreCase)) ||
                row.AddressDisplayLabel.Contains(trimmed, StringComparison.OrdinalIgnoreCase) ||
                (row.Classification.ContainerName is not null &&
                 row.Classification.ContainerName.Contains(trimmed, StringComparison.OrdinalIgnoreCase)) ||
                (row.Classification.OwningAppName is not null &&
                 row.Classification.OwningAppName.Contains(trimmed, StringComparison.OrdinalIgnoreCase)) ||
                (row.Classification.ServiceName is not null &&
                 row.Classification.ServiceName.Contains(trimmed, StringComparison.OrdinalIgnoreCase)) ||
                MatchesAnyAddress(row.Addresses, trimmed))
            {
                matched.Add(row);
            }
        }

        if (matched.Count == 0 && isPortNumber)
        {
            return (Array.Empty<PortListenerRow>(), $"Nothing is listening on port {parsedPort}.");
        }

        return (matched, null);
    }

    private static bool MatchesAnyAddress(IReadOnlyList<string> addresses, string query)
    {
        foreach (var addr in addresses)
        {
            if (addr.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
