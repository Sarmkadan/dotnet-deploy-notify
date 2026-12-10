#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using DotNetDeployNotify.Core;
using DotNetDeployNotify.Core.Models;
using DotNetDeployNotify.Integration;
using DotNetDeployNotify.Notifications;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Xunit;

namespace DotNetDeployNotify.Tests;

/// <summary>
/// Verifies that SlackChannel never writes the webhook token (carried in the URL path) to logs
/// </summary>
public class SlackChannelLoggingTests
{
    private const string Token = "SECRETTOKEN123";
    private const string WebhookUrl = "https://hooks.slack.com/services/T00000000/B00000000/" + Token;

    [Fact]
    public async Task SendAsync_SlackHooksUrl_LogsMessagesWithoutTokenSegment()
    {
        // Arrange
        var logger = new CapturingLogger<SlackChannel>();
        var channel = new SlackChannel(new SuccessWebhookClient(), logger);
        var notification = new DeploymentNotification
        {
            ProjectName = "Demo",
            Version = "1.0.0",
            BranchName = "main",
            Channels = new List<NotificationChannel> { NotificationChannel.Slack },
        };

        // Act
        var result = await channel.SendAsync(notification, new NotificationTarget(WebhookUrl));

        // Assert
        result.IsSuccessful.Should().BeTrue();
        logger.Messages.Should().Contain(m => m.Contains("https://hooks.slack.com/...", StringComparison.Ordinal));
        logger.Messages.Should().NotBeEmpty();
        logger.Messages.Should().AllSatisfy(m => m.Should().NotContain(Token));
    }

    /// <summary>
    /// Records every formatted log message so tests can assert on what was written
    /// </summary>
    private sealed class CapturingLogger<T> : ILogger<T>
    {
        public List<string> Messages { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Messages.Add(formatter(state, exception));
        }
    }

    /// <summary>
    /// Webhook client that always reports success, so the channel reaches its success log line
    /// </summary>
    private sealed class SuccessWebhookClient : IWebhookClient
    {
        public Task<HttpResponse<string>> SendWebhookAsync(
            string webhookUrl,
            string payload,
            Dictionary<string, string>? customHeaders = null,
            CancellationToken cancellationToken = default)
        {
            return Task.FromResult(new HttpResponse<string>
            {
                IsSuccessful = true,
                StatusCode = 200,
                Content = "ok",
            });
        }
    }
}
