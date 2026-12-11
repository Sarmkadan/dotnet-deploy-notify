#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DotNetDeployNotify.Utilities;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DotNetDeployNotify.Tests;

public class RetryPolicyTests
{
    /// <summary>
    /// Captures the "retrying in {Delay}ms" warnings so the computed backoff can be asserted
    /// </summary>
    private sealed class DelayCapturingLogger : ILogger<RetryHelper>
    {
        public List<double> Delays { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Warning && state is IEnumerable<KeyValuePair<string, object?>> values)
            {
                var delay = values.FirstOrDefault(kv => kv.Key == "Delay").Value;
                if (delay is double ms)
                {
                    Delays.Add(ms);
                }
            }
        }
    }


    [Fact]
    public async Task ExecuteAsync_ReturnsResult_OnFirstAttempt()
    {
        var helper = new RetryHelper(NullLogger<RetryHelper>.Instance);
        var result = await helper.ExecuteAsync(() => Task.FromResult(42));

        result.Should().Be(42);
    }

    [Fact]
    public async Task ExecuteAsync_RetriesAndSucceeds_WhenShouldRetryIsTrue()
    {
        var attempts = 0;
        var policy = new RetryPolicy
        {
            MaxAttempts = 3,
            ShouldRetry = ex => ex is InvalidOperationException
        };

        var helper = new RetryHelper(NullLogger<RetryHelper>.Instance);
        var result = await helper.ExecuteAsync<int>(async () =>
        {
            attempts++;
            if (attempts < 2)
                throw new InvalidOperationException("transient");
            return 99;
        }, policy);

        result.Should().Be(99);
        attempts.Should().Be(2);
    }

    [Fact]
    public async Task ExecuteAsync_StopsRetryAndThrows_WhenShouldRetryIsFalse()
    {
        var attempts = 0;
        var policy = new RetryPolicy
        {
            MaxAttempts = 5,
            ShouldRetry = ex => false // never retry
        };

        var helper = new RetryHelper(NullLogger<RetryHelper>.Instance);
        Func<Task> act = async () => await helper.ExecuteAsync<int>(async () =>
        {
            attempts++;
            throw new InvalidOperationException("non‑retryable");
        }, policy);

        await act.Should().ThrowAsync<InvalidOperationException>();
        attempts.Should().Be(1); // only first attempt
    }

    [Fact]
    public async Task ExecuteAsync_ThrowsAfterMaxAttempts_WhenAllAttemptsFail()
    {
        var attempts = 0;
        var policy = new RetryPolicy { MaxAttempts = 3 };
        var helper = new RetryHelper(NullLogger<RetryHelper>.Instance);

        Func<Task> act = async () => await helper.ExecuteAsync<int>(async () =>
        {
            attempts++;
            throw new InvalidOperationException("always fail");
        }, policy);

        await act.Should().ThrowAsync<InvalidOperationException>();
        attempts.Should().Be(3);
    }

    [Fact]
    public async Task ExecuteAsync_CancellationDuringBackoff_StopsEarly()
    {
        using var cts = new CancellationTokenSource();
        var attempts = 0;
        var policy = new RetryPolicy { MaxAttempts = 5, InitialDelay = TimeSpan.FromSeconds(10) };
        var helper = new RetryHelper(NullLogger<RetryHelper>.Instance);

        cts.CancelAfter(TimeSpan.FromMilliseconds(50));
        var stopwatch = Stopwatch.StartNew();

        Func<Task> act = async () => await helper.ExecuteAsync<int>(_ =>
        {
            attempts++;
            throw new InvalidOperationException("transient");
        }, policy, cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        stopwatch.Stop();

        attempts.Should().Be(1);
        stopwatch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task ExecuteAsync_OperationCanceledException_IsNotRetried_WhenTokenIsCancelled()
    {
        using var cts = new CancellationTokenSource();
        var attempts = 0;
        var policy = new RetryPolicy { MaxAttempts = 5, InitialDelay = TimeSpan.FromMilliseconds(1) };
        var helper = new RetryHelper(NullLogger<RetryHelper>.Instance);

        Func<Task> act = async () => await helper.ExecuteAsync<int>(_ =>
        {
            attempts++;
            cts.Cancel();
            cts.Token.ThrowIfCancellationRequested();
            return Task.FromResult(0);
        }, policy, cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        attempts.Should().Be(1);
    }

    [Fact]
    public async Task ExecuteAsync_JitteredDelays_StayWithinBaseToOneAndHalfTimesBaseAndMaxDelay()
    {
        var logger = new DelayCapturingLogger();
        var helper = new RetryHelper(logger);
        var initialDelayMs = 5.0;
        var maxDelayMs = 12.0;
        var policy = new RetryPolicy
        {
            MaxAttempts = 4,
            InitialDelay = TimeSpan.FromMilliseconds(initialDelayMs),
            BackoffMultiplier = 2.0,
            MaxDelay = TimeSpan.FromMilliseconds(maxDelayMs),
            UseJitter = true
        };

        for (var run = 0; run < 30; run++)
        {
            Func<Task> act = async () => await helper.ExecuteAsync<int>(() =>
                throw new InvalidOperationException("always fail"), policy);
            await act.Should().ThrowAsync<InvalidOperationException>();
        }

        // Attempts 1..3 each produce one warning: uncapped bases are 5, 10, 20 (capped to 12).
        var bases = new[] { 5.0, 10.0, 12.0 };
        logger.Delays.Should().HaveCount(30 * 3);

        for (var i = 0; i < logger.Delays.Count; i++)
        {
            var baseMs = bases[i % bases.Length];
            var delayMs = logger.Delays[i];

            delayMs.Should().BeGreaterThanOrEqualTo(baseMs);
            delayMs.Should().BeLessThanOrEqualTo(baseMs * 1.5);
            delayMs.Should().BeLessThanOrEqualTo(maxDelayMs);
        }

        logger.Delays.Any(d => d > initialDelayMs).Should().BeTrue("jitter should add time on at least one delay");
    }

    [Fact]
    public void Execute_RetriesSyncAndSucceeds()
    {
        var attempts = 0;
        var policy = new RetryPolicy { MaxAttempts = 4 };
        var helper = new RetryHelper(NullLogger<RetryHelper>.Instance);

        var result = helper.Execute(() =>
        {
            attempts++;
            if (attempts < 3)
                throw new InvalidOperationException("transient");
            return "ok";
        }, policy);

        result.Should().Be("ok");
        attempts.Should().Be(3);
    }

    [Fact]
    public void ExponentialBackoff_GetDelay_ReturnsExpectedValues()
    {
        var backoff = new ExponentialBackoff(maxRetries: 5, initialDelay: TimeSpan.FromMilliseconds(100), multiplier: 2.0);

        backoff.GetDelay(0).Should().Be(TimeSpan.Zero);
        backoff.GetDelay(1).Should().Be(TimeSpan.FromMilliseconds(100));
        backoff.GetDelay(2).Should().Be(TimeSpan.FromMilliseconds(200));
        backoff.GetDelay(3).Should().Be(TimeSpan.FromMilliseconds(400));
        backoff.GetDelay(4).Should().Be(TimeSpan.FromMilliseconds(800));
    }

    [Fact]
    public void RetryPolicy_DefaultValues_AreSetCorrectly()
    {
        var policy = new RetryPolicy();

        policy.MaxAttempts.Should().Be(3);
        policy.InitialDelay.Should().Be(TimeSpan.FromMilliseconds(100));
        policy.BackoffMultiplier.Should().Be(2.0);
        policy.MaxDelay.Should().Be(TimeSpan.FromSeconds(30));
        policy.ShouldRetry.Should().BeNull();
    }
}
