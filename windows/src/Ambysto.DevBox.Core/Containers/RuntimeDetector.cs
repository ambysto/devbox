using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace Ambysto.DevBox.Core.Containers;

public sealed class RuntimeDetector
{
    private readonly string _userProfilePath;
    private readonly string _localAppDataPath;
    private readonly Func<string, bool> _pipeOrFileExists;
    private readonly Func<string, string?> _resolveCanonicalPath;
    private readonly string? _explicitDockerCliPath;

    public RuntimeDetector(
        string userProfilePath,
        string localAppDataPath,
        Func<string, bool>? pipeOrFileExists = null,
        Func<string, string?>? resolveCanonicalPath = null,
        string? explicitDockerCliPath = null)
    {
        _userProfilePath = userProfilePath ?? string.Empty;
        _localAppDataPath = localAppDataPath ?? string.Empty;
        _pipeOrFileExists = pipeOrFileExists ?? DefaultPipeOrFileExists;
        _resolveCanonicalPath = resolveCanonicalPath ?? DefaultResolveCanonicalPath;
        _explicitDockerCliPath = explicitDockerCliPath;
    }

    public IReadOnlyList<ContainerRuntimeInfo> DetectRuntimes()
    {
        var cliPath = ResolveDockerCliPath();
        var defaultDiskPaths = GetDefaultWslDiskPaths();
        var candidates = new List<(string Id, string DisplayName, ContainerRuntimeKind Kind, string EndpointUri, string RawPath, IReadOnlyList<string> DiskPaths)>
        {
            (
                "docker-desktop-linux",
                "Docker Desktop",
                ContainerRuntimeKind.DockerDesktop,
                @"npipe:////./pipe/dockerDesktopLinuxEngine",
                @"\\.\pipe\dockerDesktopLinuxEngine",
                defaultDiskPaths
            ),
            (
                "docker-desktop",
                "Docker Desktop",
                ContainerRuntimeKind.DockerDesktop,
                @"npipe:////./pipe/docker_engine",
                @"\\.\pipe\docker_engine",
                defaultDiskPaths
            )
        };

        var colimaSock = Path.Combine(_userProfilePath, ".colima", "default", "docker.sock");
        candidates.Add((
            "colima",
            "Colima",
            ContainerRuntimeKind.Colima,
            "unix://" + colimaSock.Replace('\\', '/'),
            colimaSock,
            new[] { Path.Combine(_userProfilePath, ".colima", "_lima", "colima", "diffdisk") }));

        var results = new List<ContainerRuntimeInfo>();
        var seenCanonical = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var cand in candidates)
        {
            if (!_pipeOrFileExists(cand.RawPath))
            {
                continue;
            }

            var canonical = (_resolveCanonicalPath(cand.RawPath) ?? cand.RawPath).Trim().ToLowerInvariant();
            if (!seenCanonical.Add(canonical))
            {
                continue;
            }

            results.Add(new ContainerRuntimeInfo(
                cand.Id,
                cand.DisplayName,
                cand.Kind,
                cand.EndpointUri,
                canonical,
                IsRemote: false,
                cand.DiskPaths,
                cliPath));
        }

        // Inspect ~/.docker/contexts/meta/*/meta.json
        var contextsRoot = Path.Combine(_userProfilePath, ".docker", "contexts", "meta");
        if (Directory.Exists(contextsRoot))
        {
            string[] dirs;
            try
            {
                dirs = Directory.GetDirectories(contextsRoot);
            }
            catch
            {
                dirs = Array.Empty<string>();
            }

            Array.Sort(dirs, StringComparer.OrdinalIgnoreCase);
            foreach (var dir in dirs)
            {
                var metaFile = Path.Combine(dir, "meta.json");
                if (!File.Exists(metaFile))
                {
                    continue;
                }

                try
                {
                    var json = File.ReadAllText(metaFile);
                    using var doc = JsonDocument.Parse(json);
                    var root = doc.RootElement;
                    var name = root.TryGetProperty("Name", out var nameProp) ? nameProp.GetString() : null;
                    if (string.IsNullOrWhiteSpace(name))
                    {
                        continue;
                    }

                    if (!root.TryGetProperty("Endpoints", out var endpoints) ||
                        !endpoints.TryGetProperty("docker", out var dockerEp) ||
                        !dockerEp.TryGetProperty("Host", out var hostProp))
                    {
                        continue;
                    }

                    var host = hostProp.GetString();
                    if (string.IsNullOrWhiteSpace(host))
                    {
                        continue;
                    }

                    if (IsRemoteHost(host, out var rawLocalPath))
                    {
                        // Remote contexts (ssh://, non-loopback tcp://) are never actionable local runtimes
                        continue;
                    }

                    if (!_pipeOrFileExists(rawLocalPath))
                    {
                        continue;
                    }

                    var canonical = (_resolveCanonicalPath(rawLocalPath) ?? rawLocalPath).Trim().ToLowerInvariant();
                    if (!seenCanonical.Add(canonical))
                    {
                        continue;
                    }

                    results.Add(new ContainerRuntimeInfo(
                        $"context-{name}",
                        $"Docker ({name})",
                        ContainerRuntimeKind.DockerContext,
                        host,
                        canonical,
                        IsRemote: false,
                        defaultDiskPaths,
                        cliPath));
                }
                catch
                {
                    // Ignore malformed context metadata
                }
            }
        }

        return results;
    }

    private IReadOnlyList<string> GetDefaultWslDiskPaths()
    {
        if (string.IsNullOrWhiteSpace(_localAppDataPath))
        {
            return Array.Empty<string>();
        }

        return new[]
        {
            Path.Combine(_localAppDataPath, "Docker", "wsl", "disk", "docker_data.vhdx"),
            Path.Combine(_localAppDataPath, "Docker", "wsl", "data", "ext4.vhdx")
        };
    }

    private string? ResolveDockerCliPath()
    {
        if (!string.IsNullOrWhiteSpace(_explicitDockerCliPath) && Path.IsPathRooted(_explicitDockerCliPath))
        {
            return _explicitDockerCliPath;
        }

        var candidates = new[]
        {
            @"C:\Program Files\Docker\Docker\resources\bin\docker.exe",
            string.IsNullOrWhiteSpace(_localAppDataPath)
                ? string.Empty
                : Path.Combine(_localAppDataPath, "Programs", "Docker", "Docker", "resources", "bin", "docker.exe")
        };

        foreach (var path in candidates)
        {
            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
            {
                return path;
            }
        }

        return @"C:\Program Files\Docker\Docker\resources\bin\docker.exe";
    }

    private static bool IsRemoteHost(string host, out string rawLocalPath)
    {
        rawLocalPath = string.Empty;
        var trimmed = host.Trim();
        if (trimmed.StartsWith("ssh://", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (trimmed.StartsWith("npipe://", StringComparison.OrdinalIgnoreCase))
        {
            var idx = trimmed.IndexOf("/pipe/", StringComparison.OrdinalIgnoreCase);
            if (idx >= 0)
            {
                var pipeName = trimmed.Substring(idx + "/pipe/".Length).Trim('/');
                rawLocalPath = @"\\.\pipe\" + pipeName;
                return false;
            }
        }

        if (trimmed.StartsWith("unix://", StringComparison.OrdinalIgnoreCase))
        {
            rawLocalPath = trimmed.Substring("unix://".Length);
            return false;
        }

        return true;
    }

    private static bool DefaultPipeOrFileExists(string path)
    {
        try
        {
            if (path.StartsWith(@"\\.\pipe\", StringComparison.OrdinalIgnoreCase))
            {
                var pipeName = path.Substring(@"\\.\pipe\".Length);
                var pipes = Directory.GetFiles(@"\\.\pipe\", pipeName);
                return pipes.Length > 0;
            }

            return File.Exists(path);
        }
        catch
        {
            return false;
        }
    }

    private static string? DefaultResolveCanonicalPath(string path) => path.Trim().ToLowerInvariant();
}
