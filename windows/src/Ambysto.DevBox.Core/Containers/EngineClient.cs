using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Ambysto.DevBox.Core.Containers;

public sealed class EngineClient
{
    public static readonly TimeSpan SizesCacheTtl = TimeSpan.FromMinutes(5);
    private const int MaxResponseBytes = 16 * 1024 * 1024;

    private readonly IEngineTransport _transport;
    private readonly IVmDiskMeter _vmDiskMeter;
    private readonly TimeSpan _sizesCacheTtl;
    private readonly Dictionary<string, (DateTimeOffset CachedAtUtc, EngineSizesSnapshot Snapshot)> _sizesCache =
        new(StringComparer.OrdinalIgnoreCase);

    public EngineClient(
        IEngineTransport? transport = null,
        IVmDiskMeter? vmDiskMeter = null,
        TimeSpan? sizesCacheTtl = null)
    {
        _transport = transport ?? new DefaultEngineTransport();
        _vmDiskMeter = vmDiskMeter ?? new VmDiskMeter();
        _sizesCacheTtl = sizesCacheTtl ?? SizesCacheTtl;
    }

    public async Task<EngineCountsSnapshot?> ReadCountsAsync(
        ContainerRuntimeInfo runtime,
        CancellationToken cancellationToken = default)
    {
        if (runtime is null || runtime.IsRemote)
        {
            return null;
        }

        string? version = null;
        var versionJson = await GetJsonAsync(runtime.EndpointUri, "/version", cancellationToken).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(versionJson))
        {
            try
            {
                using var vDoc = JsonDocument.Parse(versionJson);
                if (vDoc.RootElement.ValueKind == JsonValueKind.Object &&
                    vDoc.RootElement.TryGetProperty("Version", out var vProp))
                {
                    version = vProp.GetString();
                }
            }
            catch
            {
            }
        }

        var containersJson = await GetJsonAsync(runtime.EndpointUri, "/containers/json?all=1", cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(containersJson))
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(containersJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            var items = new List<ContainerItem>();
            var allPorts = new List<PublishedPortBinding>();
            var runningCount = 0;
            var stoppedCount = 0;

            foreach (var elem in doc.RootElement.EnumerateArray())
            {
                var id = GetString(elem, "Id") ?? string.Empty;
                if (string.IsNullOrWhiteSpace(id))
                {
                    continue;
                }

                var shortId = id.Length > 12 ? id.Substring(0, 12) : id;
                var name = shortId;
                if (elem.TryGetProperty("Names", out var namesArr) &&
                    namesArr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var n in namesArr.EnumerateArray())
                    {
                        var rawName = n.GetString();
                        if (!string.IsNullOrWhiteSpace(rawName))
                        {
                            name = rawName.TrimStart('/');
                            break;
                        }
                    }
                }

                var image = GetString(elem, "Image") ?? string.Empty;
                var state = GetString(elem, "State") ?? string.Empty;
                var status = GetString(elem, "Status") ?? state;
                var isRunning = string.Equals(state, "running", StringComparison.OrdinalIgnoreCase);
                if (isRunning)
                {
                    runningCount++;
                }
                else
                {
                    stoppedCount++;
                }

                long? sizeRw = elem.TryGetProperty("SizeRw", out var rwProp) && rwProp.TryGetInt64(out var rwVal)
                    ? rwVal
                    : null;

                var ports = new List<PublishedPortBinding>();
                if (elem.TryGetProperty("Ports", out var portsArr) &&
                    portsArr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var p in portsArr.EnumerateArray())
                    {
                        var type = GetString(p, "Type") ?? "tcp";
                        if (!string.Equals(type, "tcp", StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        if (p.TryGetProperty("PublicPort", out var pubProp) &&
                            pubProp.TryGetUInt16(out var pubPort) &&
                            pubPort > 0)
                        {
                            ushort privPort = 0;
                            if (p.TryGetProperty("PrivatePort", out var privProp))
                            {
                                _ = privProp.TryGetUInt16(out privPort);
                            }

                            var hostIp = GetString(p, "IP") ?? "0.0.0.0";
                            var binding = new PublishedPortBinding(pubPort, privPort, hostIp, id, name, runtime.Id);
                            ports.Add(binding);
                            allPorts.Add(binding);
                        }
                    }
                }

                items.Add(new ContainerItem(id, shortId, name, image, state, status, isRunning, sizeRw, ports));
            }

            return new EngineCountsSnapshot(
                runtime,
                version,
                runningCount,
                stoppedCount,
                items,
                allPorts);
        }
        catch
        {
            return null;
        }
    }

    public async Task<EngineSizesSnapshot?> ReadSizesAsync(
        ContainerRuntimeInfo runtime,
        DateTimeOffset nowUtc,
        bool forceRefresh = false,
        CancellationToken cancellationToken = default)
    {
        if (runtime is null || runtime.IsRemote)
        {
            return null;
        }

        if (!forceRefresh &&
            _sizesCache.TryGetValue(runtime.Id, out var cached) &&
            (nowUtc - cached.CachedAtUtc) < _sizesCacheTtl)
        {
            return cached.Snapshot;
        }

        var dfJson = await GetJsonAsync(runtime.EndpointUri, "/system/df", cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(dfJson))
        {
            return null;
        }

        var danglingJson = await GetJsonAsync(
            runtime.EndpointUri,
            "/images/json?filters=%7B%22dangling%22%3A%5B%22true%22%5D%7D",
            cancellationToken).ConfigureAwait(false);

        try
        {
            using var dfDoc = JsonDocument.Parse(dfJson);
            var root = dfDoc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            long containersTotal = 0;
            long stoppedContainersReclaimable = 0;
            long imagesTotal = 0;
            long danglingImagesReclaimable = 0;
            var danglingImages = new List<ImageItem>();
            long buildCacheTotal = 0;
            long buildCacheReclaimable = 0;
            long volumesTotal = 0;
            long unusedVolumesBytes = 0;
            var volumes = new List<VolumeItem>();

            // Shape A: Classic Docker /system/df (Arrays: Images, Containers, Volumes, BuildCache)
            if (root.TryGetProperty("Containers", out var contElem) && contElem.ValueKind == JsonValueKind.Array)
            {
                foreach (var c in contElem.EnumerateArray())
                {
                    var rw = GetInt64(c, "SizeRw");
                    if (rw > 0)
                    {
                        containersTotal += rw;
                        var state = GetString(c, "State") ?? string.Empty;
                        if (!string.Equals(state, "running", StringComparison.OrdinalIgnoreCase))
                        {
                            stoppedContainersReclaimable += rw;
                        }
                    }
                }
            }
            else if (root.TryGetProperty("ContainerUsage", out var contUsage) && contUsage.ValueKind == JsonValueKind.Object)
            {
                containersTotal = GetInt64(contUsage, "TotalSize", "Size");
                stoppedContainersReclaimable = GetInt64(contUsage, "Reclaimable");
            }

            if (root.TryGetProperty("Images", out var imgElem) && imgElem.ValueKind == JsonValueKind.Array)
            {
                if (root.TryGetProperty("LayersSize", out var layersProp) && layersProp.TryGetInt64(out var layersVal) && layersVal > 0)
                {
                    imagesTotal = layersVal;
                }

                long sumImg = 0;
                foreach (var img in imgElem.EnumerateArray())
                {
                    var sz = GetInt64(img, "Size");
                    sumImg += sz;
                }

                if (imagesTotal == 0)
                {
                    imagesTotal = sumImg;
                }
            }
            else if (root.TryGetProperty("ImageUsage", out var imgUsage) && imgUsage.ValueKind == JsonValueKind.Object)
            {
                imagesTotal = GetInt64(imgUsage, "TotalSize", "Size");
                danglingImagesReclaimable = GetInt64(imgUsage, "Reclaimable");
            }

            if (root.TryGetProperty("Volumes", out var volElem) && volElem.ValueKind == JsonValueKind.Array)
            {
                foreach (var v in volElem.EnumerateArray())
                {
                    var vName = GetString(v, "Name") ?? string.Empty;
                    var driver = GetString(v, "Driver") ?? "local";
                    long vSize = 0;
                    long refCount = 0;
                    if (v.TryGetProperty("UsageData", out var usage) && usage.ValueKind == JsonValueKind.Object)
                    {
                        vSize = GetInt64(usage, "Size");
                        refCount = GetInt64(usage, "RefCount");
                    }

                    if (vSize < 0)
                    {
                        vSize = 0;
                    }

                    volumesTotal += vSize;
                    var inUse = refCount > 0;
                    if (!inUse)
                    {
                        unusedVolumesBytes += vSize;
                    }

                    if (!string.IsNullOrWhiteSpace(vName))
                    {
                        volumes.Add(new VolumeItem(vName, driver, vSize, inUse));
                    }
                }
            }
            else if (root.TryGetProperty("VolumeUsage", out var volUsage) && volUsage.ValueKind == JsonValueKind.Object)
            {
                volumesTotal = GetInt64(volUsage, "TotalSize", "Size");
                unusedVolumesBytes = GetInt64(volUsage, "Reclaimable");
            }

            if (root.TryGetProperty("BuildCache", out var bcElem) && bcElem.ValueKind == JsonValueKind.Array)
            {
                foreach (var bc in bcElem.EnumerateArray())
                {
                    var sz = GetInt64(bc, "Size");
                    var inUse = bc.TryGetProperty("InUse", out var inUseProp) && inUseProp.ValueKind == JsonValueKind.True;
                    var shared = bc.TryGetProperty("Shared", out var sharedProp) && sharedProp.ValueKind == JsonValueKind.True;
                    if (!shared)
                    {
                        buildCacheTotal += sz;
                    }

                    if (!inUse)
                    {
                        buildCacheReclaimable += sz;
                    }
                }
            }
            else if (root.TryGetProperty("BuildCacheUsage", out var bcUsage) && bcUsage.ValueKind == JsonValueKind.Object)
            {
                buildCacheTotal = GetInt64(bcUsage, "TotalSize", "Size");
                buildCacheReclaimable = GetInt64(bcUsage, "Reclaimable");
            }

            // Parse dangling images list
            if (!string.IsNullOrWhiteSpace(danglingJson))
            {
                using var dDoc = JsonDocument.Parse(danglingJson);
                if (dDoc.RootElement.ValueKind == JsonValueKind.Array)
                {
                    long danglingSum = 0;
                    foreach (var img in dDoc.RootElement.EnumerateArray())
                    {
                        var rawId = GetString(img, "Id") ?? string.Empty;
                        if (string.IsNullOrWhiteSpace(rawId))
                        {
                            continue;
                        }

                        var cleanId = rawId.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)
                            ? rawId.Substring("sha256:".Length)
                            : rawId;
                        var shortId = cleanId.Length > 12 ? cleanId.Substring(0, 12) : cleanId;
                        var sz = GetInt64(img, "Size");
                        var containers = GetInt64(img, "Containers");
                        var inUse = containers > 0;
                        if (!inUse && sz > 0)
                        {
                            danglingSum += sz;
                        }

                        var tags = new List<string>();
                        if (img.TryGetProperty("RepoTags", out var tagsArr) && tagsArr.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var t in tagsArr.EnumerateArray())
                            {
                                var ts = t.GetString();
                                if (!string.IsNullOrWhiteSpace(ts))
                                {
                                    tags.Add(ts);
                                }
                            }
                        }

                        danglingImages.Add(new ImageItem(rawId, shortId, tags, sz, IsDangling: true, IsInUse: inUse));
                    }

                    if (danglingImagesReclaimable == 0)
                    {
                        danglingImagesReclaimable = danglingSum;
                    }
                }
            }

            var vmOccupied = _vmDiskMeter.GetOccupiedBytes(runtime.VmDiskPaths);
            var engineSum = containersTotal + imagesTotal + buildCacheTotal + volumesTotal;
            var totalOccupied = vmOccupied > 0 ? vmOccupied : engineSum;
            var reclaimableUpperBound = stoppedContainersReclaimable + danglingImagesReclaimable + buildCacheReclaimable + unusedVolumesBytes;

            var snapshot = new EngineSizesSnapshot(
                runtime.Id,
                nowUtc,
                containersTotal,
                stoppedContainersReclaimable,
                imagesTotal,
                danglingImagesReclaimable,
                danglingImages.Count,
                danglingImages,
                buildCacheTotal,
                buildCacheReclaimable,
                volumesTotal,
                unusedVolumesBytes,
                volumes,
                vmOccupied,
                totalOccupied,
                reclaimableUpperBound);

            _sizesCache[runtime.Id] = (nowUtc, snapshot);
            return snapshot;
        }
        catch
        {
            return null;
        }
    }

    private async Task<string?> GetJsonAsync(string endpointUri, string pathAndQuery, CancellationToken cancellationToken)
    {
        try
        {
            await using var stream = await _transport.ConnectAsync(endpointUri, cancellationToken).ConfigureAwait(false);
            var requestText = $"GET {pathAndQuery} HTTP/1.1\r\nHost: localhost\r\nAccept: application/json\r\nConnection: close\r\n\r\n";
            var requestBytes = Encoding.ASCII.GetBytes(requestText);
            await stream.WriteAsync(requestBytes, cancellationToken).ConfigureAwait(false);
            await stream.FlushAsync(cancellationToken).ConfigureAwait(false);

            using var rawBuffer = new MemoryStream();
            var temp = new byte[8192];
            while (true)
            {
                var read = await stream.ReadAsync(temp, cancellationToken).ConfigureAwait(false);
                if (read <= 0)
                {
                    break;
                }

                rawBuffer.Write(temp, 0, read);
                if (rawBuffer.Length > MaxResponseBytes)
                {
                    return null;
                }
            }

            var allBytes = rawBuffer.ToArray();
            var headerEnd = FindHeaderEnd(allBytes);
            if (headerEnd < 0)
            {
                return null;
            }

            var headerText = Encoding.ASCII.GetString(allBytes, 0, headerEnd);
            if (!headerText.StartsWith("HTTP/1.1 200", StringComparison.OrdinalIgnoreCase) &&
                !headerText.StartsWith("HTTP/1.0 200", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            var bodyOffset = headerEnd + 4;
            var bodyLength = allBytes.Length - bodyOffset;
            if (headerText.Contains("Transfer-Encoding: chunked", StringComparison.OrdinalIgnoreCase))
            {
                return DecodeChunkedBody(allBytes, bodyOffset, bodyLength);
            }

            return Encoding.UTF8.GetString(allBytes, bodyOffset, bodyLength);
        }
        catch
        {
            return null;
        }
    }

    private static int FindHeaderEnd(byte[] bytes)
    {
        for (var i = 0; i <= bytes.Length - 4; i++)
        {
            if (bytes[i] == (byte)'\r' &&
                bytes[i + 1] == (byte)'\n' &&
                bytes[i + 2] == (byte)'\r' &&
                bytes[i + 3] == (byte)'\n')
            {
                return i;
            }
        }

        return -1;
    }

    private static string? DecodeChunkedBody(byte[] bytes, int offset, int length)
    {
        using var output = new MemoryStream();
        var pos = offset;
        var end = offset + length;

        while (pos < end)
        {
            var lineEnd = -1;
            for (var i = pos; i <= end - 2; i++)
            {
                if (bytes[i] == (byte)'\r' && bytes[i + 1] == (byte)'\n')
                {
                    lineEnd = i;
                    break;
                }
            }

            if (lineEnd < 0)
            {
                break;
            }

            var sizeLine = Encoding.ASCII.GetString(bytes, pos, lineEnd - pos).Trim();
            var semi = sizeLine.IndexOf(';');
            if (semi >= 0)
            {
                sizeLine = sizeLine.Substring(0, semi).Trim();
            }

            if (!int.TryParse(sizeLine, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var chunkSize) ||
                chunkSize < 0)
            {
                return null;
            }

            pos = lineEnd + 2;
            if (chunkSize == 0)
            {
                break;
            }

            if (pos + chunkSize > end)
            {
                return null;
            }

            output.Write(bytes, pos, chunkSize);
            pos += chunkSize + 2;
        }

        return Encoding.UTF8.GetString(output.ToArray());
    }

    private static string? GetString(JsonElement obj, string propertyName)
    {
        return obj.TryGetProperty(propertyName, out var prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString()
            : null;
    }

    private static long GetInt64(JsonElement obj, string primaryProperty, string? fallbackProperty = null)
    {
        if (obj.TryGetProperty(primaryProperty, out var prop) && prop.TryGetInt64(out var val))
        {
            return val;
        }

        if (fallbackProperty is not null &&
            obj.TryGetProperty(fallbackProperty, out var fbProp) &&
            fbProp.TryGetInt64(out var fbVal))
        {
            return fbVal;
        }

        return 0L;
    }

    private sealed class DefaultEngineTransport : IEngineTransport
    {
        public async Task<Stream> ConnectAsync(string endpointUri, CancellationToken cancellationToken)
        {
            if (endpointUri.StartsWith("npipe://", StringComparison.OrdinalIgnoreCase))
            {
                var idx = endpointUri.IndexOf("/pipe/", StringComparison.OrdinalIgnoreCase);
                var pipeName = idx >= 0
                    ? endpointUri.Substring(idx + "/pipe/".Length).Trim('/')
                    : "docker_engine";

                var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
                await pipe.ConnectAsync(2500, cancellationToken).ConfigureAwait(false);
                return pipe;
            }

            if (endpointUri.StartsWith("unix://", StringComparison.OrdinalIgnoreCase))
            {
                var socketPath = endpointUri.Substring("unix://".Length);
                var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                await socket.ConnectAsync(new UnixDomainSocketEndPoint(socketPath), cancellationToken).ConfigureAwait(false);
                return new NetworkStream(socket, ownsSocket: true);
            }

            throw new NotSupportedException($"Unsupported engine endpoint: {endpointUri}");
        }
    }
}
