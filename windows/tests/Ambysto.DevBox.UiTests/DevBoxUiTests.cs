using System;
using System.IO;
using System.Text.Json;
using Ambysto.DevBox.UiTests.Support;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Ambysto.DevBox.UiTests;

[TestClass]
[DoNotParallelize]
public sealed class DevBoxUiTests
{
    private static readonly TimeSpan WinTimeout = TimeSpan.FromSeconds(25);
    private static readonly TimeSpan ElemTimeout = TimeSpan.FromSeconds(15);

    [TestMethod]
    [TestCategory("Console")]
    public void HeadlessPortsContainersSnapshotAndSuiteGlanceWriteValidJsonAndExitZero()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"devbox-ui-headless-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        var portsPath = Path.Combine(tempRoot, "ports.json");
        var containersPath = Path.Combine(tempRoot, "containers.json");
        var snapshotPath = Path.Combine(tempRoot, "snapshot.json");
        var suiteDir = Path.Combine(tempRoot, "suite");
        Directory.CreateDirectory(suiteDir);

        try
        {
            using var session = AppSession.Start(
                "--ports-json",
                portsPath,
                "--containers-json",
                containersPath,
                "--snapshot-json",
                snapshotPath,
                "--suite-folder",
                suiteDir);
            Assert.IsTrue(session.Process.WaitForExit(20_000), "Headless DevBox did not exit within 20s.");
            Assert.AreEqual(0, session.Process.ExitCode);

            Assert.IsTrue(File.Exists(portsPath), "Expected ports.json to be written.");
            Assert.IsTrue(File.Exists(containersPath), "Expected containers.json to be written.");
            // The readout is a Pro feature of the private module: a build without it writes no snapshot.json.
            var hasModule = HasProModule();
            AppSession.AssertModuleMatchesTree(hasModule);
            if (hasModule)
            {
                Assert.IsTrue(File.Exists(snapshotPath), "Expected snapshot.json to be written.");
            }
            else
            {
                Assert.IsFalse(File.Exists(snapshotPath), "The public build must not write snapshot.json.");
            }

            var glancePath = Path.Combine(suiteDir, "glances", "devbox.json");
            Assert.IsTrue(File.Exists(glancePath), "Expected glances\\devbox.json to be written.");

            using var doc = JsonDocument.Parse(File.ReadAllText(glancePath));
            Assert.AreEqual("devbox", doc.RootElement.GetProperty("appId").GetString());
            Assert.IsTrue(doc.RootElement.GetProperty("metrics").GetArrayLength() >= 3);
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
    [TestCategory("Console")]
    public void MainWindowAndPopoverShowPortsNavigateBetweenViewsAndFilterUnusedPort()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"devbox-ui-main-{Guid.NewGuid():N}");
        var suiteDir = Path.Combine(tempRoot, "suite");
        Directory.CreateDirectory(suiteDir);

        try
        {
            using var session = AppSession.Start("--open", "ports", "--suite-folder", suiteDir);
            var mainWin = session.MainWindow(WinTimeout);

            var portsTitle = AppSession.Find(mainWin, "PortsTitleText", ElemTimeout);
            Assert.IsFalse(portsTitle.Current.IsOffscreen);

            // Search for an unused port (65431) and verify "Nothing is listening on port 65431."
            var searchBox = AppSession.Find(mainWin, "PortsSearchTextBox", ElemTimeout);
            AppSession.SetValue(searchBox, "65431");

            var emptyMsg = AppSession.Find(mainWin, "PortsEmptyMessageText", ElemTimeout);
            Assert.IsTrue(
                AppSession.WaitUntil(() => emptyMsg.Current.Name.Contains("Nothing is listening on port 65431.", StringComparison.Ordinal), ElemTimeout),
                $"Expected empty port message, got '{emptyMsg.Current.Name}'.");

            // Open Tray Popover from sidebar
            AppSession.Click(AppSession.Find(mainWin, "TogglePopoverButton", ElemTimeout));
            var popoverWin = session.PopoverWindow(WinTimeout);
            var popServers = AppSession.Find(popoverWin, "PopoverServersText", ElemTimeout);
            Assert.IsTrue(popServers.Current.Name.StartsWith("Servers:", StringComparison.Ordinal));

            // Navigate to Containers and AI Agents
            AppSession.Click(AppSession.Find(mainWin, "ContainersNavButton", ElemTimeout));
            var containersTitle = AppSession.Find(mainWin, "ContainersTitleText", ElemTimeout);
            Assert.IsFalse(containersTitle.Current.IsOffscreen);

            AppSession.Click(AppSession.Find(mainWin, "AgentsNavButton", ElemTimeout));
            var agentsTitle = AppSession.Find(mainWin, "AgentsTitleText", ElemTimeout);
            Assert.IsFalse(agentsTitle.Current.IsOffscreen);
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
    [TestCategory("ProDebug")]
    public void DebugProHistoryDirAndUpdateQaUnlockHistoryExportAndUpdateCheck()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"devbox-ui-pro-{Guid.NewGuid():N}");
        var historyDir = Path.Combine(tempRoot, "History");
        var suiteDir = Path.Combine(tempRoot, "Suite");
        Directory.CreateDirectory(historyDir);
        Directory.CreateDirectory(suiteDir);

        try
        {
            using var session = AppSession.Start(
                "--pro",
                "--history-dir",
                historyDir,
                "--update-qa",
                "available:0.2.0",
                "--open",
                "history",
                "--suite-folder",
                suiteDir);

            var mainWin = session.MainWindow(WinTimeout);

            // Alerts, history and export are Pro features of the private module. With it: history recorded, export works,
            // the alerts switch is on. Without it (the public build) every one of them stays locked, even for a verified key.
            var hasModule = HasProModule();
            AppSession.AssertModuleMatchesTree(hasModule);
            if (hasModule)
            {
                // 1. Verify Pro recorded a daily JSONL file in --history-dir and rendered HistoryEntryRow
                Assert.IsTrue(
                    AppSession.WaitUntil(() => Directory.GetFiles(historyDir, "*.jsonl").Length >= 1, ElemTimeout),
                    "Expected Debug --pro with --history-dir to write a daily JSONL snapshot.");

                // 2. Click Export Markdown & Export JSON
                AppSession.Click(AppSession.Find(mainWin, "ExportMarkdownButton", ElemTimeout));
                var exportStatus = AppSession.Find(mainWin, "ExportStatusText", ElemTimeout);
                Assert.IsTrue(
                    AppSession.WaitUntil(() => exportStatus.Current.Name.Contains("devbox-snapshot.md", StringComparison.OrdinalIgnoreCase), ElemTimeout),
                    $"Expected ExportStatusText to report devbox-snapshot.md, got '{exportStatus.Current.Name}'.");
            }
            else
            {
                var gate = AppSession.Find(mainWin, "HistoryProGateText", ElemTimeout);
                Assert.IsTrue(
                    AppSession.WaitUntil(() => gate.Current.Name.Contains("not part of this build", StringComparison.Ordinal), ElemTimeout),
                    $"Expected the history to say it is not part of this build, got '{gate.Current.Name}'.");
                Assert.IsFalse(AppSession.Find(mainWin, "ExportMarkdownButton", ElemTimeout).Current.IsEnabled, "ExportMarkdownButton must stay locked without the Pro module.");
                Assert.IsFalse(AppSession.Find(mainWin, "ExportJsonButton", ElemTimeout).Current.IsEnabled, "ExportJsonButton must stay locked without the Pro module.");
                Assert.AreEqual(0, Directory.GetFiles(historyDir, "*.jsonl").Length, "The public build must not record a history.");
            }

            AppSession.Click(AppSession.Find(mainWin, "SettingsNavButton", ElemTimeout));
            var alertsToggle = AppSession.Find(mainWin, "BackgroundAlertsToggle", ElemTimeout);
            if (!hasModule)
            {
                Assert.IsTrue(alertsToggle.TryGetCurrentPattern(System.Windows.Automation.TogglePattern.Pattern, out var toggleObject), "BackgroundAlertsToggle must expose the Toggle pattern.");
                Assert.AreNotEqual(
                    System.Windows.Automation.ToggleState.On,
                    ((System.Windows.Automation.TogglePattern)toggleObject).Current.ToggleState,
                    "The alerts switch must not look ticked without the Pro module.");
            }

            Assert.AreEqual(hasModule, alertsToggle.Current.IsEnabled, hasModule
                ? "Expected BackgroundAlertsToggle to be enabled in a Pro build with the module."
                : "Expected BackgroundAlertsToggle to stay locked without the Pro module, even for a verified key.");

            // 3. Navigate to About, verify Pro Edition, and run Update Check
            AppSession.Click(AppSession.Find(mainWin, "AboutNavButton", ElemTimeout));
            var editionText = AppSession.Find(mainWin, "EditionStatusText", ElemTimeout);
            Assert.AreEqual("Pro Edition", editionText.Current.Name);

            AppSession.Click(AppSession.Find(mainWin, "CheckForUpdatesButton", ElemTimeout));
            var updateStatus = AppSession.Find(mainWin, "UpdateStatusText", ElemTimeout);
            Assert.IsTrue(
                AppSession.WaitUntil(() => updateStatus.Current.Name.Contains("0.2.0", StringComparison.Ordinal), ElemTimeout),
                $"Expected UpdateStatusText to report 0.2.0, got '{updateStatus.Current.Name}'.");
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    // The Pro module's assembly sits beside the app only in a build that has the module.
    private static bool HasProModule() =>
        File.Exists(Path.Combine(Path.GetDirectoryName(AppSession.AppPath())!, "Ambysto.DevBox.Pro.dll"));
}
