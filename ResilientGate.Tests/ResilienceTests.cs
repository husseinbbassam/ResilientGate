extern alias Gateway;

using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;

namespace ResilientGate.Tests;

/// <summary>
/// Sends requests through the gateway to a real backend and counts what reaches it.
/// </summary>
public class ResilienceTests
{
    [Fact]
    public async Task Get_IsRetried_UntilTheBackendRecovers()
    {
        await using var gateway = await TestGateway.StartAsync(hit => hit < 3 ? 500 : 200);

        var response = await gateway.Client.GetAsync("/api/orders?id=7");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(gateway.Hits >= 3, $"backend hits: {gateway.Hits}");
        Assert.Equal("ResilientGate", Assert.Single(response.Headers.GetValues("X-Resilience-Handled-By")));
        Assert.Equal("/api/orders?id=7", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Post_IsForwardedWithItsBody_AndNeverRepeated()
    {
        await using var gateway = await TestGateway.StartAsync(_ => 500);

        var response = await gateway.Client.PostAsJsonAsync("/api/orders", new { id = 7 });

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal("""{"id":7}""", gateway.LastBody);
        await Task.Delay(1000); // longer than the hedging delay and the first retry delay
        Assert.Equal(1, gateway.Hits);
    }

    [Fact]
    public async Task SlowGet_IsHedged()
    {
        await using var gateway = await TestGateway.StartAsync(_ => 200, slowHit: 1);

        var watch = Stopwatch.StartNew();
        var response = await gateway.Client.GetAsync("/api/orders");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(watch.Elapsed < TestGateway.SlowResponse, $"took {watch.Elapsed}");
        Assert.Equal(2, gateway.Hits);
    }

    [Fact]
    public async Task RepeatedFailures_OpenTheCircuit_AndStopTraffic()
    {
        await using var gateway = await TestGateway.StartAsync(_ => 500);

        for (var i = 0; i < 10; i++)
        {
            await gateway.Client.PostAsync("/api/orders", null);
        }

        var response = await gateway.Client.GetAsync("/api/orders");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(10, gateway.Hits);
    }

    private sealed class TestGateway : IAsyncDisposable
    {
        public static readonly TimeSpan SlowResponse = TimeSpan.FromSeconds(10);

        private readonly WebApplication _backend;
        private WebApplicationFactory<Gateway::Program> _factory = null!;
        private int _hits;

        private TestGateway(Func<int, int> statusForHit, int? slowHit)
        {
            var builder = WebApplication.CreateSlimBuilder();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            _backend = builder.Build();
            _backend.MapGet("/health", () => "ok");
            _backend.Map("/api/{**path}", async (HttpContext context) =>
            {
                var hit = Interlocked.Increment(ref _hits);
                LastBody = await new StreamReader(context.Request.Body).ReadToEndAsync();
                if (hit == slowHit)
                {
                    await Task.Delay(SlowResponse, context.RequestAborted);
                }

                context.Response.StatusCode = statusForHit(hit);
                await context.Response.WriteAsync(context.Request.Path + context.Request.QueryString);
            });
        }

        public HttpClient Client { get; private set; } = null!;
        public int Hits => Volatile.Read(ref _hits);
        public string? LastBody { get; private set; }

        public static async Task<TestGateway> StartAsync(Func<int, int> statusForHit, int? slowHit = null)
        {
            var gateway = new TestGateway(statusForHit, slowHit);
            await gateway._backend.StartAsync();
            gateway._factory = new WebApplicationFactory<Gateway::Program>().WithWebHostBuilder(host => host.UseSetting(
                "ReverseProxy:Clusters:flaky-cluster:Destinations:destination1:Address", gateway._backend.Urls.First()));
            gateway.Client = gateway._factory.CreateClient();
            return gateway;
        }

        public async ValueTask DisposeAsync()
        {
            await _factory.DisposeAsync();
            await _backend.DisposeAsync();
        }
    }
}
