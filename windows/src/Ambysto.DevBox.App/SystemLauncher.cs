using System;
using System.Threading.Tasks;
using WinLauncher = global::Windows.System.Launcher;

namespace Ambysto.DevBox.App;

public static class SystemLauncher
{
    public static bool SuppressExternalLaunch { get; set; }

    public static async Task<bool> LaunchHttpsAsync(Uri uri)
    {
        if (uri is null || !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (SuppressExternalLaunch)
        {
            return true;
        }

        return await WinLauncher.LaunchUriAsync(uri);
    }
}
