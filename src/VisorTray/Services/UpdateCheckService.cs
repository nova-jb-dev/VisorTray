using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Windows.Threading;
using VisorTray.Core.Updates;

namespace VisorTray.Services;

/// <summary>
/// Lightweight background checker against https://github.com/nova-jb-dev/VisorTray
/// (public GitHub Releases API, zero personal data sent, toggleable in Settings).
/// </summary>
internal sealed class UpdateCheckService : IDisposable
{
    private static readonly HttpClient Http = CreateHttpClient();

    private readonly DispatcherTimer _periodicTimer;
    private readonly DispatcherTimer _initialDelayTimer;
    private bool _enabled = true;
    private bool _disposed;
    private int _checkInFlight;
    private DateTimeOffset _lastCheckAttemptUtc = DateTimeOffset.MinValue;

    public static readonly TimeSpan DefaultTrayRecheckInterval = TimeSpan.FromMinutes(15);

    public string CurrentVersion { get; }
    public UpdateAvailability? AvailableUpdate { get; private set; }
    public event EventHandler<UpdateAvailability?>? UpdateStatusChanged;

    public UpdateCheckService()
    {
        CurrentVersion = AppVersionInfo.SemVer;

        _initialDelayTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(12)
        };
        _initialDelayTimer.Tick += (_, _) =>
        {
            _initialDelayTimer.Stop();
            _ = CheckNowAsync();
        };

        _periodicTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromHours(12)
        };
        _periodicTimer.Tick += (_, _) => _ = CheckNowAsync();
    }

    public void Configure(bool enabled)
    {
        _enabled = enabled;
        if (_enabled)
        {
            if (!_periodicTimer.IsEnabled)
            {
                _periodicTimer.Start();
            }

            if (AvailableUpdate is null && !_initialDelayTimer.IsEnabled)
            {
                _initialDelayTimer.Start();
            }
        }
        else
        {
            _initialDelayTimer.Stop();
            _periodicTimer.Stop();
            if (AvailableUpdate is not null)
            {
                AvailableUpdate = null;
                UpdateStatusChanged?.Invoke(this, null);
            }
        }
    }

    public Task CheckIfStaleAsync(TimeSpan? minInterval = null)
    {
        if (_disposed || !_enabled)
        {
            return Task.CompletedTask;
        }

        TimeSpan threshold = minInterval ?? DefaultTrayRecheckInterval;
        if ((DateTimeOffset.UtcNow - _lastCheckAttemptUtc) < threshold)
        {
            return Task.CompletedTask;
        }

        return CheckNowAsync();
    }

    public async Task CheckNowAsync()
    {
        if (_disposed || !_enabled)
        {
            return;
        }

        if (Interlocked.Exchange(ref _checkInFlight, 1) != 0)
        {
            return;
        }

        _lastCheckAttemptUtc = DateTimeOffset.UtcNow;

        try
        {
            using var response = await Http.GetAsync(ReleaseVersionChecker.LatestReleaseApiUrl);
            if (!response.IsSuccessStatusCode)
            {
                // 404 (no public release yet) or offline: stay silent
                return;
            }

            string json = await response.Content.ReadAsStringAsync();
            UpdateAvailability? next = ReleaseVersionChecker.EvaluateGitHubReleaseJson(json, CurrentVersion);

            if (!Equals(AvailableUpdate, next))
            {
                AvailableUpdate = next;
                UpdateStatusChanged?.Invoke(this, next);
            }
        }
        catch
        {
            // Never interrupt user if offline or GitHub is unreachable
        }
        finally
        {
            Interlocked.Exchange(ref _checkInFlight, 0);
        }
    }

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(6) };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("VisorTray", AppVersionInfo.SemVer));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return client;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _initialDelayTimer.Stop();
        _periodicTimer.Stop();
    }
}
