using System;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Ambysto.DevBox.Core.Licensing;

public enum UpdateState
{
    Current,
    Available,
    Failed
}

public sealed record UpdateResult(UpdateState State, Version? Version, Uri? DownloadPage);

public sealed class UpdateChecker : IDisposable
{
    public static Uri FeedUri { get; } = new("https://devbox.ambysto.com/windows/latest.json");
    public const int MaxManifestBytes = 16384;
    public static TimeSpan RequestTimeout { get; } = TimeSpan.FromSeconds(10);

    private readonly HttpClient _httpClient;

    public UpdateChecker()
        : this(new HttpClientHandler { AllowAutoRedirect = false })
    {
    }

    public UpdateChecker(HttpMessageHandler handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        _httpClient = new HttpClient(handler, disposeHandler: true)
        {
            Timeout = RequestTimeout,
            MaxResponseContentBufferSize = MaxManifestBytes + 1024
        };
    }

    public async Task<UpdateResult> CheckAsync(Version installedVersion, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(installedVersion);

        try
        {
            using var response = await _httpClient.GetAsync(
                FeedUri,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken).ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                return new UpdateResult(UpdateState.Failed, null, null);
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using var ms = new MemoryStream();
            var buffer = new byte[4096];
            while (true)
            {
                var read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                if (read <= 0)
                {
                    break;
                }

                ms.Write(buffer, 0, read);
                if (ms.Length > MaxManifestBytes)
                {
                    return new UpdateResult(UpdateState.Failed, null, null);
                }
            }

            var json = Encoding.UTF8.GetString(ms.ToArray());
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return new UpdateResult(UpdateState.Failed, null, null);
            }

            var versionText = root.TryGetProperty("version", out var vProp) ? vProp.GetString() : null;
            var urlText = root.TryGetProperty("url", out var uProp)
                ? uProp.GetString()
                : root.TryGetProperty("downloadUrl", out var dProp)
                    ? dProp.GetString()
                    : null;

            if (string.IsNullOrWhiteSpace(versionText) ||
                !Version.TryParse(versionText.Trim().TrimStart('v', 'V'), out var latestVersion))
            {
                return new UpdateResult(UpdateState.Failed, null, null);
            }

            Uri? downloadUri = null;
            if (!string.IsNullOrWhiteSpace(urlText))
            {
                if (!Uri.TryCreate(urlText.Trim(), UriKind.Absolute, out downloadUri) ||
                    !IsTrustedAmbystoHttpsUri(downloadUri))
                {
                    return new UpdateResult(UpdateState.Failed, null, null);
                }
            }

            if (latestVersion > installedVersion)
            {
                return new UpdateResult(
                    UpdateState.Available,
                    latestVersion,
                    downloadUri ?? new Uri("https://devbox.ambysto.com"));
            }

            return new UpdateResult(UpdateState.Current, latestVersion, downloadUri);
        }
        catch
        {
            return new UpdateResult(UpdateState.Failed, null, null);
        }
    }

    public void Dispose()
    {
        _httpClient.Dispose();
    }

    private static bool IsTrustedAmbystoHttpsUri(Uri uri)
    {
        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var host = uri.Host;
        return string.Equals(host, "ambysto.com", StringComparison.OrdinalIgnoreCase) ||
               host.EndsWith(".ambysto.com", StringComparison.OrdinalIgnoreCase);
    }
}
