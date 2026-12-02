using Multitool.Core;

namespace Multitool.Engine;

public sealed record HealthResult(bool Healthy, string Message);

/// <summary>Judges a newly started version using the catalog's health policy.</summary>
public interface IHealthChecker
{
    Task<HealthResult> CheckAsync(HealthPolicy policy, InstalledRecord started, CancellationToken cancellationToken);
}

public sealed class HealthChecker(HttpClient http, IProcessController processes) : IHealthChecker
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(500);

    public async Task<HealthResult> CheckAsync(HealthPolicy policy, InstalledRecord started, CancellationToken cancellationToken)
    {
        var timeout = TimeSpan.FromSeconds(policy.TimeoutSeconds);
        switch (policy.Mode)
        {
            case HealthMode.Process:
                // A version that crashes on start usually does so within a few seconds.
                await Task.Delay(timeout, cancellationToken).ConfigureAwait(false);
                return processes.IsRunning(started)
                    ? new HealthResult(true, "Still running.")
                    : new HealthResult(false, $"{started.Name} exited within {policy.TimeoutSeconds} seconds of starting.");

            case HealthMode.Http:
                var deadline = DateTime.UtcNow + timeout;
                while (DateTime.UtcNow < deadline)
                {
                    try
                    {
                        using var request = new CancellationTokenSource(PollInterval * 4);
                        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, request.Token);
                        using var response = await http.GetAsync(policy.Url, linked.Token).ConfigureAwait(false);
                        if (response.IsSuccessStatusCode)
                            return new HealthResult(true, "Health endpoint answered.");
                    }
                    catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException && !cancellationToken.IsCancellationRequested)
                    {
                    }

                    await Task.Delay(PollInterval, cancellationToken).ConfigureAwait(false);
                }

                return new HealthResult(false, $"{started.Name} did not answer its health endpoint within {policy.TimeoutSeconds} seconds.");

            default:
                return new HealthResult(true, "No health check.");
        }
    }
}
