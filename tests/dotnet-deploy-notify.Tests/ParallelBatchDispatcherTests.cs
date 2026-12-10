#nullable enable

// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using System.Threading;
using DotNetDeployNotify.Core;
using DotNetDeployNotify.Core.Models;
using DotNetDeployNotify.Utilities;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NullLogger = Microsoft.Extensions.Logging.Abstractions.NullLogger;
using Xunit;

namespace DotNetDeployNotify.Tests;

/// <summary>
/// Tests for <see cref="ParallelBatchDispatcher"/> channel dispatch covering per-channel results and failure mapping.
/// </summary>
public class ParallelBatchDispatcherTests
{
    [Fact]
    public async Task SendToChannelsWithParallelismAsync_ReturnsResultPerChannel_WhenChannelTypesDiffer()
    {
        var channels = new List<ChannelConfiguration>
        {
            new() { Id = "tg-1", ChannelType = NotificationChannel.Telegram, DisplayName = "Telegram" },
            new() { Id = "sl-1", ChannelType = NotificationChannel.Slack, DisplayName = "Slack" }
        };
        var calls = 0;

        var results = await ParallelBatchDispatcher.SendToChannelsWithParallelismAsync(
            "notif-1",
            channels,
            config =>
            {
                Interlocked.Increment(ref calls);
                return Task.FromResult(new NotificationResult
                {
                    NotificationId = "notif-1",
                    Channel = config.ChannelType,
                    ConfigurationId = config.Id,
                    Status = DeliveryStatus.Delivered
                });
            },
            NullLogger.Instance);

        var list = results.ToList();
        list.Should().HaveCount(2);
        calls.Should().Be(2);
        list.Select(r => r.ConfigurationId).Should().BeEquivalentTo(new[] { "tg-1", "sl-1" });
    }

    [Fact]
    public async Task SendToChannelsWithParallelismAsync_ReturnsFailedResultWithConfigurationId_WhenSendActionThrows()
    {
        var channels = new List<ChannelConfiguration>
        {
            new() { Id = "sl-1", ChannelType = NotificationChannel.Slack, DisplayName = "Slack" }
        };

        var results = await ParallelBatchDispatcher.SendToChannelsWithParallelismAsync(
            "notif-2",
            channels,
            _ => throw new InvalidOperationException("boom"),
            NullLogger.Instance);

        var result = results.Should().ContainSingle().Subject;
        result.Status.Should().Be(DeliveryStatus.Failed);
        result.ConfigurationId.Should().Be("sl-1");
        result.NotificationId.Should().Be("notif-2");
        result.ErrorMessage.Should().Be("boom");
        result.ExceptionType.Should().Be(nameof(InvalidOperationException));
    }

    [Fact]
    public async Task SendBatchWithParallelismAsync_KeepsAllResultsAndCounters_WhenNotificationsCompleteConcurrently()
    {
        var notifications = Enumerable.Range(0, 200).Select(i => $"notif-{i}").ToList();

        var batchResult = await ParallelBatchDispatcher.SendBatchWithParallelismAsync(
            "batch-1",
            notifications,
            async notificationId =>
            {
                await Task.Yield();
                return Enumerable.Range(0, 3).Select(channel => new NotificationResult
                {
                    NotificationId = notificationId,
                    Channel = NotificationChannel.Slack,
                    ConfigurationId = $"cfg-{channel}",
                    Status = DeliveryStatus.Delivered
                });
            },
            NullLogger.Instance);

        batchResult.TotalDeliveryAttempts.Should().Be(600);
        batchResult.SuccessfulDeliveries.Should().Be(600);
        batchResult.PerNotificationResults.Should().HaveCount(600);
    }
}
