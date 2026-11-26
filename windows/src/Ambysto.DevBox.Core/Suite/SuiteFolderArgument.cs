using System;
using System.IO;
using Ambysto.Kit.Safety;

namespace Ambysto.DevBox.Core.Suite;

public static class SuiteFolderArgument
{
    public const string FlagName = "--suite-folder";

    public static string? TryResolveTempSuiteFolder(string? candidatePath, string? tempRootPath = null)
    {
        if (string.IsNullOrWhiteSpace(candidatePath))
        {
            return null;
        }

        string fullCandidate;
        string fullTempRoot;
        try
        {
            fullCandidate = Path.GetFullPath(candidatePath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            fullTempRoot = Path.GetFullPath(tempRootPath ?? Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch
        {
            return null;
        }

        if (string.IsNullOrWhiteSpace(fullCandidate) || string.IsNullOrWhiteSpace(fullTempRoot))
        {
            return null;
        }

        if (string.Equals(fullCandidate, fullTempRoot, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var prefix = fullTempRoot + Path.DirectorySeparatorChar;
        if (!fullCandidate.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        // Refuse if candidate or any existing ancestor under tempRoot is a reparse point
        var current = fullCandidate;
        while (!string.IsNullOrEmpty(current) &&
               !string.Equals(current, fullTempRoot, StringComparison.OrdinalIgnoreCase))
        {
            if (Directory.Exists(current) || File.Exists(current))
            {
                try
                {
                    var attrs = File.GetAttributes(current);
                    if ((attrs & FileAttributes.ReparsePoint) != 0)
                    {
                        return null;
                    }

                    var facts = FileFacts.Read(current);
                    if (!facts.Succeeded || facts.FailureReason == RefusalReason.LinkOrSpecialFile)
                    {
                        return null;
                    }
                }
                catch
                {
                    return null;
                }
            }

            var parent = Path.GetDirectoryName(current);
            if (string.IsNullOrEmpty(parent) || string.Equals(parent, current, StringComparison.OrdinalIgnoreCase))
            {
                break;
            }

            current = parent.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }

        return fullCandidate;
    }
}
