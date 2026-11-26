using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Ambysto.DevBox.Core.Containers;

public enum ContainerRuntimeKind
{
    DockerDesktop,
    Colima,
    OrbStack,
    DockerContext
}

public sealed record ContainerRuntimeInfo(
    string Id,
    string DisplayName,
    ContainerRuntimeKind Kind,
    string EndpointUri,
    string CanonicalPipeOrSocketPath,
    bool IsRemote,
    IReadOnlyList<string> VmDiskPaths,
    string? DockerCliExecutablePath);

public sealed record PublishedPortBinding(
    ushort HostPort,
    ushort ContainerPort,
    string HostIp,
    string ContainerId,
    string ContainerName,
    string RuntimeId);

public sealed record ContainerItem(
    string Id,
    string ShortId,
    string Name,
    string Image,
    string State,
    string StatusText,
    bool IsRunning,
    long? SizeRwBytes,
    IReadOnlyList<PublishedPortBinding> PublishedPorts);

public sealed record ImageItem(
    string Id,
    string ShortId,
    IReadOnlyList<string> RepoTags,
    long SizeBytes,
    bool IsDangling,
    bool IsInUse);

public sealed record VolumeItem(
    string Name,
    string Driver,
    long SizeBytes,
    bool IsInUse);

public sealed record EngineCountsSnapshot(
    ContainerRuntimeInfo Runtime,
    string? EngineVersion,
    int RunningContainersCount,
    int StoppedContainersCount,
    IReadOnlyList<ContainerItem> Containers,
    IReadOnlyList<PublishedPortBinding> PublishedPortBindings);

public sealed record EngineSizesSnapshot(
    string RuntimeId,
    DateTimeOffset MeasuredAtUtc,
    long ContainersTotalBytes,
    long StoppedContainersReclaimableBytes,
    long ImagesTotalBytes,
    long DanglingImagesReclaimableBytes,
    int DanglingImagesCount,
    IReadOnlyList<ImageItem> DanglingImages,
    long BuildCacheTotalBytes,
    long BuildCacheReclaimableBytes,
    long VolumesTotalBytes,
    long UnusedVolumesBytes,
    IReadOnlyList<VolumeItem> Volumes,
    long VmDiskOccupiedBytes,
    long TotalOccupiedBytes,
    long ReclaimableUpperBoundBytes);

public interface IVmDiskMeter
{
    long GetOccupiedBytes(IReadOnlyList<string> diskFilePaths);
}

public interface IEngineTransport
{
    Task<Stream> ConnectAsync(string endpointUri, CancellationToken cancellationToken);
}

public enum ContainerActionKind
{
    StopContainer,
    RemoveStoppedContainers,
    RemoveDanglingImages,
    ClearBuildCache,
    RemoveVolume
}

public sealed record ContainerActionPlan(
    ContainerActionKind Kind,
    string RuntimeId,
    string ExecutablePath,
    IReadOnlyList<string> Arguments,
    string DisplayCommandLine,
    bool RequiresNoDefaultButton,
    string? UpperBoundNotice);

public sealed record ContainerActionResult(
    bool Succeeded,
    int ExitCode,
    string DisplayCommandLine,
    string CliOutput,
    long VmDiskBeforeBytes,
    long VmDiskAfterBytes,
    string DiskReportLine);

public interface IDockerCliRunner
{
    Task<(int ExitCode, string Output)> RunAsync(
        string executablePath,
        IReadOnlyList<string> arguments,
        TimeSpan timeout,
        CancellationToken cancellationToken);
}
