extern alias Gateway;
extern alias FlakyService;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using System.Net;
using System.Net.Http.Json;
using Xunit;

namespace ResilientGate.Tests;

// Reference the Program classes using extern aliases
public class GatewayIntegrationTests : IClassFixture<WebApplicationFactory<Gateway::Program>>
{
    private readonly WebApplicationFactory<Gateway::Program> _gatewayFactory;

    public GatewayIntegrationTests(WebApplicationFactory<Gateway::Program> gatewayFactory)
    {
        _gatewayFactory = gatewayFactory;
    }

    [Fact]
    public async Task Gateway_StatusEndpoint_ReturnsOk()
    {
        // Arrange
        var client = _gatewayFactory.CreateClient();

        // Act
        var response = await client.GetAsync("/");

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        
        var content = await response.Content.ReadAsStringAsync();
        Assert.Contains("ResilientGate", content);
        Assert.Contains("running", content);
    }

    [Fact]
    public async Task Gateway_HealthCheck_ReturnsHealthy()
    {
        // Arrange
        var client = _gatewayFactory.CreateClient();

        // Act
        var response = await client.GetAsync("/health");

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Gateway_StatusEndpoint_ShowsFeatures()
    {
        // Arrange
        var client = _gatewayFactory.CreateClient();

        // Act
        var response = await client.GetAsync("/");

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        
        var content = await response.Content.ReadAsStringAsync();
        Assert.Contains("YARP Reverse Proxy", content);
        Assert.Contains("Polly v8 Resilience Patterns", content);
        Assert.Contains("Circuit Breaker", content);
        Assert.Contains("Hedging", content);
    }
}

public class FlakyServiceIntegrationTests : IClassFixture<WebApplicationFactory<FlakyService::Program>>
{
    private readonly WebApplicationFactory<FlakyService::Program> _serviceFactory;

    public FlakyServiceIntegrationTests(WebApplicationFactory<FlakyService::Program> serviceFactory)
    {
        _serviceFactory = serviceFactory;
    }

    [Fact]
    public async Task FlakyService_HealthCheck_ReturnsHealthy()
    {
        // Arrange
        var client = _serviceFactory.CreateClient();

        // Act
        var response = await client.GetAsync("/health");

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task FlakyService_ReliableEndpoint_AlwaysSucceeds()
    {
        // Arrange
        var client = _serviceFactory.CreateClient();

        // Act
        var response = await client.GetAsync("/api/reliable");

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        
        var content = await response.Content.ReadAsStringAsync();
        Assert.Contains("Success", content);
    }

    [Fact]
    public async Task FlakyService_FlakyEndpoint_DefaultMode_Succeeds()
    {
        // Arrange
        var client = _serviceFactory.CreateClient();

        // Act
        var response = await client.GetAsync("/api/flaky");

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task FlakyService_DataEndpoint_Exists()
    {
        // Arrange
        var client = _serviceFactory.CreateClient();

        // Act
        var response = await client.GetAsync("/data");

        // Assert
        // The endpoint should return either 200 or 500 (due to random behavior)
        Assert.True(
            response.StatusCode == HttpStatusCode.OK || 
            response.StatusCode == HttpStatusCode.InternalServerError,
            $"Expected 200 or 500 status code, but got {response.StatusCode}"
        );
    }

    [Fact]
    public async Task FlakyService_DataEndpoint_FailsRandomly()
    {
        var client = _serviceFactory.CreateClient();

        var responses = await Task.WhenAll(Enumerable.Range(0, 50).Select(_ => client.GetAsync("/data")));

        // About 15 of 50 calls fail, so getting none or only errors is practically impossible.
        Assert.Contains(responses, r => r.StatusCode == HttpStatusCode.InternalServerError);
        Assert.Contains(responses, r => r.StatusCode == HttpStatusCode.OK);
    }
}
