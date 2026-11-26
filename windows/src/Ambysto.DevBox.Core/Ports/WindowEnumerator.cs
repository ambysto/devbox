using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace Ambysto.DevBox.Core.Ports;

public interface IWindowEnumerator
{
    IReadOnlyList<VisibleWindowInfo> GetVisibleTopLevelWindows();
}

public sealed class WindowEnumerator : IWindowEnumerator
{
    private const uint GW_OWNER = 4;
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TOOLWINDOW = 0x00000080;

    public IReadOnlyList<VisibleWindowInfo> GetVisibleTopLevelWindows()
    {
        var list = new List<VisibleWindowInfo>();
        _ = EnumWindows(
            (hwnd, _) =>
            {
                if (!IsWindowVisible(hwnd))
                {
                    return true;
                }

                if (GetWindow(hwnd, GW_OWNER) != nint.Zero)
                {
                    return true;
                }

                var exStyle = GetWindowLongW(hwnd, GWL_EXSTYLE);
                if ((exStyle & WS_EX_TOOLWINDOW) != 0)
                {
                    return true;
                }

                GetWindowThreadProcessId(hwnd, out var pid);
                if (pid > 0)
                {
                    list.Add(new VisibleWindowInfo(hwnd, (int)pid));
                }

                return true;
            },
            nint.Zero);

        return list;
    }

    private delegate bool EnumWindowsProc(nint hWnd, nint lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, nint lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(nint hWnd);

    [DllImport("user32.dll")]
    private static extern nint GetWindow(nint hWnd, uint uCmd);

    [DllImport("user32.dll")]
    private static extern int GetWindowLongW(nint hWnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint hWnd, out uint lpdwProcessId);
}
