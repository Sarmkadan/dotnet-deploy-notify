#nullable enable
using System.Net;
using DotNetDeployNotify.Core;
using DotNetDeployNotify.Core.Exceptions;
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

    private static WebhookDispatcher CreateDispatcher(HttpMessageHandler handler)
    {
        var httpClient = new HttpClient(handler);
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

    [Fact]
    public async Task SendToWebhookAsync_SuccessfulResponse_ReturnsDeliveredWithConfigStamped()
    {
        var handler = new DelayingHandler(HttpStatusCode.OK, TimeSpan.FromMilliseconds(50));
        var dispatcher = CreateDispatcher(handler);
        var config = SampleConfig();

        var result = await dispatcher.SendToWebhookAsync(config, SampleNotification());

        result.IsSuccessful.Should().BeTrue();
        result.Status.Should().Be(DeliveryStatus.Delivered);
        result.HttpStatusCode.Should().Be(200);
        result.ConfigurationId.Should().Be(config.Id);
        result.Channel.Should().Be(config.ChannelType);
        result.DurationMs.Should().BeGreaterThanOrEqualTo(40);
    }

    [Fact]
    public async Task SendToWebhookAsync_401Response_ReturnsFailedDeliveryExceptionMentioningRevokedCredentials()
    {
        var dispatcher = CreateDispatcher(new FakeWebhookTransport(HttpStatusCode.Unauthorized, "unauthorized"));

        var result = await dispatcher.SendToWebhookAsync(SampleConfig(), SampleNotification());

        result.Status.Should().Be(DeliveryStatus.Failed);
        result.ExceptionType.Should().Be(nameof(NotificationDeliveryException));
        result.ErrorMessage.Should().Contain("revoked");
    }

    [Fact]
    public async Task SendToWebhookAsync_500Response_ReturnsRetriedWithHttpStatusCode()
    {
        var dispatcher = CreateDispatcher(new FakeWebhookTransport(HttpStatusCode.InternalServerError, "boom"));

        var result = await dispatcher.SendToWebhookAsync(SampleConfig(), SampleNotification());

        // 5xx is classified as retryable: the status is Retried (not Failed) and not successful
        result.Status.Should().Be(DeliveryStatus.Retried);
        result.IsSuccessful.Should().BeFalse();
        result.HttpStatusCode.Should().Be(500);
    }

    [Fact]
    public async Task SendToWebhookAsync_ResponseSlowerThanTimeout_ReturnsTimeoutStatus()
    {
        var dispatcher = CreateDispatcher(new DelayingHandler(HttpStatusCode.OK, TimeSpan.FromSeconds(10)));
        var config = SampleConfig();
        config.TimeoutMs = 50;

        var result = await dispatcher.SendToWebhookAsync(config, SampleNotification());

        result.Status.Should().Be(DeliveryStatus.Timeout);
        result.ConfigurationId.Should().Be(config.Id);
    }

    [Fact]
    public async Task SendToWebhookAsync_InvalidConfiguration_ReturnsFailedWithoutSendingRequest()
    {
        var transport = new FakeWebhookTransport();
        var dispatcher = CreateDispatcher(transport);
        var config = SampleConfig();
        config.WebhookUrl = string.Empty;

        var result = await dispatcher.SendToWebhookAsync(config, SampleNotification());

        result.Status.Should().Be(DeliveryStatus.Failed);
        result.ExceptionType.Should().Be(nameof(ChannelConfigurationException));
        result.ConfigurationId.Should().Be(config.Id);
        transport.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task ValidateWebhookAsync_ConnectionException_ReturnsFalse()
    {
        var transport = new FakeWebhookTransport(_ => throw new HttpRequestException("Connection refused"));
        var dispatcher = CreateDispatcher(transport);

        var reachable = await dispatcher.ValidateWebhookAsync(WebhookUrl, 5000);

        reachable.Should().BeFalse();
    }

    private static ChannelConfiguration SampleConfig() => new()
    {
        ChannelType = NotificationChannel.Webhook,
        WebhookUrl = WebhookUrl,
        DisplayName = "test-webhook",
        TimeoutMs = 5000
    };

    private static DeploymentNotification SampleNotification() => new()
    {
        ProjectName = "sample-project",
        Version = "1.0.0",
        Status = BuildStatus.Success
    };

    /// <summary>
    /// Returns a fixed status after a delay, observing the request's cancellation token
    /// so that the dispatcher's timeout actually cancels the call.
    /// </summary>
    private sealed class DelayingHandler : HttpMessageHandler
    {
        private readonly HttpStatusCode _statusCode;
        private readonly TimeSpan _delay;

        public DelayingHandler(HttpStatusCode statusCode, TimeSpan delay)
        {
            _statusCode = statusCode;
            _delay = delay;
        }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            await Task.Delay(_delay, cancellationToken);
            return new HttpResponseMessage(_statusCode);
        }
    }
}
