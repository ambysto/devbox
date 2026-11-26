using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Ambysto.DevBox.Core.Containers;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Ambysto.DevBox.Core.Tests;

[TestClass]
public sealed class ContainersTests
{
    private static ContainerRuntimeInfo MakeRuntime(
        string id = "docker-desktop",
        string endpoint = @"npipe:////./pipe/docker_engine",
        bool isRemote = false,
        string? cliPath = @"C:\Program Files\Docker\Docker\resources\bin\docker.exe")
    {
        return new ContainerRuntimeInfo(
            id,
            "Docker Desktop",
            ContainerRuntimeKind.DockerDesktop,
            endpoint,
            @"\\.\pipe\docker_engine",
            isRemote,
            new[] { @"C:\Users\alice\AppData\Local\Docker\wsl\data\ext4.vhdx" },
            cliPath);
    }

    [TestMethod]
    public void RuntimeDetector_DeduplicatesCanonicalPathsAndFiltersRemoteContexts()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"devbox-rt-{Guid.NewGuid():N}");
        var userProfile = Path.Combine(tempRoot, "User");
        var localAppData = Path.Combine(tempRoot, "LocalAppData");
        Directory.CreateDirectory(userProfile);
        Directory.CreateDirectory(localAppData);

        try
        {
            var metaDir1 = Path.Combine(userProfile, ".docker", "contexts", "meta", "ctx-remote");
            var metaDir2 = Path.Combine(userProfile, ".docker", "contexts", "meta", "ctx-local-dup");
            Directory.CreateDirectory(metaDir1);
            Directory.CreateDirectory(metaDir2);

            File.WriteAllText(
                Path.Combine(metaDir1, "meta.json"),
                """{"Name":"prod-ssh","Endpoints":{"docker":{"Host":"ssh://deploy@prod.example.com"}}}""");
            File.WriteAllText(
                Path.Combine(metaDir2, "meta.json"),
                """{"Name":"desktop-linux","Endpoints":{"docker":{"Host":"npipe:////./pipe/dockerDesktopLinuxEngine"}}}""");

            var detector = new RuntimeDetector(
                userProfile,
                localAppData,
                pipeOrFileExists: path =>
                    path.Contains("dockerDesktopLinuxEngine", StringComparison.OrdinalIgnoreCase) ||
                    path.Contains("docker_engine", StringComparison.OrdinalIgnoreCase),
                resolveCanonicalPath: _ => @"\\.\pipe\docker_engine_shared",
                explicitDockerCliPath: @"C:\Program Files\Docker\Docker\resources\bin\docker.exe");

            var runtimes = detector.DetectRuntimes();

            // Canonical path is identical for both local pipes + local context, so only 1 local runtime should remain
            var localCount = 0;
            foreach (var rt in runtimes)
            {
                Assert.IsFalse(
                    rt.EndpointUri.StartsWith("ssh://", StringComparison.OrdinalIgnoreCase) && !rt.IsRemote,
                    "Remote ssh:// context must never be marked as a local actionable runtime.");
                if (!rt.IsRemote)
                {
                    localCount++;
                }
            }

            Assert.AreEqual(1, localCount);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [TestMethod]
    public void VmDiskMeter_ReadsAllocatedBytesAndSkipsMissingFiles()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"devbox-vhdx-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var existingFile = Path.Combine(tempDir, "docker_data.vhdx");
            var missingFile = Path.Combine(tempDir, "missing.vhdx");
            var payload = new byte[64 * 1024];
            new Random(42).NextBytes(payload);
            File.WriteAllBytes(existingFile, payload);

            var meter = new VmDiskMeter();
            var bytes = meter.GetOccupiedBytes(new[] { existingFile, existingFile.ToUpperInvariant(), missingFile });
            Assert.IsTrue(bytes >= payload.Length, $"Expected occupied bytes >= {payload.Length}, got {bytes}.");
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [TestMethod]
    public async Task EngineClient_ParsesCountsChunkedResponsesBothDfShapesAndCachesSizesForFiveMinutes()
    {
        var runtime = MakeRuntime();
        var transport = new FakeEngineTransport();

        transport.AddContentLengthResponse(
            "/version",
            """{"Version":"27.3.1","ApiVersion":"1.47"}""");

        var containersJson = """
            [
              {
                "Id":"c11111111111222222222222",
                "Names":["/web-api"],
                "Image":"nginx:alpine",
                "State":"running",
                "Status":"Up 2 hours",
                "SizeRw":4096,
                "Ports":[{"IP":"0.0.0.0","PrivatePort":80,"PublicPort":8080,"Type":"tcp"}]
              },
              {
                "Id":"c33333333333444444444444",
                "Names":["/old-job"],
                "Image":"alpine:3.20",
                "State":"exited",
                "Status":"Exited (0) 3 days ago"
              }
            ]
            """;
        transport.AddChunkedResponse("/containers/json", containersJson);

        var dfArrayShapeJson = """
            {
              "LayersSize": 500000,
              "Images": [
                {"Id":"sha256:img111111111111","RepoTags":["nginx:alpine"],"Size":200000,"SharedSize":0,"Containers":1},
                {"Id":"sha256:img222222222222","RepoTags":["<none>:<none>"],"Size":300000,"SharedSize":0,"Containers":0}
              ],
              "Containers": [
                {"Id":"c11111111111222222222222","Names":["/web-api"],"State":"running","SizeRw":4096},
                {"Id":"c33333333333444444444444","Names":["/old-job"],"State":"exited","SizeRw":8192}
              ],
              "Volumes": [
                {"Name":"pgdata","Driver":"local","UsageData":{"Size":1048576,"RefCount":1}},
                {"Name":"orphan_vol","Driver":"local","UsageData":{"Size":524288,"RefCount":0}}
              ],
              "BuildCache": [
                {"ID":"bc1","Size":102400,"InUse":false,"Shared":false},
                {"ID":"bc2","Size":51200,"InUse":true,"Shared":false}
              ]
            }
            """;
        transport.AddContentLengthResponse("/system/df", dfArrayShapeJson);
        transport.AddContentLengthResponse(
            "/images/json",
            """[{"Id":"sha256:img222222222222","RepoTags":["<none>:<none>"],"Size":300000,"Containers":0}]""");

        var diskMeter = new FakeVmDiskMeter(2L * 1024L * 1024L * 1024L);
        var client = new EngineClient(transport, diskMeter, TimeSpan.FromMinutes(5));

        var counts = await client.ReadCountsAsync(runtime);
        Assert.IsNotNull(counts);
        Assert.AreEqual(1, counts.RunningContainersCount);
        Assert.AreEqual(1, counts.StoppedContainersCount);
        Assert.AreEqual(1, counts.PublishedPortBindings.Count);
        Assert.AreEqual((ushort)8080, counts.PublishedPortBindings[0].HostPort);
        Assert.AreEqual("web-api", counts.PublishedPortBindings[0].ContainerName);

        var t0 = new DateTimeOffset(2026, 10, 25, 12, 0, 0, TimeSpan.Zero);
        var sizes1 = await client.ReadSizesAsync(runtime, t0, forceRefresh: false);
        Assert.IsNotNull(sizes1);
        Assert.AreEqual(1, sizes1.DanglingImagesCount);
        Assert.AreEqual(102400L, sizes1.BuildCacheReclaimableBytes);
        Assert.AreEqual(2, sizes1.Volumes.Count);
        var dfCallCountAfterFirst = transport.CountRequestsContaining("/system/df");
        Assert.AreEqual(1, dfCallCountAfterFirst);

        // Within 5-minute TTL -> returns cached snapshot without hitting transport
        var sizesCached = await client.ReadSizesAsync(runtime, t0.AddMinutes(3), forceRefresh: false);
        Assert.IsNotNull(sizesCached);
        Assert.AreEqual(1, transport.CountRequestsContaining("/system/df"));

        // After 5-minute TTL -> fetches again (this time testing summary-object shape)
        var dfSummaryShapeJson = """
            {
              "ImageUsage": {"TotalSize": 900000, "Reclaimable": 400000, "Items": []},
              "ContainerUsage": {"TotalSize": 16384, "Reclaimable": 8192, "Items": []},
              "VolumeUsage": {"TotalSize": 2097152, "Reclaimable": 1048576, "Items": []},
              "BuildCacheUsage": {"TotalSize": 204800, "Reclaimable": 204800, "Items": []}
            }
            """;
        transport.SetResponse("/system/df", dfSummaryShapeJson);
        var sizesRefreshed = await client.ReadSizesAsync(runtime, t0.AddMinutes(6), forceRefresh: false);
        Assert.IsNotNull(sizesRefreshed);
        Assert.AreEqual(2, transport.CountRequestsContaining("/system/df"));
        Assert.AreEqual(900000L, sizesRefreshed.ImagesTotalBytes);
        Assert.AreEqual(204800L, sizesRefreshed.BuildCacheReclaimableBytes);
    }

    [TestMethod]
    public void ContainerActions_ValidatesIdsAndBuildsExactSafeArgumentsForAllFiveActions()
    {
        // Valid IDs and volume names
        Assert.IsTrue(ContainerActions.IsValidObjectId("a1b2c3d4e5f6"));
        Assert.IsTrue(ContainerActions.IsValidObjectId("sha256:1234567890abcdef"));
        Assert.IsTrue(ContainerActions.IsValidVolumeName("pg_data-1.local"));

        // Invalid / flag-injection IDs and volume names (kills hand mutation e)
        var invalidInputs = new[]
        {
            "",
            "   ",
            "-a",
            "--all",
            "--volumes",
            "--force",
            "-f",
            "abc def",
            "abc;rm -rf /",
            "../vol"
        };

        foreach (var bad in invalidInputs)
        {
            Assert.IsFalse(ContainerActions.IsValidObjectId(bad), $"Expected IsValidObjectId to reject '{bad}'.");
            Assert.IsFalse(ContainerActions.IsValidVolumeName(bad), $"Expected IsValidVolumeName to reject '{bad}'.");
        }

        var runtime = MakeRuntime();
        var actions = new ContainerActions();

        AssertThrows<ArgumentException>(() => actions.BuildStopContainerPlan(runtime, "-a"));
        AssertThrows<ArgumentException>(() => actions.BuildRemoveStoppedContainersPlan(runtime, new[] { "--volumes" }));
        AssertThrows<ArgumentException>(() => actions.BuildRemoveDanglingImagesPlan(runtime, new[] { "--force" }));
        AssertThrows<ArgumentException>(() => actions.BuildRemoveVolumePlan(runtime, "--all"));
        AssertThrows<ArgumentException>(() => actions.BuildStopContainerPlan(MakeRuntime(isRemote: true), "abc12345"));

        // 1. StopContainer: ["-H", endpoint, "kill", "--signal=TERM", id], RequiresNoDefaultButton == false
        var stopPlan = actions.BuildStopContainerPlan(runtime, "c123456789ab");
        CollectionAssert.AreEqual(
            new[] { "-H", runtime.EndpointUri, "kill", "--signal=TERM", "c123456789ab" },
            new List<string>(stopPlan.Arguments));
        Assert.IsFalse(stopPlan.RequiresNoDefaultButton);

        // 2. RemoveStoppedContainers: ["-H", endpoint, "rm", id1, id2], RequiresNoDefaultButton == true
        var rmPlan = actions.BuildRemoveStoppedContainersPlan(runtime, new[] { "c111", "c222" });
        CollectionAssert.AreEqual(
            new[] { "-H", runtime.EndpointUri, "rm", "c111", "c222" },
            new List<string>(rmPlan.Arguments));
        Assert.IsTrue(rmPlan.RequiresNoDefaultButton);

        // 3. RemoveDanglingImages: ["-H", endpoint, "image", "rm", id1, id2], RequiresNoDefaultButton == true
        var imgPlan = actions.BuildRemoveDanglingImagesPlan(runtime, new[] { "sha256:aaa1", "sha256:bbb2" });
        CollectionAssert.AreEqual(
            new[] { "-H", runtime.EndpointUri, "image", "rm", "sha256:aaa1", "sha256:bbb2" },
            new List<string>(imgPlan.Arguments));
        Assert.IsTrue(imgPlan.RequiresNoDefaultButton);

        // 4. ClearBuildCache: ["-H", endpoint, "builder", "prune", "-f"], RequiresNoDefaultButton == true, UpperBoundNotice != null
        var cachePlan = actions.BuildClearBuildCachePlan(runtime);
        CollectionAssert.AreEqual(
            new[] { "-H", runtime.EndpointUri, "builder", "prune", "-f" },
            new List<string>(cachePlan.Arguments));
        Assert.IsTrue(cachePlan.RequiresNoDefaultButton);
        Assert.IsNotNull(cachePlan.UpperBoundNotice);

        // 5. RemoveVolume: ["-H", endpoint, "volume", "rm", volName], RequiresNoDefaultButton == true
        var volPlan = actions.BuildRemoveVolumePlan(runtime, "pg_data");
        CollectionAssert.AreEqual(
            new[] { "-H", runtime.EndpointUri, "volume", "rm", "pg_data" },
            new List<string>(volPlan.Arguments));
        Assert.IsTrue(volPlan.RequiresNoDefaultButton);
    }

    [TestMethod]
    public async Task ContainerActions_ExecuteAsync_RecordsVmDiskBeforeAndAfterAndFormatsReportLine()
    {
        var runtime = MakeRuntime();
        var runner = new FakeDockerCliRunner(0, "c123456789ab\n");
        var diskMeter = new SequenceVmDiskMeter(10L * 1024L * 1024L * 1024L, 10L * 1024L * 1024L * 1024L);
        var actions = new ContainerActions(runner, diskMeter);

        var plan = actions.BuildStopContainerPlan(runtime, "c123456789ab");
        var result = await actions.ExecuteAsync(runtime, plan);

        Assert.IsTrue(result.Succeeded);
        Assert.AreEqual(0, result.ExitCode);
        Assert.AreEqual(10L * 1024L * 1024L * 1024L, result.VmDiskBeforeBytes);
        Assert.AreEqual(10L * 1024L * 1024L * 1024L, result.VmDiskAfterBytes);
        Assert.IsFalse(string.IsNullOrWhiteSpace(result.DiskReportLine));
    }

    private static void AssertThrows<TException>(Action action)
        where TException : Exception
    {
        try
        {
            action();
        }
        catch (TException)
        {
            return;
        }

        Assert.Fail($"Expected exception of type {typeof(TException).Name} was not thrown.");
    }

    private sealed class FakeVmDiskMeter : IVmDiskMeter
    {
        private readonly long _bytes;

        public FakeVmDiskMeter(long bytes)
        {
            _bytes = bytes;
        }

        public long GetOccupiedBytes(IReadOnlyList<string> diskFilePaths) => _bytes;
    }

    private sealed class SequenceVmDiskMeter : IVmDiskMeter
    {
        private readonly Queue<long> _values;

        public SequenceVmDiskMeter(params long[] values)
        {
            _values = new Queue<long>(values);
        }

        public long GetOccupiedBytes(IReadOnlyList<string> diskFilePaths) =>
            _values.Count > 1 ? _values.Dequeue() : _values.Peek();
    }

    private sealed class FakeDockerCliRunner : IDockerCliRunner
    {
        private readonly int _exitCode;
        private readonly string _output;

        public FakeDockerCliRunner(int exitCode, string output)
        {
            _exitCode = exitCode;
            _output = output;
        }

        public Task<(int ExitCode, string Output)> RunAsync(
            string executablePath,
            IReadOnlyList<string> arguments,
            TimeSpan timeout,
            CancellationToken cancellationToken) =>
            Task.FromResult((_exitCode, _output));
    }

    private sealed class FakeEngineTransport : IEngineTransport
    {
        private readonly Dictionary<string, byte[]> _responses = new(StringComparer.OrdinalIgnoreCase);
        public List<string> Requests { get; } = new();

        public void AddContentLengthResponse(string pathPrefix, string jsonBody)
        {
            var bodyBytes = Encoding.UTF8.GetBytes(jsonBody);
            var header = $"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {bodyBytes.Length}\r\nConnection: close\r\n\r\n";
            var headerBytes = Encoding.ASCII.GetBytes(header);
            var full = new byte[headerBytes.Length + bodyBytes.Length];
            Buffer.BlockCopy(headerBytes, 0, full, 0, headerBytes.Length);
            Buffer.BlockCopy(bodyBytes, 0, full, headerBytes.Length, bodyBytes.Length);
            _responses[pathPrefix] = full;
        }

        public void SetResponse(string pathPrefix, string jsonBody) => AddContentLengthResponse(pathPrefix, jsonBody);

        public void AddChunkedResponse(string pathPrefix, string jsonBody)
        {
            var bodyBytes = Encoding.UTF8.GetBytes(jsonBody);
            var sb = new StringBuilder();
            sb.Append("HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nTransfer-Encoding: chunked\r\nConnection: close\r\n\r\n");
            sb.Append($"{bodyBytes.Length:X}\r\n");
            sb.Append(jsonBody);
            sb.Append("\r\n0\r\n\r\n");
            _responses[pathPrefix] = Encoding.UTF8.GetBytes(sb.ToString());
        }

        public int CountRequestsContaining(string substring)
        {
            var count = 0;
            foreach (var req in Requests)
            {
                if (req.Contains(substring, StringComparison.OrdinalIgnoreCase))
                {
                    count++;
                }
            }

            return count;
        }

        public Task<Stream> ConnectAsync(string endpointUri, CancellationToken cancellationToken)
        {
            Stream stream = new FakeHttpPipeStream(this);
            return Task.FromResult(stream);
        }

        private byte[] ResolveResponse(string requestText)
        {
            Requests.Add(requestText);
            foreach (var kvp in _responses)
            {
                if (requestText.Contains(kvp.Key, StringComparison.OrdinalIgnoreCase))
                {
                    return kvp.Value;
                }
            }

            return Encoding.ASCII.GetBytes("HTTP/1.1 404 Not Found\r\nContent-Length: 2\r\n\r\n{}");
        }

        private sealed class FakeHttpPipeStream : Stream
        {
            private readonly FakeEngineTransport _owner;
            private readonly MemoryStream _requestBuffer = new();
            private MemoryStream? _responseStream;

            public FakeHttpPipeStream(FakeEngineTransport owner)
            {
                _owner = owner;
            }

            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => true;
            public override long Length => throw new NotSupportedException();
            public override long Position
            {
                get => throw new NotSupportedException();
                set => throw new NotSupportedException();
            }

            public override void Flush()
            {
            }

            public override int Read(byte[] buffer, int offset, int count)
            {
                EnsureResponsePrepared();
                return _responseStream!.Read(buffer, offset, count);
            }

            public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            {
                EnsureResponsePrepared();
                return _responseStream!.ReadAsync(buffer, cancellationToken);
            }

            public override void Write(byte[] buffer, int offset, int count)
            {
                _requestBuffer.Write(buffer, offset, count);
            }

            public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
            {
                _requestBuffer.Write(buffer.Span);
                return ValueTask.CompletedTask;
            }

            private void EnsureResponsePrepared()
            {
                if (_responseStream is not null)
                {
                    return;
                }

                var reqText = Encoding.ASCII.GetString(_requestBuffer.ToArray());
                var bytes = _owner.ResolveResponse(reqText);
                _responseStream = new MemoryStream(bytes, writable: false);
            }

            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
        }
    }
}
