#nullable enable
using DotNetDeployNotify.Core;
using DotNetDeployNotify.Core.Models;
using DotNetDeployNotify.Integration;
using DotNetDeployNotify.Notifications;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using NSubstitute;
using Xunit;
using NotificationResult = DotNetDeployNotify.Notifications.NotificationResult;

namespace DotNetDeployNotify.Tests;

public class NotificationDispatcherTests
{
    private const string SlackUrl = "https://hooks.slack.com/services/T00000000/B00000000/TESTTOKEN";

    [Fact]
    public async Task SendToChannelAsync_SlackTarget_SendsOnlyToSlackChannel()
    {
        // Arrange - every send fails, so a fallback to a second channel would show up as a second call
        var webhookClient = new RecordingWebhookClient(succeed: false);
        var dispatcher = CreateDispatcher(webhookClient);
        var target = new NotificationTarget(SlackUrl) { ChannelType = NotificationChannel.Slack };

        // Act
        var result = await dispatcher.SendToChannelAsync(CreateNotification(), target);

        // Assert
        result.IsSuccessful.Should().BeFalse();
        webhookClient.Calls.Should().ContainSingle();
        webhookClient.Calls[0].Payload.Should().Contain("attachments");
    }

    [Fact]
    public async Task SendToChannelAsync_SlackTarget_SucceedsViaSlackChannel()
    {
        // Arrange
        var webhookClient = new RecordingWebhookClient(succeed: true);
        var dispatcher = CreateDispatcher(webhookClient);
        var target = new NotificationTarget(SlackUrl) { ChannelType = NotificationChannel.Slack };

        // Act
        var result = await dispatcher.SendToChannelAsync(CreateNotification(), target);

        // Assert
        result.IsSuccessful.Should().BeTrue();
        webhookClient.Calls.Should().ContainSingle();
        webhookClient.Calls[0].Payload.Should().Contain("attachments");
    }

    [Fact]
    public async Task SendToChannelAsync_NoChannelOfTargetType_ReturnsFailureWithoutSending()
    {
        // Arrange - only a Discord channel is registered, but the target is typed as Slack
        var webhookClient = new RecordingWebhookClient(succeed: true);
        var dispatcher = CreateDispatcher(CreateDiscordChannel(webhookClient));
        var target = new NotificationTarget(SlackUrl) { ChannelType = NotificationChannel.Slack };

        // Act
        var result = await dispatcher.SendToChannelAsync(CreateNotification(), target);

        // Assert
        result.IsSuccessful.Should().BeFalse();
        result.ErrorMessage.Should().Be("No suitable notification channel found");
        webhookClient.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task SendToChannelAsync_TargetWithoutChannelType_ReturnsFailureWithoutSending()
    {
        // Arrange
        var webhookClient = new RecordingWebhookClient(succeed: true);
        var dispatcher = CreateDispatcher(webhookClient);
        var target = new NotificationTarget(SlackUrl);

        // Act
        var result = await dispatcher.SendToChannelAsync(CreateNotification(), target);

        // Assert
        result.IsSuccessful.Should().BeFalse();
        result.ErrorMessage.Should().Be("No suitable notification channel found");
        webhookClient.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task SendToChannelsAsync_CancellationRequested_RethrowsOperationCanceledException()
    {
        // Arrange
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var dispatcher = new NotificationDispatcher(
            new INotificationChannel[] { new CancellingChannel() },
            Substitute.For<ILogger<NotificationDispatcher>>());
        var targets = new[] { new NotificationTarget(SlackUrl) { ChannelType = NotificationChannel.Slack } };

        // Act
        Func<Task> act = () => dispatcher.SendToChannelsAsync(CreateNotification(), targets, cts.Token);

        // Assert
        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    private static NotificationDispatcher CreateDispatcher(IWebhookClient webhookClient)
    {
        return new NotificationDispatcher(
            new INotificationChannel[] { CreateSlackChannel(webhookClient) },
            Substitute.For<ILogger<NotificationDispatcher>>());
    }

    private static NotificationDispatcher CreateDispatcher(INotificationChannel channel)
    {
        return new NotificationDispatcher(
            new[] { channel },
            Substitute.For<ILogger<NotificationDispatcher>>());
    }

    private static SlackChannel CreateSlackChannel(IWebhookClient webhookClient) =>
        new(webhookClient, Substitute.For<ILogger<SlackChannel>>());

    private static DiscordChannel CreateDiscordChannel(IWebhookClient webhookClient) =>
        new(webhookClient, Substitute.For<ILogger<DiscordChannel>>());

    private static DeploymentNotification CreateNotification()
    {
        return new DeploymentNotification
        {
            ProjectName = "Demo",
            Version = "1.0.0",
            BranchName = "main",
            Channels = new List<NotificationChannel> { NotificationChannel.Slack },
        };
    }

    private sealed class RecordingWebhookClient : IWebhookClient
    {
        private readonly bool _succeed;

        public RecordingWebhookClient(bool succeed)
        {
            _succeed = succeed;
        }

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
                IsSuccessful = _succeed,
                StatusCode = _succeed ? 200 : 500,
                ErrorMessage = _succeed ? null : "rejected",
                Content = string.Empty
            });
        }
    }

    private sealed class CancellingChannel : INotificationChannel
    {
        public string Name => "Cancelling";

        public NotificationChannel ChannelType => NotificationChannel.Slack;

        public bool CanHandle(NotificationTarget target) =>
            target.ChannelType == ChannelType;

        public Task<NotificationResult> SendAsync(
            DeploymentNotification notification,
            NotificationTarget target,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(NotificationResult.Success());
        }
    }
}
