using System;
using System.IO;

namespace Ambysto.DevBox.Core.Ports;

public static class ProjectResolver
{
    public static string? ResolveProjectDisplay(
        string? workingDirectory,
        string? userProfilePath,
        Func<string, bool>? gitEntryExists = null)
    {
        if (string.IsNullOrWhiteSpace(workingDirectory))
        {
            return null;
        }

        string fullWorking;
        try
        {
            fullWorking = NormalizePath(Path.GetFullPath(workingDirectory));
        }
        catch
        {
            return null;
        }

        var root = NormalizePath(Path.GetPathRoot(fullWorking) ?? string.Empty);
        if (string.Equals(fullWorking, root, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        string? normalizedHome = null;
        if (!string.IsNullOrWhiteSpace(userProfilePath))
        {
            try
            {
                normalizedHome = NormalizePath(Path.GetFullPath(userProfilePath));
            }
            catch
            {
                normalizedHome = null;
            }
        }

        if (normalizedHome is not null &&
            string.Equals(fullWorking, normalizedHome, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var checkGit = gitEntryExists ?? DefaultGitExists;

        var current = fullWorking;
        while (!string.IsNullOrEmpty(current))
        {
            if (string.Equals(current, root, StringComparison.OrdinalIgnoreCase))
            {
                break;
            }

            if (normalizedHome is not null &&
                string.Equals(current, normalizedHome, StringComparison.OrdinalIgnoreCase))
            {
                break;
            }

            try
            {
                var gitCandidate = Path.Combine(current, ".git");
                if (checkGit(gitCandidate))
                {
                    var name = Path.GetFileName(current);
                    if (!string.IsNullOrWhiteSpace(name))
                    {
                        return name;
                    }
                }
            }
            catch (UnauthorizedAccessException)
            {
                break;
            }
            catch (IOException)
            {
                break;
            }

            var parent = Path.GetDirectoryName(current);
            if (string.IsNullOrEmpty(parent) || string.Equals(parent, current, StringComparison.OrdinalIgnoreCase))
            {
                break;
            }

            current = NormalizePath(parent);
        }

        if (normalizedHome is not null &&
            fullWorking.StartsWith(normalizedHome + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            return "~" + fullWorking.Substring(normalizedHome.Length);
        }

        return fullWorking;
    }

    private static bool DefaultGitExists(string gitPath)
    {
        try
        {
            return Directory.Exists(gitPath) || File.Exists(gitPath);
        }
        catch
        {
            return false;
        }
    }

    private static string NormalizePath(string path)
    {
        var trimmed = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (trimmed.Length == 2 && trimmed[1] == ':')
        {
            return trimmed + Path.DirectorySeparatorChar;
        }

        return trimmed;
    }
}
