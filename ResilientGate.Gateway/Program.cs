using ResilientGate.Gateway.Resilience;
using Yarp.ReverseProxy.Forwarder;
using Yarp.ReverseProxy.Transforms;

var builder = WebApplication.CreateBuilder(args);

// Configure YARP Reverse Proxy
builder.Services.AddReverseProxy()
    .LoadFromConfig(builder.Configuration.GetSection("ReverseProxy"))
    .AddTransforms(transforms => transforms.AddRequestTransform(context =>
    {
        ResilienceHandler.Enable(context.ProxyRequest);
        return ValueTask.CompletedTask;
    }));

// YARP creates its own HTTP clients, so resilience has to be added through its client factory.
// A handler registered with AddHttpClient would never be used.
builder.Services.AddSingleton<IForwarderHttpClientFactory, ResilientForwarderHttpClientFactory>();

// Add health checks for active monitoring
builder.Services.AddHealthChecks();

var app = builder.Build();

// Enable static files
app.UseStaticFiles();

// Map reverse proxy
app.MapReverseProxy();

// Health check endpoint
app.MapHealthChecks("/health");

// Simple status endpoint
app.MapGet("/", () => Results.Ok(new 
{ 
    service = "ResilientGate", 
    status = "running",
    timestamp = DateTime.UtcNow,
    features = new[]
    {
        "YARP Reverse Proxy",
        "Polly v8 Resilience Patterns",
        "Active Health Checks",
        "Circuit Breaker",
        "Retry with Exponential Backoff",
        "Concurrency Limiting",
        "Hedging",
        "Custom Response Headers"
    }
}));

app.Run();

// Make the Program class accessible to tests
public partial class Program { }

