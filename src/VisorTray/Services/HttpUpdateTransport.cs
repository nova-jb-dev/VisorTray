using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using VisorTray.Core.Updates;

namespace VisorTray.Services;

/// <summary>
/// HTTPS transport for signed VisorTray updates.
/// Sends ONLY "VisorTray" as the User-Agent (no OS, version, or PC info), enforces HTTPS
/// (including redirects), caps manifest downloads at 64 KB, and reports installer progress.
/// </summary>
internal sealed class HttpUpdateTransport : IUpdateTransport
{
    private static readonly HttpClient ManifestHttp = CreateClient(TimeSpan.FromSeconds(10));
    private static readonly HttpClient DownloadHttp = CreateClient(TimeSpan.FromMinutes(4));

    public async Task<ManifestFetchResult> FetchSignedManifestAsync(
        string manifestUrl,
        int maxBytes,
        CancellationToken cancellationToken = default)
    {
        try
        {
            using var response = await ManifestHttp.GetAsync(
                manifestUrl,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken);

            if (response.RequestMessage?.RequestUri is Uri finalUri &&
                !IsAllowedScheme(finalUri))
            {
                return new ManifestFetchResult(ManifestFetchStatus.InsecureRedirect);
            }

            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return new ManifestFetchResult(ManifestFetchStatus.NotFound, HttpStatusCode: 404);
            }

            if (!response.IsSuccessStatusCode)
            {
                return new ManifestFetchResult(ManifestFetchStatus.ServerError, HttpStatusCode: (int)response.StatusCode);
            }

            if (response.Content.Headers.ContentLength is long declaredLength && declaredLength > maxBytes)
            {
                return new ManifestFetchResult(ManifestFetchStatus.TooLarge);
            }

            await using Stream stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var ms = new MemoryStream();
            byte[] buffer = new byte[4096];
            int total = 0;

            while (true)
            {
                int read = await stream.ReadAsync(buffer, cancellationToken);
                if (read == 0)
                {
                    break;
                }

                total += read;
                if (total > maxBytes)
                {
                    return new ManifestFetchResult(ManifestFetchStatus.TooLarge);
                }

                ms.Write(buffer, 0, read);
            }

            return new ManifestFetchResult(ManifestFetchStatus.Ok, Bytes: ms.ToArray(), HttpStatusCode: (int)response.StatusCode);
        }
        catch (HttpRequestException)
        {
            return new ManifestFetchResult(ManifestFetchStatus.NoInternet);
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new ManifestFetchResult(ManifestFetchStatus.NoInternet);
        }
        catch
        {
            return new ManifestFetchResult(ManifestFetchStatus.ServerError);
        }
    }

    public async Task<InstallerDownloadResult> DownloadInstallerAsync(
        Uri downloadUrl,
        string destinationPath,
        IProgress<int>? progressPercent,
        CancellationToken cancellationToken = default)
    {
        if (!IsAllowedScheme(downloadUrl))
        {
            return new InstallerDownloadResult(false, "The update address is not HTTPS and was refused.");
        }

        try
        {
            using var response = await DownloadHttp.GetAsync(
                downloadUrl,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken);

            if (response.RequestMessage?.RequestUri is Uri finalUri &&
                !IsAllowedScheme(finalUri))
            {
                return new InstallerDownloadResult(false, "The download redirected to an insecure address and was refused.");
            }

            if (!response.IsSuccessStatusCode)
            {
                return new InstallerDownloadResult(false, $"Could not download the update (HTTP {(int)response.StatusCode}).");
            }

            long? expectedLength = response.Content.Headers.ContentLength;
            await using Stream networkStream = await response.Content.ReadAsStreamAsync(cancellationToken);

            if (File.Exists(destinationPath))
            {
                File.Delete(destinationPath);
            }

            long downloaded = 0;
            byte[] buffer = new byte[64 * 1024];

            await using (var fs = new FileStream(destinationPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                while (true)
                {
                    int read = await networkStream.ReadAsync(buffer, cancellationToken);
                    if (read == 0)
                    {
                        break;
                    }

                    await fs.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                    downloaded += read;

                    if (expectedLength is > 0)
                    {
                        int pct = (int)Math.Clamp((downloaded * 100L) / expectedLength.Value, 0, 99);
                        progressPercent?.Report(pct);
                    }
                }

                await fs.FlushAsync(cancellationToken);
            }

            if (expectedLength is > 0 && downloaded != expectedLength.Value)
            {
                TryDeleteQuietly(destinationPath);
                return new InstallerDownloadResult(false, "The download stopped part way. Please try again.");
            }

            progressPercent?.Report(100);
            return new InstallerDownloadResult(true);
        }
        catch (HttpRequestException)
        {
            TryDeleteQuietly(destinationPath);
            return new InstallerDownloadResult(false, "No internet connection. The download did not complete.");
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            TryDeleteQuietly(destinationPath);
            return new InstallerDownloadResult(false, "The download timed out. Please try again.");
        }
        catch (Exception ex)
        {
            CrashLogger.Log("Updates.Download", ex);
            TryDeleteQuietly(destinationPath);
            return new InstallerDownloadResult(false, "The download did not complete. Please try again.");
        }
    }

    private static bool IsAllowedScheme(Uri uri)
    {
        if (string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return UpdateBuildConfig.IsTestOverrideBuild &&
               string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
               uri.IsLoopback;
    }

    private static HttpClient CreateClient(TimeSpan timeout)
    {
        var client = new HttpClient { Timeout = timeout };
        // Send ONLY the app's name as User-Agent — never send version, OS, or PC info.
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", UpdateBuildConfig.UserAgentName);
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("*/*"));
        return client;
    }

    private static void TryDeleteQuietly(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // ignore
        }
    }
}
