using System;
using System.Globalization;
using System.IO;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Windows.Graphics;

namespace Ambysto.DevBox.App.Windows;

public sealed partial class PopoverWindow : Window
{
    private readonly DevBoxRuntime _runtime;

    public PopoverWindow(DevBoxRuntime runtime)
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
            }
            catch (Exception)
            {
            }
        }

        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsAlwaysOnTop = true;
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = false;
            presenter.IsResizable = false;
        }

        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        const int width = 320;
        const int height = 310;
        int x = Math.Max(area.X + 12, area.X + area.Width - width - 16);
        int y = Math.Max(area.Y + 12, area.Y + area.Height - height - 16);
        AppWindow.MoveAndResize(new RectInt32(x, y, width, height));

        UpdateFromSnapshot(_runtime.LatestSnapshot);
        _runtime.SnapshotUpdated += UpdateFromSnapshot;
        Closed += (_, _) => _runtime.SnapshotUpdated -= UpdateFromSnapshot;
    }

    public void UpdateFromSnapshot(DevBoxLiveSnapshot? snapshot)
    {
        if (snapshot is null)
        {
            return;
        }

        var c = snapshot.Counts;
        var servers = string.Create(CultureInfo.InvariantCulture, $"Servers: {c.ListeningServers}");
        PopoverServersText.Text = servers;
        AutomationProperties.SetName(PopoverServersText, servers);

        var openNet = string.Create(CultureInfo.InvariantCulture, $"Open to network: {c.OpenToNetwork}");
        PopoverOpenToNetworkText.Text = openNet;
        AutomationProperties.SetName(PopoverOpenToNetworkText, openNet);

        if (c.RunningContainers is int containersCount)
        {
            PopoverContainersRow.Visibility = Visibility.Visible;
            var contText = string.Create(CultureInfo.InvariantCulture, $"Containers: {containersCount}");
            PopoverContainersText.Text = contText;
            AutomationProperties.SetName(PopoverContainersText, contText);
        }
        else
        {
            PopoverContainersRow.Visibility = Visibility.Collapsed;
        }

        var agentsText = string.Create(CultureInfo.InvariantCulture, $"Agents busy: {c.BusyAgents}");
        PopoverAgentsBusyText.Text = agentsText;
        AutomationProperties.SetName(PopoverAgentsBusyText, agentsText);
    }

    private void OnOpenDevBoxClick(object sender, RoutedEventArgs e)
    {
        _runtime.ShowMainWindow("ports");
    }

    private void OnRefreshClick(object sender, RoutedEventArgs e)
    {
        _runtime.RefreshNow();
    }
}
