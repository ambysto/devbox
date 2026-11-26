using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Automation;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Ambysto.DevBox.UiTests.Support;

internal sealed class AppSession : IDisposable
{
    public const string MainWindowTitle = "Ambysto DevBox";
    public const string PopoverWindowTitle = "Ambysto DevBox Popover";

    private AppSession(Process process)
    {
        Process = process;
    }

    public Process Process { get; }

    public static string AppPath()
    {
        var baseDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var configDir = Path.GetDirectoryName(baseDir)!;
        var configuration = Path.GetFileName(configDir);
        var binDir = Path.GetDirectoryName(configDir)!;
        var projDir = Path.GetDirectoryName(binDir)!;
        var testsDir = Path.GetDirectoryName(projDir)!;
        var windowsDir = Path.GetDirectoryName(testsDir)!;
        return Path.Combine(windowsDir, "src", "Ambysto.DevBox.App", "bin", configuration, "net10.0-windows10.0.26100.0", "win-x64", "AmbystoDevBox.exe");
    }

    // Where the private module folder exists in the tree, the built app must carry the module too (a lost project reference would
    // otherwise pass on the no-module branch); DEVBOX_PRO_OFF=1 is the public variant built from the private tree on purpose.
    public static void AssertModuleMatchesTree(bool hasModule)
    {
        DirectoryInfo? dir = new(Path.GetDirectoryName(AppPath())!);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Ambysto.DevBox.slnx")))
        {
            dir = dir.Parent;
        }

        if (dir is null)
        {
            Assert.Fail("Ambysto.DevBox.slnx not found above " + Path.GetDirectoryName(AppPath()));
        }

        if (string.Equals(Environment.GetEnvironmentVariable("DEVBOX_PRO_OFF"), "1", StringComparison.Ordinal))
        {
            // The public variant built from the private tree on purpose: it must carry no module DLL.
            Assert.IsFalse(hasModule, "DEVBOX_PRO_OFF=1 builds the public variant, so the app must not carry Ambysto.DevBox.Pro.dll.");
            return;
        }

        bool folderExists = File.Exists(Path.Combine(dir.FullName, "pro", "Ambysto.DevBox.Pro", "Ambysto.DevBox.Pro.csproj"));
        Assert.AreEqual(folderExists, hasModule, "The module folder and the module DLL next to the app must agree.");
    }

    public static AppSession Start(params string[] arguments)
    {
        var path = AppPath();
        Assert.IsTrue(File.Exists(path), "Built app not found at " + path);
        var info = new ProcessStartInfo(path) { UseShellExecute = false };
        foreach (var arg in arguments)
        {
            info.ArgumentList.Add(arg);
        }

        var proc = Process.Start(info) ?? throw new InvalidOperationException("Failed to start AmbystoDevBox.exe");
        return new AppSession(proc);
    }

    public AutomationElement FindWindowByTitle(string title, TimeSpan timeout)
    {
        var window = WaitFor(() => AutomationElement.RootElement.FindFirst(
            TreeScope.Children,
            new AndCondition(
                new PropertyCondition(AutomationElement.ProcessIdProperty, Process.Id),
                new PropertyCondition(AutomationElement.NameProperty, title))),
            timeout);
        Assert.IsNotNull(window, $"No window titled '{title}' within {timeout.TotalSeconds:F0}s (HasExited={Process.HasExited})");
        return window;
    }

    public AutomationElement MainWindow(TimeSpan timeout) => FindWindowByTitle(MainWindowTitle, timeout);
    public AutomationElement PopoverWindow(TimeSpan timeout) => FindWindowByTitle(PopoverWindowTitle, timeout);

    public static AutomationElement Find(AutomationElement scope, string automationId, TimeSpan timeout)
    {
        var element = WaitFor(() => scope.FindFirst(
            TreeScope.Descendants,
            new PropertyCondition(AutomationElement.AutomationIdProperty, automationId)),
            timeout);
        Assert.IsNotNull(element, $"No element with AutomationId '{automationId}' within {timeout.TotalSeconds:F0}s");
        return element;
    }

    public static AutomationElement[] FindAll(AutomationElement scope, string automationId) =>
        scope.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, automationId))
            .Cast<AutomationElement>()
            .ToArray();

    public static void Click(AutomationElement element)
    {
        if (element.TryGetCurrentPattern(InvokePattern.Pattern, out var invoke))
        {
            ((InvokePattern)invoke).Invoke();
            return;
        }

        if (element.TryGetCurrentPattern(SelectionItemPattern.Pattern, out var select))
        {
            ((SelectionItemPattern)select).Select();
            return;
        }

        if (element.TryGetCurrentPattern(TogglePattern.Pattern, out var toggle))
        {
            ((TogglePattern)toggle).Toggle();
            return;
        }

        Assert.Fail($"Element '{element.Current.AutomationId}' does not support Invoke, SelectionItem, or Toggle pattern.");
    }

    public static void SetValue(AutomationElement element, string value)
    {
        if (element.TryGetCurrentPattern(ValuePattern.Pattern, out var val))
        {
            ((ValuePattern)val).SetValue(value);
            return;
        }

        Assert.Fail($"Element '{element.Current.AutomationId}' does not support ValuePattern.");
    }

    public static AutomationElement? WaitFor(Func<AutomationElement?> find, TimeSpan timeout)
    {
        var sw = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                if (find() is { } found)
                {
                    return found;
                }
            }
            catch (ElementNotAvailableException)
            {
            }

            if (sw.Elapsed >= timeout)
            {
                return null;
            }

            Thread.Sleep(100);
        }
    }

    public static bool WaitUntil(Func<bool> condition, TimeSpan timeout)
    {
        var sw = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                if (condition())
                {
                    return true;
                }
            }
            catch (ElementNotAvailableException)
            {
            }

            if (sw.Elapsed >= timeout)
            {
                return false;
            }

            Thread.Sleep(100);
        }
    }

    public void Dispose()
    {
        try
        {
            if (!Process.HasExited)
            {
                Process.CloseMainWindow();
                if (!Process.WaitForExit(5000))
                {
                    Process.Kill(entireProcessTree: true);
                    Process.WaitForExit(3000);
                }
            }
        }
        catch (InvalidOperationException)
        {
        }
        finally
        {
            Process.Dispose();
        }
    }
}
