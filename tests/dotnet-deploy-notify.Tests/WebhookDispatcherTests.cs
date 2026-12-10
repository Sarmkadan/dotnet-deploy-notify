#nullable enable
using DotNetDeployNotify.Core.Models;
using DotNetDeployNotify.Services;
using DotNetDeployNotify.Tests.Fakes;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DotNetDeployNotify.Tests;

/// <summary>
/// Verifies how <see cref="WebhookDispatcher"/> maps custom headers onto the outgoing request.
/// </summary>
public class WebhookDispatcherTests
{
    private const string WebhookUrl = "https://hooks.example.test/deploy";

    private static WebhookDispatcher CreateDispatcher(FakeWebhookTransport transport)
    {
        var httpClient = new HttpClient(transport);
        var payloadBuilder = new PayloadBuilder(NullLogger<PayloadBuilder>.Instance);
        return new WebhookDispatcher(httpClient, NullLogger<WebhookDispatcher>.Instance, payloadBuilder);
    }

    private static WebhookPayload SamplePayload() => new()
    {
        EventType = "deployment_completed",
        Data = new WebhookData
        {
            ProjectName = "sample-project",
            Version = "1.0.0",
            Status = "success"
        }
    };

    [Fact]
    public async Task SendPayloadAsync_AuthorizationAndCustomSignatureHeaders_ReachRequestAndSucceed()
    {
        var transport = new FakeWebhookTransport();
        var dispatcher = CreateDispatcher(transport);
        var headers = new Dictionary<string, string>
        {
            ["Authorization"] = "Bearer test-token",
            ["X-Signature"] = "sha256=abc123"
        };

        var result = await dispatcher.SendPayloadAsync(WebhookUrl, SamplePayload(), headers, 5000);

        result.IsSuccessful.Should().BeTrue();
        transport.LastRequest.Should().NotBeNull();
        transport.LastRequest!.Method.Should().Be("POST");
        transport.LastRequest.Url.Should().Be(WebhookUrl);
        transport.LastRequest.Headers["Authorization"].Should().Be("Bearer test-token");
        transport.LastRequest.Headers["X-Signature"].Should().Be("sha256=abc123");
    }

    [Fact]
    public async Task SendPayloadAsync_ContentTypeHeaderOverride_DoesNotDuplicateContentType()
    {
        var transport = new FakeWebhookTransport();
        var dispatcher = CreateDispatcher(transport);
        var headers = new Dictionary<string, string>
        {
            ["Content-Type"] = "application/json; charset=utf-8"
        };

        var result = await dispatcher.SendPayloadAsync(WebhookUrl, SamplePayload(), headers, 5000);

        result.IsSuccessful.Should().BeTrue();
        transport.LastRequest!.Headers["Content-Type"].Should().Be("application/json; charset=utf-8");
    }
}
