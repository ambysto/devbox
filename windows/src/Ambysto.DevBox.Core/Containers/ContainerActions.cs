using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Ambysto.DevBox.Core.Units;

namespace Ambysto.DevBox.Core.Containers;

public sealed class ContainerActions
{
    public static readonly TimeSpan DefaultCommandTimeout = TimeSpan.FromSeconds(15);
    public const string BuildCacheUpperBoundText = "Upper bound — shared layers stay if another image still uses them.";

    private readonly IDockerCliRunner _runner;
    private readonly IVmDiskMeter _vmDiskMeter;

    public ContainerActions(
        IDockerCliRunner? runner = null,
        IVmDiskMeter? vmDiskMeter = null)
    {
        _runner = runner ?? new ProcessDockerCliRunner();
        _vmDiskMeter = vmDiskMeter ?? new VmDiskMeter();
    }

    public static bool IsValidObjectId(string id)
    {
        if (string.IsNullOrEmpty(id) || id.Length > 128)
        {
            return false;
        }

        if (!IsAsciiAlphaNumeric(id[0]))
        {
            return false;
        }

        for (var i = 1; i < id.Length; i++)
        {
            var c = id[i];
            if (!IsAsciiAlphaNumeric(c) && c != '_' && c != '.' && c != ':' && c != '-')
            {
                return false;
            }
        }

        return true;
    }

    public static bool IsValidVolumeName(string volumeName)
    {
        if (string.IsNullOrEmpty(volumeName) || volumeName.Length > 128)
        {
            return false;
        }

        if (!IsAsciiAlphaNumeric(volumeName[0]))
        {
            return false;
        }

        for (var i = 1; i < volumeName.Length; i++)
        {
            var c = volumeName[i];
            if (!IsAsciiAlphaNumeric(c) && c != '_' && c != '.' && c != '-')
            {
                return false;
            }
        }

        return true;
    }

    public ContainerActionPlan BuildStopContainerPlan(ContainerRuntimeInfo runtime, string containerId)
    {
        var cli = ValidateRuntimeAndCli(runtime);
        if (!IsValidObjectId(containerId))
        {
            throw new ArgumentException("Invalid container ID.", nameof(containerId));
        }

        var args = new[] { "-H", runtime.EndpointUri, "kill", "--signal=TERM", containerId };
        return new ContainerActionPlan(
            ContainerActionKind.StopContainer,
            runtime.Id,
            cli,
            args,
            FormatDisplayCommandLine(args),
            RequiresNoDefaultButton: false,
            UpperBoundNotice: null);
    }

    public ContainerActionPlan BuildRemoveStoppedContainersPlan(ContainerRuntimeInfo runtime, IReadOnlyList<string> containerIds)
    {
        var cli = ValidateRuntimeAndCli(runtime);
        if (containerIds is null || containerIds.Count == 0)
        {
            throw new ArgumentException("At least one container ID is required.", nameof(containerIds));
        }

        var args = new List<string>(3 + containerIds.Count) { "-H", runtime.EndpointUri, "rm" };
        foreach (var id in containerIds)
        {
            if (!IsValidObjectId(id))
            {
                throw new ArgumentException($"Invalid container ID: '{id}'.", nameof(containerIds));
            }

            args.Add(id);
        }

        return new ContainerActionPlan(
            ContainerActionKind.RemoveStoppedContainers,
            runtime.Id,
            cli,
            args,
            FormatDisplayCommandLine(args),
            RequiresNoDefaultButton: true,
            UpperBoundNotice: null);
    }

    public ContainerActionPlan BuildRemoveDanglingImagesPlan(ContainerRuntimeInfo runtime, IReadOnlyList<string> imageIds)
    {
        var cli = ValidateRuntimeAndCli(runtime);
        if (imageIds is null || imageIds.Count == 0)
        {
            throw new ArgumentException("At least one image ID is required.", nameof(imageIds));
        }

        var args = new List<string>(4 + imageIds.Count) { "-H", runtime.EndpointUri, "image", "rm" };
        foreach (var id in imageIds)
        {
            if (!IsValidObjectId(id))
            {
                throw new ArgumentException($"Invalid image ID: '{id}'.", nameof(imageIds));
            }

            args.Add(id);
        }

        return new ContainerActionPlan(
            ContainerActionKind.RemoveDanglingImages,
            runtime.Id,
            cli,
            args,
            FormatDisplayCommandLine(args),
            RequiresNoDefaultButton: true,
            UpperBoundNotice: null);
    }

    public ContainerActionPlan BuildClearBuildCachePlan(ContainerRuntimeInfo runtime)
    {
        var cli = ValidateRuntimeAndCli(runtime);
        var args = new[] { "-H", runtime.EndpointUri, "builder", "prune", "-f" };
        return new ContainerActionPlan(
            ContainerActionKind.ClearBuildCache,
            runtime.Id,
            cli,
            args,
            FormatDisplayCommandLine(args),
            RequiresNoDefaultButton: true,
            UpperBoundNotice: BuildCacheUpperBoundText);
    }

    public ContainerActionPlan BuildRemoveVolumePlan(ContainerRuntimeInfo runtime, string volumeName)
    {
        var cli = ValidateRuntimeAndCli(runtime);
        if (!IsValidVolumeName(volumeName))
        {
            throw new ArgumentException("Invalid volume name.", nameof(volumeName));
        }

        var args = new[] { "-H", runtime.EndpointUri, "volume", "rm", volumeName };
        return new ContainerActionPlan(
            ContainerActionKind.RemoveVolume,
            runtime.Id,
            cli,
            args,
            FormatDisplayCommandLine(args),
            RequiresNoDefaultButton: true,
            UpperBoundNotice: null);
    }

    public async Task<ContainerActionResult> ExecuteAsync(
        ContainerRuntimeInfo runtime,
        ContainerActionPlan plan,
        CancellationToken cancellationToken = default)
    {
        _ = ValidateRuntimeAndCli(runtime);
        if (plan is null)
        {
            throw new ArgumentNullException(nameof(plan));
        }

        var beforeBytes = _vmDiskMeter.GetOccupiedBytes(runtime.VmDiskPaths);
        var (exitCode, output) = await _runner.RunAsync(
            plan.ExecutablePath,
            plan.Arguments,
            DefaultCommandTimeout,
            cancellationToken).ConfigureAwait(false);
        var afterBytes = _vmDiskMeter.GetOccupiedBytes(runtime.VmDiskPaths);

        var reportLine =
            $"Windows disk: {ByteFormatter.FormatBytes(beforeBytes)} -> {ByteFormatter.FormatBytes(afterBytes)}. " +
            "Space freed inside the VM does not shrink the virtual disk file on Windows until the VM compacts it.";

        return new ContainerActionResult(
            exitCode == 0,
            exitCode,
            plan.DisplayCommandLine,
            output,
            beforeBytes,
            afterBytes,
            reportLine);
    }

    private static string ValidateRuntimeAndCli(ContainerRuntimeInfo runtime)
    {
        if (runtime is null)
        {
            throw new ArgumentNullException(nameof(runtime));
        }

        if (runtime.IsRemote || string.IsNullOrWhiteSpace(runtime.EndpointUri))
        {
            throw new ArgumentException("Container actions are only allowed on local runtimes.", nameof(runtime));
        }

        if (string.IsNullOrWhiteSpace(runtime.DockerCliExecutablePath) ||
            !Path.IsPathRooted(runtime.DockerCliExecutablePath))
        {
            throw new ArgumentException("A rooted Docker CLI executable path is required.", nameof(runtime));
        }

        return runtime.DockerCliExecutablePath;
    }

    private static string FormatDisplayCommandLine(IReadOnlyList<string> args)
    {
        var sb = new StringBuilder("docker");
        foreach (var arg in args)
        {
            sb.Append(' ');
            sb.Append(arg);
        }

        return sb.ToString();
    }

    private static bool IsAsciiAlphaNumeric(char c) =>
        (c >= 'a' && c <= 'z') ||
        (c >= 'A' && c <= 'Z') ||
        (c >= '0' && c <= '9');

    private sealed class ProcessDockerCliRunner : IDockerCliRunner
    {
        public async Task<(int ExitCode, string Output)> RunAsync(
            string executablePath,
            IReadOnlyList<string> arguments,
            TimeSpan timeout,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(executablePath) || !Path.IsPathRooted(executablePath) || !File.Exists(executablePath))
            {
                return (-1, "Docker CLI executable was not found at the expected location.");
            }

            var psi = new ProcessStartInfo(executablePath)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            psi.Environment.Remove("DOCKER_HOST");
            psi.Environment.Remove("DOCKER_CONTEXT");

            foreach (var arg in arguments)
            {
                psi.ArgumentList.Add(arg);
            }

            using var process = Process.Start(psi);
            if (process is null)
            {
                return (-1, "Failed to start docker.exe.");
            }

            var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(timeout);

            try
            {
                await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return (-2, "Docker CLI command timed out after 15 seconds.");
            }

            var stdout = await stdoutTask.ConfigureAwait(false);
            var stderr = await stderrTask.ConfigureAwait(false);
            var combined = string.IsNullOrWhiteSpace(stderr)
                ? stdout.Trim()
                : (stdout + "\n" + stderr).Trim();

            return (process.ExitCode, combined);
        }
    }
}
