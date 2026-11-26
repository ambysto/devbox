using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using Ambysto.DevBox.Core.Agents;
using Ambysto.DevBox.Core.Containers;
using Ambysto.DevBox.Core.Licensing;
using Ambysto.DevBox.Core.Ports;
using Ambysto.DevBox.Core.Pro;
using Ambysto.DevBox.Core.Stop;
using Ambysto.DevBox.Core.Units;
using Ambysto.Kit.Processes;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using Windows.UI;

namespace Ambysto.DevBox.App.Windows;

public sealed partial class MainWindow : Window
{
    private readonly DevBoxRuntime _runtime;
    private bool _suppressToggleEvents;
    private StopTargetPlan? _pendingStopPlan;

    public MainWindow(DevBoxRuntime runtime)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        _runtime = runtime;
        InitializeComponent();

        var icon = Path.Combine(AppContext.BaseDirectory, "Assets", "AmbystoDevBox.ico");
        if (File.Exists(icon))
        {
            try
            {
                AppWindow.SetIcon(icon);
                AboutLogoImage.Source = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri(icon));
            }
            catch (Exception)
            {
            }
        }

        AppWindow.Resize(new SizeInt32(1060, 720));

        SyncSettingsControls();
        UpdateFromSnapshot(_runtime.LatestSnapshot);

        _runtime.SnapshotUpdated += UpdateFromSnapshot;
        Closed += (_, _) => _runtime.SnapshotUpdated -= UpdateFromSnapshot;
    }

    public void NavigateToSection(string section)
    {
        var norm = (section ?? "ports").Trim().ToLowerInvariant();
        PortsView.Visibility = norm == "ports" ? Visibility.Visible : Visibility.Collapsed;
        ContainersView.Visibility = norm == "containers" ? Visibility.Visible : Visibility.Collapsed;
        AgentsView.Visibility = norm == "agents" ? Visibility.Visible : Visibility.Collapsed;
        HistoryView.Visibility = norm == "history" ? Visibility.Visible : Visibility.Collapsed;
        SettingsView.Visibility = norm == "settings" ? Visibility.Visible : Visibility.Collapsed;
        AboutView.Visibility = norm == "about" ? Visibility.Visible : Visibility.Collapsed;

        if (norm == "history")
        {
            RenderHistoryView();
        }
        else if (norm is "settings" or "about")
        {
            SyncSettingsControls();
        }
    }

    public void UpdateFromSnapshot(DevBoxLiveSnapshot? snapshot)
    {
        if (snapshot is null)
        {
            return;
        }

        TrayTooltipPreviewText.Text = _runtime.Tray.CurrentTooltip;
        AutomationProperties.SetName(TrayTooltipPreviewText, _runtime.Tray.CurrentTooltip);

        RenderPortsView(snapshot);
        RenderContainersView(snapshot);
        RenderAgentsView(snapshot);
        if (HistoryView.Visibility == Visibility.Visible)
        {
            RenderHistoryView();
        }
    }

    private void RenderPortsView(DevBoxLiveSnapshot snapshot)
    {
        var summary = string.Create(
            CultureInfo.InvariantCulture,
            $"{snapshot.PortScan.ListeningServerCount} listening servers · {snapshot.PortScan.OpenToNetworkCount} open to network");
        PortsSummaryText.Text = summary;
        AutomationProperties.SetName(PortsSummaryText, summary);

        var (filtered, emptyMessage) = PortScanner.FilterByQuery(snapshot.PortScan.Rows, PortsSearchTextBox.Text);
        if (!string.IsNullOrWhiteSpace(emptyMessage))
        {
            PortsEmptyMessageText.Text = emptyMessage;
            AutomationProperties.SetName(PortsEmptyMessageText, emptyMessage);
            PortsEmptyMessageText.Visibility = Visibility.Visible;
        }
        else
        {
            PortsEmptyMessageText.Text = string.Empty;
            PortsEmptyMessageText.Visibility = Visibility.Collapsed;
        }

        var processesByPid = new Dictionary<int, ProcessRecord>();
        foreach (var p in snapshot.ProcessSample.AllProcesses)
        {
            processesByPid[p.Identity.ProcessId] = p;
        }

        PortsListPanel.Children.Clear();
        foreach (var row in filtered)
        {
            var card = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(255, 0x10, 0x10, 0x11)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(255, 0x22, 0x22, 0x24)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12, 8, 12, 8),
            };

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var leftStack = new StackPanel { Spacing = 2 };
            var titleLine = string.Create(
                CultureInfo.InvariantCulture,
                $":{row.Port} · {row.ProcessName} (PID {row.ProcessId}) · {row.AddressDisplayLabel}");
            var titleBlock = new TextBlock
            {
                Text = titleLine,
                FontSize = 13,
                Foreground = new SolidColorBrush(Color.FromArgb(255, 0xE8, 0xE8, 0xE6)),
            };
            AutomationProperties.SetAutomationId(titleBlock, "PortRowTitle");
            AutomationProperties.SetName(titleBlock, titleLine);
            leftStack.Children.Add(titleBlock);

            var detailLine = BuildPortDetailLine(row);
            var detailBlock = new TextBlock
            {
                Text = detailLine,
                FontSize = 11,
                Foreground = new SolidColorBrush(Color.FromArgb(255, 0x8A, 0x8A, 0x8C)),
                TextWrapping = TextWrapping.Wrap,
            };
            leftStack.Children.Add(detailBlock);
            grid.Children.Add(leftStack);

            var rightPanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(rightPanel, 1);

            if (row.Classification.CanStopProcess)
            {
                var stopBtn = new Button { Content = "Stop", FontSize = 12 };
                AutomationProperties.SetAutomationId(stopBtn, $"StopPortButton_{row.Port}");
                AutomationProperties.SetName(stopBtn, $"Stop port {row.Port}");
                var capturedRow = row;
                var capturedProcs = processesByPid;
                var capturedAllRows = snapshot.PortScan.Rows;
                stopBtn.Click += (_, _) =>
                {
                    var plan = _runtime.StopperService.BuildStopPlan(capturedRow, capturedProcs, capturedAllRows);
                    if (!plan.IsAllowed)
                    {
                        ShowPortActionStatus(plan.RefusalReason ?? "Cannot stop this process.");
                        return;
                    }

                    _pendingStopPlan = plan;
                    var chainDesc = plan.EscalatedToRunnerParent
                        ? $" (via {string.Join(" -> ", plan.ParentChainDisplay)})"
                        : string.Empty;
                    var confirmMsg = $"Stop {plan.TargetProcessName} (PID {plan.TargetIdentity.ProcessId}){chainDesc} on port {plan.Port}?";
                    StopConfirmationText.Text = confirmMsg;
                    AutomationProperties.SetName(StopConfirmationText, confirmMsg);
                    StopConfirmationPanel.Visibility = Visibility.Visible;
                };
                rightPanel.Children.Add(stopBtn);
            }
            else if (row.Classification.CanQuitApp &&
                     row.Classification.OwningAppRootPid is int appPid &&
                     processesByPid.TryGetValue(appPid, out var appProc) &&
                     appProc.ExecutablePath is not null)
            {
                var appName = row.Classification.OwningAppName ?? appProc.Name;
                var quitBtn = new Button { Content = $"Quit {appName}", FontSize = 12 };
                AutomationProperties.SetAutomationId(quitBtn, $"QuitAppPortButton_{row.Port}");
                var capturedIdentity = appProc.Identity;
                var capturedExe = appProc.ExecutablePath;
                quitBtn.Click += (_, _) =>
                {
                    var res = _runtime.QuitterService.RequestGracefulQuit(capturedIdentity, capturedExe, appName);
                    ShowPortActionStatus(res.Message);
                    _runtime.RefreshNow();
                };
                rightPanel.Children.Add(quitBtn);
            }
            else if (row.Classification.CopyableServiceCommand is string svcCmd)
            {
                var copyBtn = new Button { Content = "Copy Stop-Service", FontSize = 12 };
                AutomationProperties.SetAutomationId(copyBtn, $"CopyServiceCmdButton_{row.Port}");
                copyBtn.Click += (_, _) =>
                {
                    var pkg = new DataPackage();
                    pkg.SetText(svcCmd);
                    Clipboard.SetContent(pkg);
                    ShowPortActionStatus($"Copied: {svcCmd}");
                };
                rightPanel.Children.Add(copyBtn);
            }

            grid.Children.Add(rightPanel);
            card.Child = grid;
            PortsListPanel.Children.Add(card);
        }
    }

    private static string BuildPortDetailLine(PortListenerRow row)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(row.Project))
        {
            parts.Add($"Project: {row.Project}");
        }

        if (row.Classification.Role == ListenerRoleKind.ContainerForwarder &&
            !string.IsNullOrWhiteSpace(row.Classification.ContainerName))
        {
            parts.Add($"Container: {row.Classification.ContainerName}");
        }
        else if (row.Classification.Role == ListenerRoleKind.PartOfApp &&
                 !string.IsNullOrWhiteSpace(row.Classification.OwningAppName))
        {
            parts.Add($"Part of {row.Classification.OwningAppName}");
        }
        else if (row.Classification.Role == ListenerRoleKind.BackgroundService &&
                 !string.IsNullOrWhiteSpace(row.Classification.ServiceName))
        {
            parts.Add($"Windows Service: {row.Classification.ServiceName}");
        }
        else if (!string.IsNullOrWhiteSpace(row.Classification.SystemHint))
        {
            parts.Add(row.Classification.SystemHint);
        }

        if (row.MemoryBytes is long mem)
        {
            parts.Add($"RAM: {ByteFormatter.FormatBytes(mem)}");
        }

        return parts.Count > 0 ? string.Join(" · ", parts) : row.Classification.Role.ToString();
    }

    private void RenderContainersView(DevBoxLiveSnapshot snapshot)
    {
        ContainersListPanel.Children.Clear();
        if (snapshot.Runtimes.Count == 0)
        {
            var emptyBlock = new TextBlock
            {
                Text = "No local container runtime detected. Start Docker Desktop or Rancher Desktop to inspect containers and VM disk space.",
                FontSize = 13,
                Foreground = new SolidColorBrush(Color.FromArgb(255, 0x8A, 0x8A, 0x8C)),
                TextWrapping = TextWrapping.Wrap,
            };
            AutomationProperties.SetAutomationId(emptyBlock, "ContainersEmptyStateText");
            ContainersListPanel.Children.Add(emptyBlock);
            return;
        }

        foreach (var rt in snapshot.Runtimes)
        {
            snapshot.RuntimeSizes.TryGetValue(rt.Runtime.Id, out var sizes);
            var card = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(255, 0x10, 0x10, 0x11)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(255, 0x22, 0x22, 0x24)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(14),
            };

            var stack = new StackPanel { Spacing = 8 };
            var headerText = $"{rt.Runtime.DisplayName} (Engine {rt.EngineVersion}) · {rt.RunningContainersCount} running · {rt.StoppedContainersCount} stopped";
            stack.Children.Add(new TextBlock
            {
                Text = headerText,
                FontSize = 14,
                Foreground = new SolidColorBrush(Color.FromArgb(255, 0xE8, 0xE8, 0xE6)),
            });

            if (sizes is not null)
            {
                var diskText = $"VM Disk on Host: {ByteFormatter.FormatBytes(sizes.VmDiskOccupiedBytes)} · Images: {ByteFormatter.FormatBytes(sizes.ImagesTotalBytes)} · Dangling Images: {sizes.DanglingImagesCount} ({ByteFormatter.FormatBytes(sizes.DanglingImagesReclaimableBytes)}) · Build Cache Reclaimable (up to): {ByteFormatter.FormatBytes(sizes.BuildCacheReclaimableBytes)}";
                stack.Children.Add(new TextBlock
                {
                    Text = diskText,
                    FontSize = 12,
                    Foreground = new SolidColorBrush(Color.FromArgb(255, 0x8A, 0x8A, 0x8C)),
                    TextWrapping = TextWrapping.Wrap,
                });

                var actionsRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                if (sizes.BuildCacheReclaimableBytes > 0)
                {
                    var clearCacheBtn = new Button { Content = "Clear Build Cache…", FontSize = 12 };
                    var capturedRt = rt.Runtime;
                    clearCacheBtn.Click += async (_, _) =>
                    {
                        var plan = _runtime.ContainerActionsService.BuildClearBuildCachePlan(capturedRt);
                        var dialog = new ContentDialog
                        {
                            Title = "Clear Build Cache",
                            Content = plan.UpperBoundNotice ?? "Clear unused build cache entries?",
                            PrimaryButtonText = "Clear Build Cache",
                            CloseButtonText = "Cancel",
                            DefaultButton = ContentDialogButton.None,
                            XamlRoot = Content.XamlRoot,
                        };
                        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
                        {
                            var res = await _runtime.ContainerActionsService.ExecuteAsync(capturedRt, plan);
                            ShowContainerActionStatus(res.DiskReportLine);
                            _runtime.RefreshNow(refreshContainerSizes: true);
                        }
                    };
                    actionsRow.Children.Add(clearCacheBtn);
                }

                stack.Children.Add(actionsRow);
            }

            card.Child = stack;
            ContainersListPanel.Children.Add(card);
        }
    }

    private void RenderAgentsView(DevBoxLiveSnapshot snapshot)
    {
        AgentsListPanel.Children.Clear();
        if (snapshot.AgentSessions.Count == 0)
        {
            var emptyBlock = new TextBlock
            {
                Text = "No active AI coding agent sessions detected.",
                FontSize = 13,
                Foreground = new SolidColorBrush(Color.FromArgb(255, 0x8A, 0x8A, 0x8C)),
            };
            AutomationProperties.SetAutomationId(emptyBlock, "AgentsEmptyStateText");
            AgentsListPanel.Children.Add(emptyBlock);
            return;
        }

        foreach (var session in snapshot.AgentSessions)
        {
            var card = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(255, 0x10, 0x10, 0x11)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(255, 0x22, 0x22, 0x24)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12, 8, 12, 8),
            };

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var left = new StackPanel { Spacing = 2 };
            var statusLabel = session.IsRunaway ? $"RUNAWAY ({session.RunawayReason})" : session.Status.ToString();
            var title = $"{session.DisplayLabel} · {statusLabel} · {ByteFormatter.FormatBytes(session.TotalMemoryBytes)} ({session.ProcessCount} processes)";
            left.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = 13,
                Foreground = new SolidColorBrush(Color.FromArgb(255, 0xE8, 0xE8, 0xE6)),
            });

            var detail = session.ManagedByApp is not null
                ? $"Managed by {session.ManagedByApp} · Project: {session.Project ?? "-"}"
                : $"Root PID {session.RootIdentity.ProcessId} · Project: {session.Project ?? "-"}";
            left.Children.Add(new TextBlock
            {
                Text = detail,
                FontSize = 11,
                Foreground = new SolidColorBrush(Color.FromArgb(255, 0x8A, 0x8A, 0x8C)),
            });
            grid.Children.Add(left);

            if (session.CanStopSession)
            {
                var stopBtn = new Button { Content = "Stop Session", FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
                Grid.SetColumn(stopBtn, 1);
                var capturedSession = session;
                stopBtn.Click += async (_, _) =>
                {
                    var res = await _runtime.StopperService.ExecuteStopSessionAsync(capturedSession);
                    AgentsActionStatusText.Text = res.Message;
                    AgentsActionStatusText.Visibility = Visibility.Visible;
                    _runtime.RefreshNow();
                };
                grid.Children.Add(stopBtn);
            }

            card.Child = grid;
            AgentsListPanel.Children.Add(card);
        }
    }

    private void RenderHistoryView()
    {
        HistoryListPanel.Children.Clear();
        var isPro = _runtime.IsPro;
        // History and export are Pro features of the private module; a key alone does not unlock them in a build without it.
        var featuresOn = isPro && _runtime.ProFeatures.Available;
        ExportMarkdownButton.IsEnabled = featuresOn;
        ExportJsonButton.IsEnabled = featuresOn;

        if (!isPro)
        {
            HistoryProGateText.Text = "7-Day History and Snapshot Export are Ambysto DevBox Pro features. Activate a license key in Settings & License to unlock.";
            return;
        }

        if (!featuresOn)
        {
            HistoryProGateText.Text = "7-Day History and Snapshot Export are not part of this build.";
            return;
        }

        HistoryProGateText.Text = "Pro Active: Recording port and AI agent snapshots every 5 minutes and on port-set changes (retained for 7 days).";
        var entries = _runtime.History?.ReadLastSevenDays(DateOnly.FromDateTime(DateTime.UtcNow)) ?? [];
        for (int i = entries.Count - 1; i >= Math.Max(0, entries.Count - 25); i--)
        {
            var e = entries[i];
            var line = $"{e.TimestampUtc:yyyy-MM-dd HH:mm:ss} UTC · {e.Ports.Count} ports · {e.Sessions.Count} agent sessions";
            var block = new TextBlock
            {
                Text = line,
                FontSize = 12,
                Foreground = new SolidColorBrush(Color.FromArgb(255, 0xE8, 0xE8, 0xE6)),
            };
            AutomationProperties.SetAutomationId(block, "HistoryEntryRow");
            AutomationProperties.SetName(block, line);
            HistoryListPanel.Children.Add(block);
        }
    }

    private void SyncSettingsControls()
    {
        _suppressToggleEvents = true;
        try
        {
            var ent = _runtime.Entitlements.Current;
            var edition = ent.IsPro ? "Pro Edition" : "Free Edition";
            SidebarEditionText.Text = edition;
            AutomationProperties.SetName(SidebarEditionText, edition);
            EditionStatusText.Text = edition;
            AutomationProperties.SetName(EditionStatusText, edition);

            if (!string.IsNullOrWhiteSpace(ent.StatusMessage))
            {
                LicenseStatusText.Text = ent.StatusMessage;
                AutomationProperties.SetName(LicenseStatusText, ent.StatusMessage);
            }
            else if (ent.IsPro && !string.IsNullOrWhiteSpace(ent.RegisteredTo))
            {
                var regText = $"Registered to {ent.RegisteredTo}";
                LicenseStatusText.Text = regText;
                AutomationProperties.SetName(LicenseStatusText, regText);
            }

            // The alerts need the private module too; a key alone does not unlock them in a build without it.
            BackgroundAlertsToggle.IsEnabled = ent.IsPro && _runtime.ProFeatures.Available;
            BackgroundAlertsToggle.IsChecked = ent.IsPro && _runtime.ProFeatures.Available && _runtime.BackgroundAlertsEnabled;
            LaunchAtLoginToggle.IsChecked = _runtime.LoginItemManager.IsOn;
        }
        finally
        {
            _suppressToggleEvents = false;
        }
    }

    private void ShowPortActionStatus(string message)
    {
        PortsActionStatusText.Text = message;
        AutomationProperties.SetName(PortsActionStatusText, message);
        PortsActionStatusText.Visibility = Visibility.Visible;
    }

    private void ShowContainerActionStatus(string message)
    {
        ContainersActionStatusText.Text = message;
        AutomationProperties.SetName(ContainersActionStatusText, message);
        ContainersActionStatusText.Visibility = Visibility.Visible;
    }

    private void OnPortsNavClick(object sender, RoutedEventArgs e) => NavigateToSection("ports");
    private void OnContainersNavClick(object sender, RoutedEventArgs e) => NavigateToSection("containers");
    private void OnAgentsNavClick(object sender, RoutedEventArgs e) => NavigateToSection("agents");
    private void OnHistoryNavClick(object sender, RoutedEventArgs e) => NavigateToSection("history");
    private void OnSettingsNavClick(object sender, RoutedEventArgs e) => NavigateToSection("settings");
    private void OnAboutNavClick(object sender, RoutedEventArgs e) => NavigateToSection("about");
    private void OnTogglePopoverClick(object sender, RoutedEventArgs e) => _runtime.TogglePopover();

    private async void OnStarOnGitHubClick(object sender, RoutedEventArgs e)
    {
        _ = await SystemLauncher.LaunchHttpsAsync(new Uri("https://github.com/ambysto/devbox"));
    }

    private async void OnOpenWebsiteClick(object sender, RoutedEventArgs e)
    {
        _ = await SystemLauncher.LaunchHttpsAsync(new Uri("https://devbox.ambysto.com/"));
    }

    private async void OnBuyCoffeeClick(object sender, RoutedEventArgs e)
    {
        _ = await SystemLauncher.LaunchHttpsAsync(new Uri("https://buymeacoffee.com/ambysto"));
    }

    private void OnRefreshClick(object sender, RoutedEventArgs e) => _runtime.RefreshNow();
    private void OnRefreshContainersClick(object sender, RoutedEventArgs e) => _runtime.RefreshNow(refreshContainerSizes: true);

    private void OnPortsSearchTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_runtime.LatestSnapshot is { } snap)
        {
            RenderPortsView(snap);
        }
    }

    private async void OnConfirmStopClick(object sender, RoutedEventArgs e)
    {
        StopConfirmationPanel.Visibility = Visibility.Collapsed;
        if (_pendingStopPlan is not { } plan)
        {
            return;
        }

        _pendingStopPlan = null;
        var res = await _runtime.StopperService.ExecuteStopAsync(plan);
        ShowPortActionStatus(res.Message);
        _runtime.RefreshNow();
    }

    private void OnCancelStopClick(object sender, RoutedEventArgs e)
    {
        _pendingStopPlan = null;
        StopConfirmationPanel.Visibility = Visibility.Collapsed;
    }

    private void OnExportMarkdownClick(object sender, RoutedEventArgs e)
    {
        if (!_runtime.IsPro || !_runtime.ProFeatures.Available)
        {
            return;
        }

        var snap = _runtime.LatestSnapshot;
        var md = _runtime.ProFeatures.FormatMarkdown(
            snap.TimestampUtc,
            snap.PortScan.Rows,
            snap.Runtimes,
            snap.RuntimeSizes,
            snap.AgentSessions);
        var reportsDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Ambysto",
            "DevBox",
            "exports");
        Directory.CreateDirectory(reportsDir);
        var outPath = Path.Combine(reportsDir, "devbox-snapshot.md");
        File.WriteAllText(outPath, md!, Encoding.UTF8);
        var msg = $"Exported Markdown snapshot to {outPath}";
        ExportStatusText.Text = msg;
        AutomationProperties.SetName(ExportStatusText, msg);
    }

    private void OnExportJsonClick(object sender, RoutedEventArgs e)
    {
        if (!_runtime.IsPro || !_runtime.ProFeatures.Available)
        {
            return;
        }

        var snap = _runtime.LatestSnapshot;
        var json = _runtime.ProFeatures.FormatJson(
            snap.TimestampUtc,
            snap.PortScan.Rows,
            snap.Runtimes,
            snap.RuntimeSizes,
            snap.AgentSessions);
        var reportsDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Ambysto",
            "DevBox",
            "exports");
        Directory.CreateDirectory(reportsDir);
        var outPath = Path.Combine(reportsDir, "devbox-snapshot.json");
        File.WriteAllText(outPath, json!, Encoding.UTF8);
        var msg = $"Exported JSON snapshot to {outPath}";
        ExportStatusText.Text = msg;
        AutomationProperties.SetName(ExportStatusText, msg);
    }

    private void OnActivateLicenseClick(object sender, RoutedEventArgs e)
    {
        _ = _runtime.Entitlements.ActivateKey(LicenseKeyTextBox.Text ?? string.Empty);
        _runtime.NotifyEntitlementChanged();
        SyncSettingsControls();
    }

    private void OnDeactivateLicenseClick(object sender, RoutedEventArgs e)
    {
        _runtime.Entitlements.DeactivateKey();
        _runtime.NotifyEntitlementChanged();
        SyncSettingsControls();
    }

    private void OnBackgroundAlertsToggleChanged(object sender, RoutedEventArgs e)
    {
        if (_suppressToggleEvents)
        {
            return;
        }

        _runtime.BackgroundAlertsEnabled = BackgroundAlertsToggle.IsChecked == true;
    }

    private void OnLaunchAtLoginToggleChanged(object sender, RoutedEventArgs e)
    {
        if (_suppressToggleEvents)
        {
            return;
        }

        if (LaunchAtLoginToggle.IsChecked == true)
        {
            _runtime.LoginItemManager.TurnOn();
        }
        else
        {
            _runtime.LoginItemManager.TurnOff();
        }
    }

    private async void OnCheckForUpdatesClick(object sender, RoutedEventArgs e)
    {
        UpdateStatusText.Text = "Checking for updates…";
        AutomationProperties.SetName(UpdateStatusText, UpdateStatusText.Text);

        var res = await _runtime.Updates.CheckAsync(DevBoxRuntime.InstalledAppVersion, CancellationToken.None);
        string msg;
        if (res.State == UpdateState.Available && res.Version is not null)
        {
            msg = $"Update available: v{res.Version} ({res.DownloadPage})";
            if (res.DownloadPage is not null)
            {
                _ = await SystemLauncher.LaunchHttpsAsync(res.DownloadPage);
            }
        }
        else if (res.State == UpdateState.Current)
        {
            msg = $"You are running the latest version (v{DevBoxRuntime.InstalledAppVersion}).";
        }
        else
        {
            msg = "Could not check for updates.";
        }

        UpdateStatusText.Text = msg;
        AutomationProperties.SetName(UpdateStatusText, msg);
    }
}
