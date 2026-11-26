using System;
using System.Collections.Generic;
using System.IO;
using Ambysto.DevBox.Core.Containers;
using Ambysto.Kit.Processes;

namespace Ambysto.DevBox.Core.Ports;

public static class ProtectedProcessRules
{
    private static readonly HashSet<string> ProtectedBaseNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "System",
        "Registry",
        "smss",
        "csrss",
        "wininit",
        "services",
        "lsass",
        "svchost",
        "fontdrvhost",
        "dwm",
        "winlogon",
        "sihost",
        "taskhostw",
        "explorer",
        "ShellExperienceHost",
        "StartMenuExperienceHost",
        "SearchHost",
        "RuntimeBroker",
        "conhost",
        "OpenConsole",
        "WindowsTerminal",
        "wt",
        "cmd",
        "powershell",
        "pwsh",
        "bash",
        "sh",
        "zsh",
        "wsl",
        "wslservice",
        "wslhost",
        "AmbystoDevBox"
    };

    private static readonly HashSet<string> ShellBaseNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "cmd",
        "powershell",
        "pwsh",
        "bash",
        "sh",
        "zsh"
    };

    private static readonly HashSet<string> RunnerBaseNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "npm",
        "pnpm",
        "yarn",
        "bun",
        "npx",
        "turbo",
        "nodemon",
        "tsx",
        "ts-node",
        "concurrently",
        "vite",
        "next",
        "webpack",
        "parcel",
        "esbuild",
        "rollup",
        "air"
    };

    public static bool IsProtectedProcess(
        ProcessRecord process,
        int currentDevBoxProcessId,
        string? windowsDirectory = null)
    {
        if (process.Identity.ProcessId <= 4 ||
            process.Identity.ProcessId == currentDevBoxProcessId ||
            process.SessionId == 0)
        {
            return true;
        }

        var baseName = StripExeSuffix(process.Name);
        if (ProtectedBaseNames.Contains(baseName))
        {
            return true;
        }

        var winDir = string.IsNullOrWhiteSpace(windowsDirectory)
            ? Environment.GetFolderPath(Environment.SpecialFolder.Windows)
            : windowsDirectory;

        if (!string.IsNullOrWhiteSpace(process.ExecutablePath) &&
            !string.IsNullOrWhiteSpace(winDir) &&
            IsUnderDirectory(process.ExecutablePath, winDir))
        {
            return true;
        }

        return false;
    }

    public static bool IsInteractiveOrWrapperShell(
        ProcessRecord process,
        out bool isCommandWrapper)
    {
        isCommandWrapper = false;
        var baseName = StripExeSuffix(process.Name);
        if (!ShellBaseNames.Contains(baseName))
        {
            return false;
        }

        if (process.Arguments is not null)
        {
            foreach (var arg in process.Arguments)
            {
                if (IsWrapperFlagOrScript(arg))
                {
                    isCommandWrapper = true;
                    return true;
                }
            }
        }

        var cmd = process.CommandLine;
        if (!string.IsNullOrWhiteSpace(cmd))
        {
            if (ContainsFlagToken(cmd, "/c") ||
                ContainsFlagToken(cmd, "-c") ||
                ContainsFlagToken(cmd, "-Command") ||
                ContainsFlagToken(cmd, "-EncodedCommand") ||
                ContainsFlagToken(cmd, "-File") ||
                cmd.Contains(".cmd", StringComparison.OrdinalIgnoreCase) ||
                cmd.Contains(".bat", StringComparison.OrdinalIgnoreCase) ||
                cmd.Contains(".ps1", StringComparison.OrdinalIgnoreCase))
            {
                isCommandWrapper = true;
            }
        }

        return true;
    }

    public static bool IsRunnerOrWatcher(ProcessRecord process)
    {
        var baseName = StripExeSuffix(process.Name);
        if (RunnerBaseNames.Contains(baseName))
        {
            return true;
        }

        var cmd = process.CommandLine ?? string.Empty;
        if (string.IsNullOrWhiteSpace(cmd))
        {
            return false;
        }

        if (cmd.Contains("npm-cli.js", StringComparison.OrdinalIgnoreCase) ||
            cmd.Contains("npm run", StringComparison.OrdinalIgnoreCase) ||
            cmd.Contains("pnpm ", StringComparison.OrdinalIgnoreCase) ||
            cmd.Contains("yarn ", StringComparison.OrdinalIgnoreCase) ||
            cmd.Contains("bun run", StringComparison.OrdinalIgnoreCase) ||
            cmd.Contains("turbo", StringComparison.OrdinalIgnoreCase) ||
            cmd.Contains("nodemon", StringComparison.OrdinalIgnoreCase) ||
            cmd.Contains("tsx", StringComparison.OrdinalIgnoreCase) ||
            cmd.Contains("ts-node", StringComparison.OrdinalIgnoreCase) ||
            cmd.Contains("concurrently", StringComparison.OrdinalIgnoreCase) ||
            cmd.Contains("vite", StringComparison.OrdinalIgnoreCase) ||
            cmd.Contains("next dev", StringComparison.OrdinalIgnoreCase) ||
            cmd.Contains("next start", StringComparison.OrdinalIgnoreCase) ||
            cmd.Contains("\\next", StringComparison.OrdinalIgnoreCase) ||
            cmd.Contains("/next", StringComparison.OrdinalIgnoreCase) ||
            cmd.Contains("webpack", StringComparison.OrdinalIgnoreCase) ||
            cmd.Contains("dotnet watch", StringComparison.OrdinalIgnoreCase) ||
            cmd.Contains("cargo watch", StringComparison.OrdinalIgnoreCase) ||
            cmd.Contains("flask run", StringComparison.OrdinalIgnoreCase) ||
            (cmd.Contains("uvicorn", StringComparison.OrdinalIgnoreCase) && cmd.Contains("--reload", StringComparison.OrdinalIgnoreCase)) ||
            (cmd.Contains("gunicorn", StringComparison.OrdinalIgnoreCase) && cmd.Contains("--reload", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        return false;
    }

    internal static string StripExeSuffix(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return string.Empty;
        }

        var fileName = Path.GetFileName(name.Trim());
        return fileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? fileName.Substring(0, fileName.Length - 4)
            : fileName;
    }

    internal static bool IsUnderDirectory(string candidatePath, string directoryPath)
    {
        var normDir = directoryPath.TrimEnd('\\', '/');
        if (normDir.Length == 0)
        {
            return false;
        }

        return candidatePath.Equals(normDir, StringComparison.OrdinalIgnoreCase) ||
               candidatePath.StartsWith(normDir + "\\", StringComparison.OrdinalIgnoreCase) ||
               candidatePath.StartsWith(normDir + "/", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsWrapperFlagOrScript(string arg)
    {
        if (string.IsNullOrWhiteSpace(arg))
        {
            return false;
        }

        var trimmed = arg.Trim();
        return string.Equals(trimmed, "/c", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(trimmed, "-c", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(trimmed, "-Command", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(trimmed, "-EncodedCommand", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(trimmed, "-File", StringComparison.OrdinalIgnoreCase) ||
               trimmed.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) ||
               trimmed.EndsWith(".bat", StringComparison.OrdinalIgnoreCase) ||
               trimmed.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase) ||
               trimmed.EndsWith(".sh", StringComparison.OrdinalIgnoreCase);
    }

    private static bool ContainsFlagToken(string commandLine, string flag)
    {
        return commandLine.Contains(" " + flag + " ", StringComparison.OrdinalIgnoreCase) ||
               commandLine.EndsWith(" " + flag, StringComparison.OrdinalIgnoreCase);
    }
}

public static class ListenerClassifier
{
    private static readonly HashSet<string> ContainerForwarderBaseNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "com.docker.backend",
        "vpnkit",
        "wslrelay",
        "wslhost",
        "docker-proxy",
        "limactl",
        "orbstack"
    };

    private static readonly HashSet<string> UserCliToolBaseNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "ssh",
        "curl",
        "tar",
        "python",
        "python3",
        "node"
    };

    private static readonly HashSet<string> TerminalOrShellBaseNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "WindowsTerminal",
        "OpenConsole",
        "conhost",
        "wt",
        "cmd",
        "powershell",
        "pwsh",
        "bash",
        "sh",
        "zsh",
        "mintty",
        "alacritty",
        "wezterm"
    };

    private static readonly HashSet<string> BareCliRuntimeBaseNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "node",
        "python",
        "python3",
        "dotnet",
        "java",
        "ruby",
        "go",
        "php",
        "deno",
        "bun",
        "cargo",
        "rustup",
        "ssh",
        "postgres",
        "mysqld",
        "redis-server"
    };

    public static ListenerClassification Classify(
        int processId,
        ushort port,
        bool isOwnerReadable,
        ProcessRecord? ownerProcess,
        IReadOnlyDictionary<int, ProcessRecord> allProcessesByPid,
        IReadOnlyDictionary<int, IReadOnlyList<ServiceInfo>> servicesByPid,
        IReadOnlyList<VisibleWindowInfo> visibleWindows,
        IReadOnlyList<PublishedPortBinding> containerPortBindings,
        int currentDevBoxProcessId,
        string? windowsDirectory = null,
        Func<string, string?>? appDisplayNameLookup = null)
    {
        // Step 1: Container forwarder check (evaluated BEFORE SystemProgram so OpenSSH / wslrelay forwarding container ports is recognized)
        PublishedPortBinding? matchedBinding = null;
        foreach (var binding in containerPortBindings)
        {
            if (binding.HostPort == port)
            {
                matchedBinding = binding;
                break;
            }
        }

        var isForwarderProcess = ownerProcess is not null && IsContainerForwarderProcess(ownerProcess);
        if (matchedBinding is not null || isForwarderProcess)
        {
            return new ListenerClassification(
                ListenerRoleKind.ContainerForwarder,
                CanStopProcess: false,
                CanStopContainer: matchedBinding is not null,
                CanQuitApp: false,
                matchedBinding?.ContainerId,
                matchedBinding?.ContainerName,
                matchedBinding?.RuntimeId,
                OwningAppName: null,
                OwningAppRootPid: null,
                ServiceName: null,
                CopyableServiceCommand: null,
                SystemHint: null);
        }

        // Step 2: Unreadable or System program check
        if (!isOwnerReadable || ownerProcess is null)
        {
            return new ListenerClassification(
                ListenerRoleKind.UnreadableOrOtherUser,
                CanStopProcess: false,
                CanStopContainer: false,
                CanQuitApp: false,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                "System or other user's process");
        }

        var winDir = string.IsNullOrWhiteSpace(windowsDirectory)
            ? Environment.GetFolderPath(Environment.SpecialFolder.Windows)
            : windowsDirectory;

        if (IsSystemProgram(processId, ownerProcess, winDir))
        {
            return new ListenerClassification(
                ListenerRoleKind.SystemProgram,
                CanStopProcess: false,
                CanStopContainer: false,
                CanQuitApp: false,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                "System program");
        }

        // Step 3: Part of an app check (walks up ancestors stopping before shells/terminals)
        if (visibleWindows.Count > 0)
        {
            var windowPids = new HashSet<int>();
            foreach (var w in visibleWindows)
            {
                windowPids.Add(w.ProcessId);
            }

            var appOwner = FindOwningGuiAppProcess(ownerProcess, allProcessesByPid, windowPids);
            if (appOwner is not null)
            {
                var displayName = (appOwner.ExecutablePath is not null
                    ? appDisplayNameLookup?.Invoke(appOwner.ExecutablePath)
                    : null) ?? ProtectedProcessRules.StripExeSuffix(appOwner.Name);

                var canQuit = !ProtectedProcessRules.IsProtectedProcess(appOwner, currentDevBoxProcessId, winDir);
                return new ListenerClassification(
                    ListenerRoleKind.PartOfApp,
                    CanStopProcess: false,
                    CanStopContainer: false,
                    CanQuitApp: canQuit,
                    null,
                    null,
                    null,
                    displayName,
                    appOwner.Identity.ProcessId,
                    null,
                    null,
                    null);
            }
        }

        // Step 4: Background service check
        var matchedService = FindManagingService(ownerProcess, allProcessesByPid, servicesByPid);
        if (matchedService is not null)
        {
            return new ListenerClassification(
                ListenerRoleKind.BackgroundService,
                CanStopProcess: false,
                CanStopContainer: false,
                CanQuitApp: false,
                null,
                null,
                null,
                null,
                null,
                matchedService.ServiceName,
                $"Stop-Service -Name '{matchedService.ServiceName}'",
                null);
        }

        // Step 5: Plain user process
        var baseName = ProtectedProcessRules.StripExeSuffix(ownerProcess.Name);
        var isUserCliUnderWinDir = ownerProcess.SessionId > 0 && UserCliToolBaseNames.Contains(baseName);
        var canStop = isUserCliUnderWinDir
            ? ownerProcess.Identity.ProcessId > 4 && ownerProcess.Identity.ProcessId != currentDevBoxProcessId
            : !ProtectedProcessRules.IsProtectedProcess(ownerProcess, currentDevBoxProcessId, winDir);

        return new ListenerClassification(
            ListenerRoleKind.PlainUserProcess,
            CanStopProcess: canStop,
            CanStopContainer: false,
            CanQuitApp: false,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null);
    }

    private static bool IsContainerForwarderProcess(ProcessRecord proc)
    {
        var baseName = ProtectedProcessRules.StripExeSuffix(proc.Name);
        if (ContainerForwarderBaseNames.Contains(baseName))
        {
            return true;
        }

        if (string.Equals(baseName, "ssh", StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(proc.CommandLine))
        {
            var cmd = proc.CommandLine;
            if (cmd.Contains(".colima", StringComparison.OrdinalIgnoreCase) ||
                cmd.Contains("_lima", StringComparison.OrdinalIgnoreCase) ||
                cmd.Contains("docker.sock", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsSystemProgram(int processId, ProcessRecord ownerProcess, string winDir)
    {
        if (processId <= 4 || ownerProcess.SessionId == 0)
        {
            return true;
        }

        var exePath = ownerProcess.ExecutablePath;
        if (string.IsNullOrWhiteSpace(exePath))
        {
            return false;
        }

        var baseName = ProtectedProcessRules.StripExeSuffix(ownerProcess.Name);
        if (ownerProcess.SessionId > 0 && UserCliToolBaseNames.Contains(baseName))
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(winDir) &&
            ProtectedProcessRules.IsUnderDirectory(exePath, winDir))
        {
            return true;
        }

        return false;
    }

    private static ProcessRecord? FindOwningGuiAppProcess(
        ProcessRecord ownerProcess,
        IReadOnlyDictionary<int, ProcessRecord> allProcessesByPid,
        HashSet<int> windowPids)
    {
        var visited = new HashSet<int>();
        ProcessRecord? current = ownerProcess;
        while (current is not null && visited.Add(current.Identity.ProcessId))
        {
            var baseName = ProtectedProcessRules.StripExeSuffix(current.Name);
            if (TerminalOrShellBaseNames.Contains(baseName))
            {
                return null;
            }

            if (!BareCliRuntimeBaseNames.Contains(baseName) &&
                windowPids.Contains(current.Identity.ProcessId))
            {
                if (current.Identity.ProcessId == ownerProcess.Identity.ProcessId ||
                    SharesApplicationFolder(ownerProcess.ExecutablePath, current.ExecutablePath))
                {
                    return current;
                }
            }

            if (current.ParentProcessId is not int parentPid ||
                !allProcessesByPid.TryGetValue(parentPid, out var parent))
            {
                break;
            }

            current = parent;
        }

        return null;
    }

    private static bool SharesApplicationFolder(string? childExePath, string? ancestorExePath)
    {
        if (string.IsNullOrWhiteSpace(childExePath) || string.IsNullOrWhiteSpace(ancestorExePath))
        {
            return false;
        }

        var childDir = Path.GetDirectoryName(childExePath);
        var ancestorDir = Path.GetDirectoryName(ancestorExePath);
        if (string.IsNullOrWhiteSpace(childDir) || string.IsNullOrWhiteSpace(ancestorDir))
        {
            return false;
        }

        return ProtectedProcessRules.IsUnderDirectory(childDir, ancestorDir) ||
               ProtectedProcessRules.IsUnderDirectory(ancestorDir, childDir);
    }

    private static ServiceInfo? FindManagingService(
        ProcessRecord ownerProcess,
        IReadOnlyDictionary<int, ProcessRecord> allProcessesByPid,
        IReadOnlyDictionary<int, IReadOnlyList<ServiceInfo>> servicesByPid)
    {
        var visited = new HashSet<int>();
        ProcessRecord? current = ownerProcess;
        while (current is not null && visited.Add(current.Identity.ProcessId))
        {
            if (servicesByPid.TryGetValue(current.Identity.ProcessId, out var services) && services.Count > 0)
            {
                return services[0];
            }

            var baseName = ProtectedProcessRules.StripExeSuffix(current.Name);
            if (TerminalOrShellBaseNames.Contains(baseName))
            {
                break;
            }

            if (current.ParentProcessId is not int parentPid ||
                !allProcessesByPid.TryGetValue(parentPid, out var parent))
            {
                break;
            }

            current = parent;
        }

        return null;
    }
}
