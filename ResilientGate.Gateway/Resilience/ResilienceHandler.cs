using System.Net;
using Polly;
using Polly.CircuitBreaker;
using Polly.RateLimiting;
using Polly.Timeout;

namespace ResilientGate.Gateway.Resilience;

/// <summary>
/// Sends proxied requests through a resilience pipeline.
/// </summary>
public sealed class ResilienceHandler(
    ResiliencePipeline<HttpResponseMessage> repeatable,
    ResiliencePipeline<HttpResponseMessage> protection) : DelegatingHandler
{
    private static readonly HttpRequestOptionsKey<bool> Enabled = new("ResilientGate.Resilience");

    /// <summary>
    /// Marks a proxied request. YARP's health probes use the same client and are not marked:
    /// they must report what the service really does.
    /// </summary>
    public static void Enable(HttpRequestMessage request) => request.Options.Set(Enabled, true);

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (!request.Options.TryGetValue(Enabled, out _))
        {
            return await base.SendAsync(request, cancellationToken);
        }

        try
        {
            return CanBeRepeated(request)
                ? await repeatable.ExecuteAsync(
                    async token => await base.SendAsync(Clone(request), token), cancellationToken)
                : await protection.ExecuteAsync(
                    async token => await base.SendAsync(request, token), cancellationToken);
        }
        catch (Exception ex) when (ex is BrokenCircuitException or RateLimiterRejectedException)
        {
            return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { RequestMessage = request };
        }
        catch (TimeoutRejectedException)
        {
            return new HttpResponseMessage(HttpStatusCode.GatewayTimeout) { RequestMessage = request };
        }
    }

    private static bool CanBeRepeated(HttpRequestMessage request) =>
        (request.Method == HttpMethod.Get || request.Method == HttpMethod.Head)
        && request.Content is null
        && request.Headers.Upgrade.Count == 0;

    /// <summary>An HttpRequestMessage can only be sent once, so every attempt needs its own copy.</summary>
    private static HttpRequestMessage Clone(HttpRequestMessage request)
    {
        var clone = new HttpRequestMessage(request.Method, request.RequestUri)
        {
            Version = request.Version,
            VersionPolicy = request.VersionPolicy
        };

        foreach (var (name, values) in request.Headers.NonValidated)
        {
            clone.Headers.TryAddWithoutValidation(name, values);
        }

        return clone;
    }
}
