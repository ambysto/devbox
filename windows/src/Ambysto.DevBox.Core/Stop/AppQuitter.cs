using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Ambysto.DevBox.Core.Ports;
using Ambysto.Kit.Processes;

namespace Ambysto.DevBox.Core.Stop;

public sealed class Win32WindowCloseVerifier : IWindowCloseVerifier
{
    private const uint WM_CLOSE = 0x0010;
    private readonly ProcessReader _reader = new();

    public ProcessRecord? ReadProcess(ProcessIdentity identity) => _reader.Read(identity);

    public bool PostCloseMessage(nint hwnd) => PostMessageW(hwnd, WM_CLOSE, nint.Zero, nint.Zero);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessageW(nint hWnd, uint Msg, nint wParam, nint lParam);
}

public sealed class AppQuitter
{
    private readonly IWindowEnumerator _windowEnumerator;
    private readonly IWindowCloseVerifier _verifier;
    private readonly int _currentDevBoxProcessId;
    private readonly string? _windowsDirectory;

    public AppQuitter(
        IWindowEnumerator windowEnumerator,
        IWindowCloseVerifier verifier,
        int currentDevBoxProcessId,
        string? windowsDirectory = null)
    {
        _windowEnumerator = windowEnumerator ?? throw new ArgumentNullException(nameof(windowEnumerator));
        _verifier = verifier ?? throw new ArgumentNullException(nameof(verifier));
        _currentDevBoxProcessId = currentDevBoxProcessId;
        _windowsDirectory = windowsDirectory;
    }

    public QuitResult RequestGracefulQuit(
        ProcessIdentity appRootIdentity,
        string expectedExecutablePath,
        string appDisplayName)
    {
        var live = _verifier.ReadProcess(appRootIdentity);
        if (live is null || !live.IsReadable || live.Identity != appRootIdentity)
        {
            return new QuitResult(
                QuitOutcomeStatus.RefusedIdentityChanged,
                0,
                $"Refused to quit {appDisplayName}: process exited or PID was reused.");
        }

        if (string.IsNullOrWhiteSpace(expectedExecutablePath) ||
            string.IsNullOrWhiteSpace(live.ExecutablePath) ||
            !string.Equals(expectedExecutablePath.Trim(), live.ExecutablePath.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return new QuitResult(
                QuitOutcomeStatus.RefusedExecutablePathChanged,
                0,
                $"Refused to quit {appDisplayName}: executable path did not match.");
        }

        if (ProtectedProcessRules.IsProtectedProcess(live, _currentDevBoxProcessId, _windowsDirectory))
        {
            return new QuitResult(
                QuitOutcomeStatus.RefusedProtectedOrSystemApp,
                0,
                $"Refused to quit {appDisplayName}: protected or system application.");
        }

        var windows = _windowEnumerator.GetVisibleTopLevelWindows();
        var matchingHwnds = new List<nint>();
        foreach (var w in windows)
        {
            if (w.ProcessId == appRootIdentity.ProcessId)
            {
                matchingHwnds.Add(w.Hwnd);
            }
        }

        if (matchingHwnds.Count == 0)
        {
            return new QuitResult(
                QuitOutcomeStatus.RefusedNoVisibleWindows,
                0,
                $"Could not find a visible window for {appDisplayName}.");
        }

        var posted = 0;
        foreach (var hwnd in matchingHwnds)
        {
            if (_verifier.PostCloseMessage(hwnd))
            {
                posted++;
            }
        }

        if (posted == 0)
        {
            return new QuitResult(
                QuitOutcomeStatus.PostMessageFailed,
                0,
                $"Could not send close request to {appDisplayName}.");
        }

        return new QuitResult(
            QuitOutcomeStatus.PostedClose,
            posted,
            $"Requested {appDisplayName} to quit.");
    }
}
