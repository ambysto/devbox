using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Ambysto.DevBox.App.Tray;
using Ambysto.DevBox.App.Windows;
using Ambysto.DevBox.Core.Agents;
using Ambysto.DevBox.Core.Containers;
using Ambysto.DevBox.Core.Licensing;
using Ambysto.DevBox.Core.Ports;
using Ambysto.DevBox.Core.Pro;
using Ambysto.DevBox.Core.Stop;
using Ambysto.DevBox.Core.Suite;
using Ambysto.Kit.Processes;
using Microsoft.UI.Dispatching;
using Windows.UI.Notifications;

namespace Ambysto.DevBox.App;

public sealed partial class AppOptions
{
    public const string PortsJsonFlag = "--ports-json";
    public const string ContainersJsonFlag = "--containers-json";
    public const string SnapshotJsonFlag = "--snapshot-json";
    public const string SuiteFolderFlag = SuiteFolderArgument.FlagName;
    public const string QuitAfterFlag = "--quit-after";

    public string OpenTarget { get; set; } = "ports";
    public string? PortsJsonPath { get; set; }
    public string? ContainersJsonPath { get; set; }
    public string? SnapshotJsonPath { get; set; }
    public string? SuiteFolderPath { get; set; }
    public int? QuitAfterSeconds { get; set; }
    public bool SuppressShellLaunch { get; set; }
    public bool DevProOverride { get; set; }
    public string? CustomHistoryDirPath { get; set; }
    public string? UpdateQaSpec { get; set; }

    public static AppOptions Parse(string[] args)
    {
        var options = new AppOptions();
        for (int i = 1; i < args.Length; i++)
        {
            var arg = args[i];
            if (string.Equals(arg, "--open", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                options.OpenTarget = args[++i].Trim().ToLowerInvariant();
            }
            else if (string.Equals(arg, PortsJsonFlag, StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                options.PortsJsonPath = args[++i];
            }
            else if (string.Equals(arg, ContainersJsonFlag, StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                options.ContainersJsonPath = args[++i];
            }
            else if (string.Equals(arg, SnapshotJsonFlag, StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                options.SnapshotJsonPath = args[++i];
            }
            else if (string.Equals(arg, SuiteFolderFlag, StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                options.SuiteFolderPath = SuiteFolderArgument.TryResolveTempSuiteFolder(args[++i]);
            }
            else if (string.Equals(arg, QuitAfterFlag, StringComparison.OrdinalIgnoreCase) &&
                     i + 1 < args.Length &&
                     int.TryParse(args[++i], NumberStyles.Integer, CultureInfo.InvariantCulture, out var secs) &&
                     secs > 0)
            {
                options.QuitAfterSeconds = secs;
            }
            else if (string.Equals(arg, "--no-shell-launch", StringComparison.OrdinalIgnoreCase))
            {
                options.SuppressShellLaunch = true;
            }
        }

        ParseDebugFlags(args, options);
        return options;
    }

    static partial void ParseDebugFlags(string[] args, AppOptions options);

#if DEBUG
    static partial void ParseDebugFlags(string[] args, AppOptions options)
    {
        for (int i = 1; i < args.Length; i++)
        {
            var arg = args[i];
            if (string.Equals(arg, "--pro", StringComparison.OrdinalIgnoreCase))
            {
                options.DevProOverride = true;
            }
            else if (string.Equals(arg, "--history-dir", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                options.CustomHistoryDirPath = args[++i];
            }
            else if (string.Equals(arg, "--update-qa", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                options.UpdateQaSpec = args[++i];
                options.SuppressShellLaunch = true;
            }
        }
    }
#endif
}

internal static partial class AlertNotifier
{
    internal const string AppId = "Ambysto.DevBox";

    internal static void UseAppId() => _ = SetCurrentProcessExplicitAppUserModelID(AppId);

    internal static bool TryNotify(DevBoxAlert alert)
    {
        ArgumentNullException.ThrowIfNull(alert);
        try
        {
            var notifier = ToastNotificationManager.CreateToastNotifier(AppId);
            if (notifier.Setting != NotificationSetting.Enabled)
            {
                return false;
            }

            var xml = ToastNotificationManager.GetTemplateContent(ToastTemplateType.ToastText02);
            var texts = xml.GetElementsByTagName("text");
            texts[0].AppendChild(xml.CreateTextNode(alert.Title));
            texts[1].AppendChild(xml.CreateTextNode(alert.Body));
            notifier.Show(new ToastNotification(xml));
            return true;
        }
        catch (Exception ex) when (ex is COMException or ArgumentException or UnauthorizedAccessException or InvalidOperationException)
        {
            return false;
        }
    }

    [LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int SetCurrentProcessExplicitAppUserModelID(string appId);
}

public sealed record DevBoxLiveSnapshot(
    DateTimeOffset TimestampUtc,
    ProcessSample ProcessSample,
    PortScanResult PortScan,
    IReadOnlyList<EngineCountsSnapshot> Runtimes,
    IReadOnlyDictionary<string, EngineSizesSnapshot> RuntimeSizes,
    IReadOnlyList<AgentSessionRow> AgentSessions,
    DevBoxCounts Counts);

public sealed class DevBoxRuntime : IDisposable
{
    public static readonly Version InstalledAppVersion = new(0, 1, 1);
    public static readonly Uri BuyProUri = new("https://devbox.ambysto.com");

    private readonly DispatcherQueue? _dispatcherQueue;
    private readonly DispatcherQueueTimer? _timer;
    private readonly DispatcherQueueTimer? _quitTimer;
    private readonly ProcessSampler _processSampler = new();
    private readonly ListeningSockets _listeningSockets = new();
    private readonly ServiceCatalog _serviceCatalog = new();
    private readonly WindowEnumerator _windowEnumerator = new();
    private readonly PortScanner _portScanner;
    private readonly RuntimeDetector _runtimeDetector;
    private readonly EngineClient _engineClient = new();
    private readonly ContainerActions _containerActions = new();
    private readonly AgentActivityTracker _agentTracker = new();
    // The Pro features come through one seam. The public build has none; a release build adds the private module.
    private static readonly IProFeatures SharedProFeatures = CreateProFeatures();
    private readonly IProFeatures _proFeatures = SharedProFeatures;
    private readonly IDevBoxAlertEvaluator? _alertEvaluator = SharedProFeatures.CreateAlertEvaluator();
    private readonly SuiteGlanceWriter _glanceWriter;
    private readonly IHistoryStore? _historyStore;
    private readonly Dictionary<string, EngineSizesSnapshot> _cachedSizes = new(StringComparer.OrdinalIgnoreCase);

    private DateTimeOffset _lastRefreshUtc = DateTimeOffset.MinValue;
    private bool _hasUnseenProAlert;
    private bool _disposed;

    public DevBoxRuntime(AppOptions options, DispatcherQueue? dispatcherQueue)
    {
        ArgumentNullException.ThrowIfNull(options);
        Options = options;
        _dispatcherQueue = dispatcherQueue;
        SystemLauncher.SuppressExternalLaunch = options.SuppressShellLaunch;

        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var appDataDir = Path.Combine(localAppData, "Ambysto", "DevBox");
        Directory.CreateDirectory(appDataDir);

        Entitlements = new EntitlementService(
            storageDirectory: appDataDir,
            licenseCheck: DevBoxLicenseConfig.Instance,
            devProOverride: options.DevProOverride,
            purchaseUrl: null);

        _portScanner = new PortScanner(
            _serviceCatalog,
            _windowEnumerator,
            Environment.ProcessId,
            userProfile);

        _runtimeDetector = new RuntimeDetector(userProfile, localAppData);

        var suiteFolder = !string.IsNullOrWhiteSpace(options.SuiteFolderPath)
            ? options.SuiteFolderPath
            : Path.Combine(localAppData, "Ambysto", "Suite");
        _glanceWriter = new SuiteGlanceWriter(suiteFolder);

        var historyDir = !string.IsNullOrWhiteSpace(options.CustomHistoryDirPath)
            ? options.CustomHistoryDirPath
            : Path.Combine(appDataDir, "History");
        _historyStore = _proFeatures.CreateHistoryStore(historyDir);
        _ = _historyStore?.PruneOldFiles(DateOnly.FromDateTime(DateTime.UtcNow));

        var exePath = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "AmbystoDevBox.exe");
        LoginItemManager = new LoginItem(exePath);
        Updates = CreateUpdateChecker(options.UpdateQaSpec);

        StopperService = new Stopper(
            new Win32ProcessIdentityVerifier(),
            Stopper.CreateWin32PoliteStopSender(_windowEnumerator),
            Environment.ProcessId);

        QuitterService = new AppQuitter(
            _windowEnumerator,
            new Win32WindowCloseVerifier(),
            Environment.ProcessId);

        Tray = new TrayIconController(
            onLeftClick: () => _dispatcherQueue?.TryEnqueue(TogglePopover),
            onRightClick: () => _dispatcherQueue?.TryEnqueue(() => ShowMainWindow("ports")));

        RefreshNow();

        if (_dispatcherQueue is not null)
        {
            _timer = _dispatcherQueue.CreateTimer();
            _timer.Interval = TimeSpan.FromSeconds(5);
            _timer.Tick += (_, _) => OnTimerTick();
            _timer.Start();

            if (options.QuitAfterSeconds is int quitSecs && quitSecs > 0)
            {
                _quitTimer = _dispatcherQueue.CreateTimer();
                _quitTimer.Interval = TimeSpan.FromSeconds(quitSecs);
                _quitTimer.IsRepeating = false;
                _quitTimer.Tick += (_, _) =>
                {
                    Dispose();
                    Environment.Exit(0);
                };
                _quitTimer.Start();
            }
        }
    }

    public AppOptions Options { get; }
    public EntitlementService Entitlements { get; }
    public LoginItem LoginItemManager { get; }
    public UpdateChecker Updates { get; }
    public Stopper StopperService { get; }
    public AppQuitter QuitterService { get; }
    public ContainerActions ContainerActionsService => _containerActions;
    public IHistoryStore? History => _historyStore;

    /// <summary>The Pro features of this build (none in the public build, whatever the key says).</summary>
    public IProFeatures ProFeatures => _proFeatures;

#pragma warning disable CA1859 // the seam is the interface on purpose: the module's type exists in only one of the two builds
    private static IProFeatures CreateProFeatures()
#pragma warning restore CA1859
    {
#if DEVBOX_PRO
        return new Ambysto.DevBox.Pro.ProModule();
#else
        return NoProFeatures.Instance;
#endif
    }
    public TrayIconController Tray { get; }

    public DevBoxLiveSnapshot LatestSnapshot { get; private set; } = null!;
    public bool IsPro => Entitlements.Current.IsPro;
    public bool BackgroundAlertsEnabled { get; set; } = true;

    public MainWindow? MainWindow { get; set; }
    public PopoverWindow? PopoverWindow { get; set; }

    public event Action<DevBoxLiveSnapshot>? SnapshotUpdated;

    public static void RunHeadlessAndExit(AppOptions options)
    {
        using var runtime = new DevBoxRuntime(options, dispatcherQueue: null);
        var snap = runtime.LatestSnapshot;

        if (!string.IsNullOrWhiteSpace(options.PortsJsonPath))
        {
            var dir = Path.GetDirectoryName(Path.GetFullPath(options.PortsJsonPath));
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            using var ms = new MemoryStream();
            using (var writer = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true }))
            {
                writer.WriteStartObject();
                writer.WriteString("generatedAtUtc", snap.TimestampUtc.ToString("O"));
                writer.WriteNumber("listeningServerCount", snap.PortScan.ListeningServerCount);
                writer.WriteNumber("openToNetworkCount", snap.PortScan.OpenToNetworkCount);
                writer.WriteStartArray("ports");
                foreach (var p in snap.PortScan.Rows)
                {
                    writer.WriteStartObject();
                    writer.WriteNumber("port", p.Port);
                    writer.WriteNumber("pid", p.ProcessId);
                    writer.WriteString("processName", p.ProcessName);
                    writer.WriteString("reachability", p.AddressDisplayLabel);
                    writer.WriteString("role", p.Classification.Role.ToString());
                    writer.WriteString("project", p.Project);
                    writer.WriteStartArray("addresses");
                    foreach (var a in p.Addresses)
                    {
                        writer.WriteStringValue(a);
                    }

                    writer.WriteEndArray();
                    writer.WriteEndObject();
                }

                writer.WriteEndArray();
                writer.WriteEndObject();
            }

            File.WriteAllText(options.PortsJsonPath, Encoding.UTF8.GetString(ms.ToArray()), Encoding.UTF8);
        }

        if (!string.IsNullOrWhiteSpace(options.ContainersJsonPath))
        {
            var dir = Path.GetDirectoryName(Path.GetFullPath(options.ContainersJsonPath));
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            using var ms = new MemoryStream();
            using (var writer = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true }))
            {
                writer.WriteStartObject();
                writer.WriteString("generatedAtUtc", snap.TimestampUtc.ToString("O"));
                writer.WriteStartArray("runtimes");
                foreach (var rt in snap.Runtimes)
                {
                    writer.WriteStartObject();
                    writer.WriteString("id", rt.Runtime.Id);
                    writer.WriteString("displayName", rt.Runtime.DisplayName);
                    writer.WriteString("engineVersion", rt.EngineVersion);
                    writer.WriteNumber("runningContainers", rt.RunningContainersCount);
                    writer.WriteNumber("stoppedContainers", rt.StoppedContainersCount);
                    writer.WriteEndObject();
                }

                writer.WriteEndArray();
                writer.WriteEndObject();
            }

            File.WriteAllText(options.ContainersJsonPath, Encoding.UTF8.GetString(ms.ToArray()), Encoding.UTF8);
        }

        if (!string.IsNullOrWhiteSpace(options.SnapshotJsonPath))
        {
            var dir = Path.GetDirectoryName(Path.GetFullPath(options.SnapshotJsonPath));
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            // The readout is a Pro feature of the private module; a build without it writes no file.
            var json = SharedProFeatures.FormatJson(
                snap.TimestampUtc,
                snap.PortScan.Rows,
                snap.Runtimes,
                snap.RuntimeSizes,
                snap.AgentSessions);
            if (json is not null)
            {
                File.WriteAllText(options.SnapshotJsonPath, json, Encoding.UTF8);
            }
        }
    }

    private void OnTimerTick()
    {
        var anyVisible = MainWindow is not null || PopoverWindow is not null;
        var interval = anyVisible ? TimeSpan.FromSeconds(2) : TimeSpan.FromSeconds(10);
        if ((DateTimeOffset.UtcNow - _lastRefreshUtc) >= interval)
        {
            RefreshNow();
        }
    }

    public DevBoxLiveSnapshot RefreshNow(bool refreshContainerSizes = false)
    {
        var nowUtc = DateTimeOffset.UtcNow;
        _lastRefreshUtc = nowUtc;

        var sample = _processSampler.Sample();
        var SnapshotForSockets = new ProcessSnapshot(sample.AllProcesses, sample.UnreadableProcessCount);
        var sockets = _listeningSockets.ReadAll(SnapshotForSockets);

        var runtimes = new List<EngineCountsSnapshot>();
        var bindings = new List<PublishedPortBinding>();
        foreach (var rt in _runtimeDetector.DetectRuntimes())
        {
            if (rt.IsRemote)
            {
                continue;
            }

            try
            {
                var counts = _engineClient.ReadCountsAsync(rt).GetAwaiter().GetResult();
                if (counts is not null)
                {
                    runtimes.Add(counts);
                    bindings.AddRange(counts.PublishedPortBindings);
                    if (refreshContainerSizes || !_cachedSizes.ContainsKey(rt.Id))
                    {
                        var sizes = _engineClient.ReadSizesAsync(rt, nowUtc, forceRefresh: refreshContainerSizes).GetAwaiter().GetResult();
                        if (sizes is not null)
                        {
                            _cachedSizes[rt.Id] = sizes;
                        }
                    }
                }
            }
            catch
            {
            }
        }

        var portScan = _portScanner.BuildPortRows(sample, sockets, bindings);
        var sessions = SessionBuilder.BuildSessions(sample, nowUtc, _agentTracker);

        var hasRunaway = false;
        var busyAgents = 0;
        foreach (var s in sessions)
        {
            if (s.Status == AgentSessionStatus.Busy)
            {
                busyAgents++;
            }

            if (s.IsRunaway)
            {
                hasRunaway = true;
            }
        }

        int? runningContainers = null;
        if (runtimes.Count > 0)
        {
            var sum = 0;
            foreach (var r in runtimes)
            {
                sum += r.RunningContainersCount;
            }

            runningContainers = sum;
        }

        if (IsPro && BackgroundAlertsEnabled)
        {
            var alerts = _alertEvaluator?.Evaluate(portScan.Rows, runtimes, sessions, nowUtc, isPro: true) ?? [];
            if (alerts.Count > 0)
            {
                _hasUnseenProAlert = true;
                foreach (var alert in alerts)
                {
                    AlertNotifier.TryNotify(alert);
                }
            }
        }

        if (IsPro)
        {
            _ = _historyStore?.RecordIfDue(nowUtc, portScan.Rows, sessions);
        }

        var devBoxCounts = new DevBoxCounts(
            portScan.ListeningServerCount,
            portScan.OpenToNetworkCount,
            runningContainers,
            busyAgents,
            hasRunaway,
            _hasUnseenProAlert);

        try
        {
            _glanceWriter.Publish(devBoxCounts, nowUtc, nowUtc);
        }
        catch
        {
        }

        Tray.Update(devBoxCounts);

        LatestSnapshot = new DevBoxLiveSnapshot(
            nowUtc,
            sample,
            portScan,
            runtimes,
            new Dictionary<string, EngineSizesSnapshot>(_cachedSizes, StringComparer.OrdinalIgnoreCase),
            sessions,
            devBoxCounts);

        SnapshotUpdated?.Invoke(LatestSnapshot);
        return LatestSnapshot;
    }

    public void NotifyEntitlementChanged()
    {
        _alertEvaluator?.OnEntitlementChanged(IsPro);
        if (!IsPro)
        {
            _hasUnseenProAlert = false;
        }

        RefreshNow();
    }

    public void ShowMainWindow(string section = "ports")
    {
        _hasUnseenProAlert = false;
        if (MainWindow is null)
        {
            MainWindow = new MainWindow(this);
            MainWindow.Closed += (_, _) => MainWindow = null;
        }

        MainWindow.NavigateToSection(section);
        MainWindow.Activate();
    }

    public void TogglePopover()
    {
        if (PopoverWindow is not null)
        {
            PopoverWindow.Close();
            PopoverWindow = null;
            return;
        }

        PopoverWindow = new PopoverWindow(this);
        PopoverWindow.Closed += (_, _) => PopoverWindow = null;
        PopoverWindow.Activate();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _timer?.Stop();
        _quitTimer?.Stop();
        Tray.Dispose();
        Updates.Dispose();
    }

    private static UpdateChecker CreateUpdateChecker(string? qaSpec)
    {
        if (string.IsNullOrWhiteSpace(qaSpec))
        {
            return new UpdateChecker();
        }

        return new UpdateChecker(new QaHttpMessageHandler(qaSpec));
    }

    private sealed class QaHttpMessageHandler : HttpMessageHandler
    {
        private readonly string _spec;

        public QaHttpMessageHandler(string spec)
        {
            _spec = spec;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (_spec.StartsWith("available:", StringComparison.OrdinalIgnoreCase))
            {
                var ver = _spec.Substring("available:".Length).Trim();
                var json = $"{{\"version\":\"{ver}\",\"url\":\"https://devbox.ambysto.com/download\"}}";
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(json, Encoding.UTF8, "application/json")
                });
            }

            if (string.Equals(_spec, "current", StringComparison.OrdinalIgnoreCase))
            {
                var json = $"{{\"version\":\"{InstalledAppVersion}\",\"url\":\"https://devbox.ambysto.com/download\"}}";
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(json, Encoding.UTF8, "application/json")
                });
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
        }
    }
}
