using System.Net;
using Polly;
using Polly.CircuitBreaker;
using Polly.Hedging;
using Polly.Retry;
using Polly.Timeout;
using Yarp.ReverseProxy.Forwarder;

namespace ResilientGate.Gateway.Resilience;

/// <summary>
/// Adds the Polly pipelines to the HTTP client that YARP uses for each cluster.
/// Every cluster gets its own circuit breaker and concurrency limiter.
/// </summary>
public sealed class ResilientForwarderHttpClientFactory(
    ILogger<ForwarderHttpClientFactory> logger,
    ILoggerFactory loggerFactory) : ForwarderHttpClientFactory(logger)
{
    protected override HttpMessageHandler WrapHandler(ForwarderHttpClientContext context, HttpMessageHandler handler)
    {
        var protection = BuildProtectionPipeline(context.ClusterId);
        var repeatable = BuildRepeatablePipeline(context.ClusterId, protection);

        return new ResilienceHandler(repeatable, protection) { InnerHandler = base.WrapHandler(context, handler) };
    }

    /// <summary>Applied to every attempt of every request.</summary>
    private ResiliencePipeline<HttpResponseMessage> BuildProtectionPipeline(string clusterId) =>
        new ResiliencePipelineBuilder<HttpResponseMessage> { Name = $"{clusterId}-protection" }
            // Stop sending traffic while the service is failing.
            .AddCircuitBreaker(new CircuitBreakerStrategyOptions<HttpResponseMessage>
            {
                ShouldHandle = new PredicateBuilder<HttpResponseMessage>()
                    .HandleResult(response => response.StatusCode >= HttpStatusCode.InternalServerError)
                    .Handle<HttpRequestException>()
                    .Handle<TimeoutRejectedException>(),
                FailureRatio = 0.5,
                MinimumThroughput = 10,
                SamplingDuration = TimeSpan.FromSeconds(10),
                BreakDuration = TimeSpan.FromSeconds(30)
            })
            .AddConcurrencyLimiter(permitLimit: 100, queueLimit: 50)
            .AddTimeout(TimeSpan.FromSeconds(30))
            .ConfigureTelemetry(loggerFactory)
            .Build();

    /// <summary>
    /// For requests that are safe to send more than once. Each attempt goes through the protection pipeline.
    /// </summary>
    private ResiliencePipeline<HttpResponseMessage> BuildRepeatablePipeline(
        string clusterId, ResiliencePipeline<HttpResponseMessage> protection) =>
        new ResiliencePipelineBuilder<HttpResponseMessage> { Name = $"{clusterId}-repeatable" }
            // Send a second request when the first one takes longer than 250 ms.
            .AddHedging(new HedgingStrategyOptions<HttpResponseMessage>
            {
                ShouldHandle = TransientFailure(),
                MaxHedgedAttempts = 1,
                Delay = TimeSpan.FromMilliseconds(250)
            })
            .AddRetry(new RetryStrategyOptions<HttpResponseMessage>
            {
                ShouldHandle = TransientFailure(),
                MaxRetryAttempts = 3,
                BackoffType = DelayBackoffType.Exponential,
                Delay = TimeSpan.FromMilliseconds(500),
                UseJitter = true
            })
            .AddPipeline(protection)
            .ConfigureTelemetry(loggerFactory)
            .Build();

    private static PredicateBuilder<HttpResponseMessage> TransientFailure() =>
        new PredicateBuilder<HttpResponseMessage>()
            .HandleResult(response =>
                response.StatusCode is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests
                    or >= HttpStatusCode.InternalServerError)
            .Handle<HttpRequestException>();
}
