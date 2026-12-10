#nullable enable
using System.Text.Json;
using DotNetDeployNotify.Core;
using DotNetDeployNotify.Core.Models;
using DotNetDeployNotify.Integration;
using DotNetDeployNotify.Notifications;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using NSubstitute;
using Xunit;

namespace DotNetDeployNotify.Tests;

public class TelegramChannelTests
{
    private const string WebhookUrl = "https://api.telegram.org/bot0:test-token";

    private readonly FakeWebhookClient _webhookClient = new();
    private readonly TelegramChannel _channel;

    public TelegramChannelTests()
    {
        _channel = new TelegramChannel(_webhookClient, Substitute.For<ILogger<TelegramChannel>>());
    }

    [Fact]
    public async Task SendAsync_ValidTarget_PostsJsonBodyWithChatIdAndParseMode()
    {
        // Arrange
        var notification = CreateNotification();
        var target = CreateTarget();

        // Act
        var result = await _channel.SendAsync(notification, target);

        // Assert
        result.IsSuccessful.Should().BeTrue();
        _webhookClient.Calls.Should().ContainSingle();

        var (url, payload) = _webhookClient.Calls[0];
        url.Should().Be(WebhookUrl + "/sendMessage");

        using var body = JsonDocument.Parse(payload);
        body.RootElement.GetProperty("chat_id").GetString().Should().Be("-100123");
        body.RootElement.GetProperty("parse_mode").GetString().Should().Be("HTML");
        body.RootElement.GetProperty("text").GetString().Should().Contain("Demo v1.0.0");
    }

    [Fact]
    public async Task SendAsync_MissingChatId_ReturnsFailureWithoutSending()
    {
        // Arrange
        var notification = CreateNotification();
        var target = new NotificationTarget(WebhookUrl);

        // Act
        var result = await _channel.SendAsync(notification, target);

        // Assert
        result.IsSuccessful.Should().BeFalse();
        result.ErrorMessage.Should().Contain("chatId");
        _webhookClient.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task SendAsync_ShortCommitHash_DoesNotThrowAndUsesFullHash()
    {
        // Arrange
        var notification = CreateNotification(commitHash: "abc123");
        var target = CreateTarget();

        // Act
        var result = await _channel.SendAsync(notification, target);

        // Assert
        result.IsSuccessful.Should().BeTrue();
        ReadText().Should().Contain("<code>abc123</code>");
    }

    [Fact]
    public async Task SendAsync_MessageWithMarkup_EscapesHtml()
    {
        // Arrange
        var notification = CreateNotification(message: "<script>alert(1)</script>");
        var target = CreateTarget();

        // Act
        await _channel.SendAsync(notification, target);

        // Assert
        var text = ReadText();
        text.Should().Contain("&lt;script&gt;alert(1)&lt;/script&gt;");
        text.Should().NotContain("<script>");
    }

    [Fact]
    public async Task SendAsync_BuildUrlWithQuote_CannotBreakOutOfHrefAttribute()
    {
        // Arrange
        var notification = CreateNotification();
        notification.BuildUrl = "https://ci.example.com/build\"><b>pwned</b>";
        var target = CreateTarget();

        // Act
        await _channel.SendAsync(notification, target);

        // Assert
        var text = ReadText();
        text.Should().Contain("href=\"https://ci.example.com/build&quot;&gt;&lt;b&gt;pwned&lt;/b&gt;\"");
        text.Should().NotContain("<b>pwned</b>");
    }

    private string ReadText()
    {
        Assert.Single(_webhookClient.Calls);
        using var body = JsonDocument.Parse(_webhookClient.Calls[0].Payload);
        return body.RootElement.GetProperty("text").GetString() ?? string.Empty;
    }

    private static DeploymentNotification CreateNotification(
        string commitHash = "0123456789abcdef",
        string message = "Release candidate")
    {
        return new DeploymentNotification
        {
            ProjectName = "Demo",
            Version = "1.0.0",
            Status = BuildStatus.DeploymentSuccess,
            Message = message,
            BranchName = "main",
            CommitHash = commitHash,
            CommitAuthor = "dev"
        };
    }

    private static NotificationTarget CreateTarget()
    {
        var target = new NotificationTarget(WebhookUrl);
        target.SetSetting("chatId", "-100123");
        return target;
    }

    private sealed class FakeWebhookClient : IWebhookClient
    {
        public List<(string Url, string Payload)> Calls { get; } = new();

        public Task<HttpResponse<string>> SendWebhookAsync(
            string webhookUrl,
            string payload,
            Dictionary<string, string>? customHeaders = null,
            CancellationToken cancellationToken = default)
        {
            Calls.Add((webhookUrl, payload));
            return Task.FromResult(new HttpResponse<string>
            {
                IsSuccessful = true,
                StatusCode = 200,
                Content = "{\"ok\":true}"
            });
        }
    }
}
