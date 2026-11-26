using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace Ambysto.DevBox.Core.Ports;

public interface IServiceCatalog
{
    IReadOnlyDictionary<int, IReadOnlyList<ServiceInfo>> ReadActiveServicesByPid();
}

public sealed class ServiceCatalog : IServiceCatalog
{
    private const uint SC_MANAGER_ENUMERATE_SERVICE = 0x0004;
    private const int SC_ENUM_PROCESS_INFO = 0;
    private const uint SERVICE_WIN32 = 0x00000030;
    private const uint SERVICE_ACTIVE = 0x00000001;
    private const int ERROR_MORE_DATA = 234;

    public IReadOnlyDictionary<int, IReadOnlyList<ServiceInfo>> ReadActiveServicesByPid()
    {
        var result = new Dictionary<int, List<ServiceInfo>>();
        var scm = OpenSCManagerW(null, null, SC_MANAGER_ENUMERATE_SERVICE);
        if (scm == nint.Zero)
        {
            return CopyToReadOnly(result);
        }

        try
        {
            uint resumeHandle = 0;
            _ = EnumServicesStatusExW(
                scm,
                SC_ENUM_PROCESS_INFO,
                SERVICE_WIN32,
                SERVICE_ACTIVE,
                nint.Zero,
                0,
                out var bytesNeeded,
                out _,
                ref resumeHandle,
                null);

            if (bytesNeeded == 0)
            {
                return CopyToReadOnly(result);
            }

            var allocSize = bytesNeeded + 4096;
            var buffer = Marshal.AllocHGlobal((int)allocSize);
            try
            {
                resumeHandle = 0;
                var ok = EnumServicesStatusExW(
                    scm,
                    SC_ENUM_PROCESS_INFO,
                    SERVICE_WIN32,
                    SERVICE_ACTIVE,
                    buffer,
                    allocSize,
                    out _,
                    out var servicesReturned,
                    ref resumeHandle,
                    null);

                if (!ok && Marshal.GetLastWin32Error() != ERROR_MORE_DATA)
                {
                    return CopyToReadOnly(result);
                }

                var stride = Marshal.SizeOf<ENUM_SERVICE_STATUS_PROCESSW>();
                for (var i = 0; i < servicesReturned; i++)
                {
                    var itemPtr = nint.Add(buffer, i * stride);
                    var entry = Marshal.PtrToStructure<ENUM_SERVICE_STATUS_PROCESSW>(itemPtr);
                    var pid = (int)entry.ServiceStatusProcess.dwProcessId;
                    if (pid <= 0)
                    {
                        continue;
                    }

                    var serviceName = Marshal.PtrToStringUni(entry.lpServiceName) ?? string.Empty;
                    var displayName = Marshal.PtrToStringUni(entry.lpDisplayName) ?? serviceName;
                    if (string.IsNullOrWhiteSpace(serviceName))
                    {
                        continue;
                    }

                    if (!result.TryGetValue(pid, out var list))
                    {
                        list = new List<ServiceInfo>();
                        result[pid] = list;
                    }

                    list.Add(new ServiceInfo(serviceName, displayName, pid));
                }
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
        finally
        {
            _ = CloseServiceHandle(scm);
        }

        return CopyToReadOnly(result);
    }

    private static IReadOnlyDictionary<int, IReadOnlyList<ServiceInfo>> CopyToReadOnly(
        Dictionary<int, List<ServiceInfo>> map)
    {
        var ro = new Dictionary<int, IReadOnlyList<ServiceInfo>>(map.Count);
        foreach (var kvp in map)
        {
            ro[kvp.Key] = kvp.Value;
        }

        return ro;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SERVICE_STATUS_PROCESS
    {
        public uint dwServiceType;
        public uint dwCurrentState;
        public uint dwControlsAccepted;
        public uint dwWin32ExitCode;
        public uint dwServiceSpecificExitCode;
        public uint dwCheckPoint;
        public uint dwWaitHint;
        public uint dwProcessId;
        public uint dwServiceFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ENUM_SERVICE_STATUS_PROCESSW
    {
        public nint lpServiceName;
        public nint lpDisplayName;
        public SERVICE_STATUS_PROCESS ServiceStatusProcess;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint OpenSCManagerW(string? lpMachineName, string? lpDatabaseName, uint dwDesiredAccess);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumServicesStatusExW(
        nint hSCManager,
        int infoLevel,
        uint dwServiceType,
        uint dwServiceState,
        nint lpServices,
        uint cbBufSize,
        out uint pcbBytesNeeded,
        out uint lpServicesReturned,
        ref uint lpResumeHandle,
        string? pszGroupName);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseServiceHandle(nint hSCObject);
}
