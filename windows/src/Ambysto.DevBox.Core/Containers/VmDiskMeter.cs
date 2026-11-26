using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;

namespace Ambysto.DevBox.Core.Containers;

public sealed class VmDiskMeter : IVmDiskMeter
{
    private const uint INVALID_FILE_SIZE = 0xFFFFFFFF;
    private const int NO_ERROR = 0;

    public long GetOccupiedBytes(IReadOnlyList<string> diskFilePaths)
    {
        if (diskFilePaths is null || diskFilePaths.Count == 0)
        {
            return 0L;
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long total = 0L;

        foreach (var rawPath in diskFilePaths)
        {
            if (string.IsNullOrWhiteSpace(rawPath))
            {
                continue;
            }

            string fullPath;
            try
            {
                fullPath = Path.GetFullPath(rawPath);
            }
            catch
            {
                continue;
            }

            if (!seen.Add(fullPath) || !File.Exists(fullPath))
            {
                continue;
            }

            var low = GetCompressedFileSizeW(fullPath, out var high);
            if (low != INVALID_FILE_SIZE || Marshal.GetLastWin32Error() == NO_ERROR)
            {
                var compressed = ((long)high << 32) | low;
                if (compressed >= 0)
                {
                    total += compressed;
                    continue;
                }
            }

            if (GetFileAttributesExW(fullPath, 0, out var data))
            {
                var logical = ((long)data.nFileSizeHigh << 32) | data.nFileSizeLow;
                if (logical > 0)
                {
                    total += logical;
                }
            }
        }

        return total;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WIN32_FILE_ATTRIBUTE_DATA
    {
        public uint dwFileAttributes;
        public uint ftCreationTimeLow;
        public uint ftCreationTimeHigh;
        public uint ftLastAccessTimeLow;
        public uint ftLastAccessTimeHigh;
        public uint ftLastWriteTimeLow;
        public uint ftLastWriteTimeHigh;
        public uint nFileSizeHigh;
        public uint nFileSizeLow;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetCompressedFileSizeW(string lpFileName, out uint lpFileSizeHigh);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileAttributesExW(
        string lpFileName,
        int fInfoLevelId,
        out WIN32_FILE_ATTRIBUTE_DATA lpFileInformation);
}
