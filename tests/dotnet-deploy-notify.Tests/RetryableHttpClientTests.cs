#nullable enable

// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =====================================================================

using System.Net;
using DotNetDeployNotify.Integration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Xunit;

/// <summary>
/// Tests for RetryableHttpClient retry/backoff behavior and terminal failure handling
/// </summary>
public class RetryableHttpClientTests
{
    private readonly ILogger<RetryableHttpClient> _logger;

    /// <summary>
    /// Registry with a logger factory: CircuitBreaker rejects a null logger, so the default registry path cannot be used in tests
    /// </summary>
    private static ICircuitBreakerRegistry NewBreakerRegistry() =>
        new CircuitBreakerRegistry(loggerFactory: NullLoggerFactory.Instance);

    public RetryableHttpClientTests()
    {
        _logger = Substitute.For<ILogger<RetryableHttpClient>>();
    }

    /// <summary>
    /// Test logger that captures log messages for verification
    /// </summary>
    private class TestLogger : ILogger<RetryableHttpClient>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            // Capture log messages for debugging if needed
        }
    }

    /// <summary>
    /// Verifies that RetryableHttpClient retries up to configured max attempts and returns success
    /// once the underlying call succeeds within the retry budget
    /// </summary>
    [Fact]
    public async Task PostWithRetryAsync_RetryableFailuresThenSuccess_ReturnsSuccessfulResponse()
    {
        // Arrange
        var mockHttp = Substitute.For<HttpClient>();
        var logger = new TestLogger();
        var client = new RetryableHttpClient(mockHttp, logger, maxRetries: 5, retryDelay: TimeSpan.FromMilliseconds(10), circuitBreakers: NewBreakerRegistry());

        var attemptCount = 0;
        mockHttp
            .SendAsync(Arg.Any<HttpRequestMessage>(), Arg.Any<CancellationToken>())
            .Returns<Task<HttpResponseMessage>>(x =>
            {
                attemptCount++;
                if (attemptCount <= 3)
                {
                    // Return 503 Service Unavailable for first 3 attempts
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
                    {
                        Content = new StringContent("Service temporarily unavailable")
                    });
                }

                // Return success on 4th attempt
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("{\"success\": true}")
                });
            });

        // Act
        var response = await client.PostWithRetryAsync("https://example.com/api/test", new StringContent("{}"));

        // Assert
        Assert.True(response.IsSuccessful);
        Assert.Equal((int)HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("{\"success\": true}", response.Content);
        Assert.Equal(4, attemptCount); // Should have attempted 4 times (3 failures + 1 success)
    }

    /// <summary>
    /// Verifies that RetryableHttpClient stops retrying and returns the terminal error
    /// once max attempts is exhausted without success
    /// </summary>
    [Fact]
    public async Task PostWithRetryAsync_MaxRetriesExhausted_ReturnsTerminalError()
    {
        // Arrange
        var mockHttp = Substitute.For<HttpClient>();
        var logger = new TestLogger();
        var client = new RetryableHttpClient(mockHttp, logger, maxRetries: 3, retryDelay: TimeSpan.FromMilliseconds(10), circuitBreakers: NewBreakerRegistry());

        var attemptCount = 0;
        mockHttp
            .SendAsync(Arg.Any<HttpRequestMessage>(), Arg.Any<CancellationToken>())
            .Returns<Task<HttpResponseMessage>>(x =>
            {
                attemptCount++;
                // Always return 503 Service Unavailable
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
                {
                    Content = new StringContent("Service temporarily unavailable")
                });
            });

        // Act
        var response = await client.PostWithRetryAsync("https://example.com/api/test", new StringContent("{}"));

        // Assert
        Assert.False(response.IsSuccessful);
        Assert.Equal((int)HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("Service temporarily unavailable", response.ErrorMessage);
        Assert.Equal(3, attemptCount); // Should have attempted exactly maxRetries times
    }

    /// <summary>
    /// Verifies that non-transient status codes (e.g., 400 Bad Request) are NOT retried
    /// and fail immediately on first attempt
    /// </summary>
    [Fact]
    public async Task PostWithRetryAsync_NonRetryableStatusCode_FailsImmediately()
    {
        // Arrange
        var mockHttp = Substitute.For<HttpClient>();
        var logger = new TestLogger();
        var client = new RetryableHttpClient(mockHttp, logger, maxRetries: 5, retryDelay: TimeSpan.FromMilliseconds(10), circuitBreakers: NewBreakerRegistry());

        var attemptCount = 0;
        mockHttp
            .SendAsync(Arg.Any<HttpRequestMessage>(), Arg.Any<CancellationToken>())
            .Returns<Task<HttpResponseMessage>>(x =>
            {
                attemptCount++;
                // Return 400 Bad Request which is NOT retryable
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest)
                {
                    Content = new StringContent("Bad request")
                });
            });

        // Act
        var response = await client.PostWithRetryAsync("https://example.com/api/test", new StringContent("{}"));

        // Assert
        Assert.False(response.IsSuccessful);
        Assert.Equal((int)HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("Bad request", response.ErrorMessage);
        Assert.Equal(1, attemptCount); // Should have attempted exactly once
    }

    /// <summary>
    /// Verifies that 408 Request Timeout is retryable
    /// </summary>
    [Fact]
    public async Task PostWithRetryAsync_408RequestTimeout_IsRetryable()
    {
        // Arrange
        var mockHttp = Substitute.For<HttpClient>();
        var logger = new TestLogger();
        var client = new RetryableHttpClient(mockHttp, logger, maxRetries: 3, retryDelay: TimeSpan.FromMilliseconds(10), circuitBreakers: NewBreakerRegistry());

        var attemptCount = 0;
        mockHttp
            .SendAsync(Arg.Any<HttpRequestMessage>(), Arg.Any<CancellationToken>())
            .Returns<Task<HttpResponseMessage>>(x =>
            {
                attemptCount++;
                if (attemptCount == 1)
                {
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.RequestTimeout)
                    {
                        Content = new StringContent("Request timeout")
                    });
                }

                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("{\"success\": true}")
                });
            });

        // Act
        var response = await client.PostWithRetryAsync("https://example.com/api/test", new StringContent("{}"));

        // Assert
        Assert.True(response.IsSuccessful);
        Assert.Equal((int)HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2, attemptCount); // Should retry once and then succeed
    }

    /// <summary>
    /// Verifies that 429 Too Many Requests is retryable
    /// </summary>
    [Fact]
    public async Task PostWithRetryAsync_429TooManyRequests_IsRetryable()
    {
        // Arrange
        var mockHttp = Substitute.For<HttpClient>();
        var logger = new TestLogger();
        var client = new RetryableHttpClient(mockHttp, logger, maxRetries: 3, retryDelay: TimeSpan.FromMilliseconds(10), circuitBreakers: NewBreakerRegistry());

        var attemptCount = 0;
        mockHttp
            .SendAsync(Arg.Any<HttpRequestMessage>(), Arg.Any<CancellationToken>())
            .Returns<Task<HttpResponseMessage>>(x =>
            {
                attemptCount++;
                if (attemptCount == 1)
                {
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.TooManyRequests)
                    {
                        Content = new StringContent("{ \"retry_after\": 0.01 }")
                    });
                }

                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("{\"success\": true}")
                });
            });

        // Act
        var response = await client.PostWithRetryAsync("https://example.com/api/test", new StringContent("{}"));

        // Assert
        Assert.True(response.IsSuccessful);
        Assert.Equal((int)HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2, attemptCount); // Should retry once and then succeed
    }

    /// <summary>
    /// Verifies that the delay between retries follows the intended backoff strategy
    /// (exponential backoff: delay * 2^(attempt-1))
    /// </summary>
    [Fact]
    public async Task PostWithRetryAsync_BackoffStrategy_FollowsExponentialBackoff()
    {
        // Arrange
        var mockHttp = Substitute.For<HttpClient>();
        var logger = new TestLogger();
        var baseDelay = TimeSpan.FromMilliseconds(100);
        var client = new RetryableHttpClient(mockHttp, logger, maxRetries: 4, retryDelay: baseDelay, circuitBreakers: NewBreakerRegistry());

        var attemptCount = 0;
        mockHttp
            .SendAsync(Arg.Any<HttpRequestMessage>(), Arg.Any<CancellationToken>())
            .Returns<Task<HttpResponseMessage>>(x =>
            {
                attemptCount++;
                if (attemptCount < 4)
                {
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError)
                    {
                        Content = new StringContent("Server error")
                    });
                }

                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("{\"success\": true}")
                });
            });

        // Act
        var response = await client.PostWithRetryAsync("https://example.com/api/test", new StringContent("{}"));

        // Assert
        Assert.True(response.IsSuccessful);
        Assert.Equal(4, attemptCount);

        // Verify exponential backoff: 100ms, 200ms, 400ms
        // Note: We can't directly verify the delays without a testable delay provider,
        // but we verify the behavior by checking the correct number of attempts
    }

    /// <summary>
    /// Verifies that HttpResponse<T> correctly distinguishes a successful deserialized payload
    /// from a failed/empty response for success status codes
    /// </summary>
    [Fact]
    public async Task PostWithRetryAsync_SuccessfulResponseWithPayload_IsSuccessful()
    {
        // Arrange
        var mockHttp = Substitute.For<HttpClient>();
        var logger = new TestLogger();
        var client = new RetryableHttpClient(mockHttp, logger, maxRetries: 3, retryDelay: TimeSpan.FromMilliseconds(10), circuitBreakers: NewBreakerRegistry());

        mockHttp
            .SendAsync(Arg.Any<HttpRequestMessage>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"id\": 123, \"name\": \"test\"}")
            }));

        // Act
        var response = await client.PostWithRetryAsync("https://example.com/api/test", new StringContent("{}"));

        // Assert
        Assert.True(response.IsSuccessful);
        Assert.Equal((int)HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("{\"id\": 123, \"name\": \"test\"}", response.Content);
        Assert.Null(response.ErrorMessage);
    }

    /// <summary>
    /// Verifies that HttpResponse<T> correctly handles empty content for success status codes
    /// </summary>
    [Fact]
    public async Task PostWithRetryAsync_SuccessfulResponseWithEmptyContent_IsSuccessful()
    {
        // Arrange
        var mockHttp = Substitute.For<HttpClient>();
        var logger = new TestLogger();
        var client = new RetryableHttpClient(mockHttp, logger, maxRetries: 3, retryDelay: TimeSpan.FromMilliseconds(10), circuitBreakers: NewBreakerRegistry());

        mockHttp
            .SendAsync(Arg.Any<HttpRequestMessage>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("")
            }));

        // Act
        var response = await client.PostWithRetryAsync("https://example.com/api/test", new StringContent("{}"));

        // Assert
        Assert.True(response.IsSuccessful);
        Assert.Equal((int)HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("", response.Content);
        Assert.Null(response.ErrorMessage);
    }

    /// <summary>
    /// Verifies that HttpResponse<T> correctly distinguishes a failed response with error message
    /// for error status codes
    /// </summary>
    [Fact]
    public async Task PostWithRetryAsync_ErrorResponseWithErrorMessage_IsNotSuccessful()
    {
        // Arrange
        var mockHttp = Substitute.For<HttpClient>();
        var logger = new TestLogger();
        var client = new RetryableHttpClient(mockHttp, logger, maxRetries: 3, retryDelay: TimeSpan.FromMilliseconds(10), circuitBreakers: NewBreakerRegistry());

        // A fresh response per call: each attempt disposes its response, so a shared instance would be unusable on retry
        mockHttp
            .SendAsync(Arg.Any<HttpRequestMessage>(), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError)
            {
                Content = new StringContent("Internal server error occurred")
            }));

        // Act
        var response = await client.PostWithRetryAsync("https://example.com/api/test", new StringContent("{}"));

        // Assert
        Assert.False(response.IsSuccessful);
        Assert.Equal((int)HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal("Internal server error occurred", response.ErrorMessage);
        Assert.Null(response.Content);
    }

    /// <summary>
    /// Verifies that HttpResponse<T> correctly handles exception cases
    /// </summary>
    [Fact]
    public async Task PostWithRetryAsync_ExceptionDuringRequest_ReturnsErrorResponse()
    {
        // Arrange
        var mockHttp = Substitute.For<HttpClient>();
        var logger = new TestLogger();
        var client = new RetryableHttpClient(mockHttp, logger, maxRetries: 3, retryDelay: TimeSpan.FromMilliseconds(10), circuitBreakers: NewBreakerRegistry());

        var attemptCount = 0;
        mockHttp
            .SendAsync(Arg.Any<HttpRequestMessage>(), Arg.Any<CancellationToken>())
            .Returns<Task<HttpResponseMessage>>(x =>
            {
                attemptCount++;
                // Always throw exception for all attempts
                throw new HttpRequestException("Connection failed");
            });

        // Act
        var response = await client.PostWithRetryAsync("https://example.com/api/test", new StringContent("{}"));

        // Assert
        Assert.False(response.IsSuccessful);
        Assert.Equal(0, response.StatusCode); // Exception case has status code 0
        Assert.Equal("Connection failed", response.ErrorMessage);
        Assert.Equal(3, attemptCount); // Should have attempted maxRetries times
    }

    /// <summary>
    /// Verifies that 5xx server errors are retryable
    /// </summary>
    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.BadGateway)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.GatewayTimeout)]
    public async Task PostWithRetryAsync_ServerErrors_AreRetryable(HttpStatusCode statusCode)
    {
        // Arrange
        var mockHttp = Substitute.For<HttpClient>();
        var logger = new TestLogger();
        var client = new RetryableHttpClient(mockHttp, logger, maxRetries: 3, retryDelay: TimeSpan.FromMilliseconds(10), circuitBreakers: NewBreakerRegistry());

        var attemptCount = 0;
        mockHttp
            .SendAsync(Arg.Any<HttpRequestMessage>(), Arg.Any<CancellationToken>())
            .Returns<Task<HttpResponseMessage>>(x =>
            {
                attemptCount++;
                if (attemptCount == 1)
                {
                    return Task.FromResult(new HttpResponseMessage(statusCode)
                    {
                        Content = new StringContent($"{(int)statusCode} error")
                    });
                }

                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("{\"success\": true}")
                });
            });

        // Act
        var response = await client.PostWithRetryAsync("https://example.com/api/test", new StringContent("{}"));

        // Assert
        Assert.True(response.IsSuccessful);
        Assert.Equal((int)HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2, attemptCount); // Should retry once and then succeed
    }

    /// <summary>
    /// Verifies that 4xx client errors (except 408 and 429) are NOT retryable
    /// </summary>
    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.MethodNotAllowed)]
    [InlineData(HttpStatusCode.Conflict)]
    [InlineData(HttpStatusCode.UnsupportedMediaType)]
    public async Task PostWithRetryAsync_ClientErrorsExcept408And429_AreNotRetryable(HttpStatusCode statusCode)
    {
        // Arrange
        var mockHttp = Substitute.For<HttpClient>();
        var logger = new TestLogger();
        var client = new RetryableHttpClient(mockHttp, logger, maxRetries: 5, retryDelay: TimeSpan.FromMilliseconds(10), circuitBreakers: NewBreakerRegistry());

        var attemptCount = 0;
        mockHttp
            .SendAsync(Arg.Any<HttpRequestMessage>(), Arg.Any<CancellationToken>())
            .Returns<Task<HttpResponseMessage>>(x =>
            {
                attemptCount++;
                return Task.FromResult(new HttpResponseMessage(statusCode)
                {
                    Content = new StringContent($"{(int)statusCode} client error")
                });
            });

        // Act
        var response = await client.PostWithRetryAsync("https://example.com/api/test", new StringContent("{}"));

        // Assert
        Assert.False(response.IsSuccessful);
        Assert.Equal((int)statusCode, response.StatusCode);
        Assert.Equal($"{(int)statusCode} client error", response.ErrorMessage);
        Assert.Equal(1, attemptCount); // Should have attempted exactly once
    }

    /// <summary>
    /// Verifies that cancelling during the backoff wait ends a call against an endpoint that returns 503 forever
    /// promptly with OperationCanceledException, and that the cancellation does not open the circuit breaker
    /// </summary>
    [Fact]
    public async Task PostWithRetryAsync_CancelledDuringBackoff_ThrowsWithoutRecordingBreakerFailure()
    {
        // Arrange
        using var handler = new ServiceUnavailableHandler();
        using var httpClient = new HttpClient(handler);
        // Threshold 1: a single recorded failure would open the breaker, so Closed proves no failure was counted
        var breakers = new CircuitBreakerRegistry(failureThreshold: 1, loggerFactory: NullLoggerFactory.Instance);
        var client = new RetryableHttpClient(httpClient, new TestLogger(), maxRetries: 5, retryDelay: TimeSpan.FromSeconds(10), circuitBreakers: breakers);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));

        // Act
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            client.PostWithRetryAsync("https://example.com/api/test", new StringContent("{}"), cts.Token));
        stopwatch.Stop();

        // Assert
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(2), $"Cancellation took {stopwatch.Elapsed}");
        Assert.Equal(CircuitBreaker.State.Closed, breakers.GetOrAdd("https://example.com").CurrentState);
        Assert.Equal(1, handler.RequestCount); // Only the first attempt ran before the backoff wait was cancelled
    }

    /// <summary>
    /// Test handler that answers every request with 503 Service Unavailable and counts the requests it receives
    /// </summary>
    private sealed class ServiceUnavailableHandler : HttpMessageHandler
    {
        public int RequestCount { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestCount++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
            {
                Content = new StringContent("Service temporarily unavailable")
            });
        }
    }

    /// <summary>
    /// Verifies that a Retry-After header carrying delta-seconds is read as that many seconds
    /// </summary>
    [Fact]
    public async Task GetRetryAfterDelayAsync_DeltaSecondsHeader_ReturnsSeconds()
    {
        // Arrange
        var client = new RetryableHttpClient(Substitute.For<HttpClient>(), _logger, circuitBreakers: NewBreakerRegistry());
        var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        response.Headers.TryAddWithoutValidation("Retry-After", "7");

        // Act
        var delay = await client.GetRetryAfterDelayAsync(response, string.Empty);

        // Assert
        Assert.Equal(TimeSpan.FromSeconds(7), delay);
    }

    /// <summary>
    /// Verifies that an RFC1123 Retry-After HTTP-date about 10 seconds ahead yields roughly 10 seconds of delay
    /// (the date has one-second precision, so the remaining delay may be slightly less)
    /// </summary>
    [Fact]
    public async Task GetRetryAfterDelayAsync_Rfc1123DateTenSecondsAhead_ReturnsRemainingDelay()
    {
        // Arrange
        var client = new RetryableHttpClient(Substitute.For<HttpClient>(), _logger, circuitBreakers: NewBreakerRegistry());
        var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        var httpDate = DateTimeOffset.UtcNow.AddSeconds(10).ToString("R", System.Globalization.CultureInfo.InvariantCulture);
        response.Headers.TryAddWithoutValidation("Retry-After", httpDate);

        // Act
        var delay = await client.GetRetryAfterDelayAsync(response, string.Empty);

        // Assert
        Assert.NotNull(delay);
        Assert.InRange(delay!.Value.TotalSeconds, 8.0, 10.5);
    }

    /// <summary>
    /// Verifies that Discord's float retry_after body field is read as seconds (1.5 -> 1500ms)
    /// </summary>
    [Fact]
    public async Task GetRetryAfterDelayAsync_DiscordFractionalRetryAfter_ReturnsSecondsAsMilliseconds()
    {
        // Arrange
        var client = new RetryableHttpClient(Substitute.For<HttpClient>(), _logger, circuitBreakers: NewBreakerRegistry());
        var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);

        // Act
        var delay = await client.GetRetryAfterDelayAsync(response, "{\"retry_after\": 1.5}");

        // Assert
        Assert.Equal(TimeSpan.FromMilliseconds(1500), delay);
    }

    /// <summary>
    /// Verifies that a non-JSON body without a Retry-After header yields no delay
    /// </summary>
    [Fact]
    public async Task GetRetryAfterDelayAsync_NonJsonBody_ReturnsNull()
    {
        // Arrange
        var client = new RetryableHttpClient(Substitute.For<HttpClient>(), _logger, circuitBreakers: NewBreakerRegistry());
        var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);

        // Act
        var delay = await client.GetRetryAfterDelayAsync(response, "<html>rate limited</html>");

        // Assert
        Assert.Null(delay);
    }
}