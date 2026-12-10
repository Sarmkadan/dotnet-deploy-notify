#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =====================================================================

using System.Diagnostics;
using DotNetDeployNotify.Core;
using DotNetDeployNotify.Core.Exceptions;
using DotNetDeployNotify.Core.Models;
using DotNetDeployNotify.Integration;
using Microsoft.Extensions.Logging;

namespace DotNetDeployNotify.Services;

/// <summary>
/// Interface for dispatching notifications to webhook endpoints
/// </summary>
public interface IWebhookDispatcher
{
    /// <summary>
    /// Sends a notification to a webhook endpoint.
    /// </summary>
    /// <param name="config">The channel configuration.</param>
    /// <param name="notification">The deployment notification to send.</param>
    /// <returns>The result of the delivery attempt.</returns>
    Task<NotificationResult> SendToWebhookAsync(ChannelConfiguration config, DeploymentNotification notification);

    /// <summary>
    /// Sends raw payload to a webhook URL.
    /// </summary>
    /// <param name="webhookUrl">The URL of the webhook.</param>
    /// <param name="payload">The payload to send.</param>
    /// <param name="headers">Custom HTTP headers.</param>
    /// <param name="timeoutMs">Timeout in milliseconds.</param>
    /// <returns>The result of the delivery attempt.</returns>
    Task<NotificationResult> SendPayloadAsync(string webhookUrl, WebhookPayload payload, Dictionary<string, string> headers, int timeoutMs);

    /// <summary>
    /// Validates webhook connectivity.
    /// </summary>
    /// <param name="webhookUrl">The URL to test.</param>
    /// <param name="timeoutMs">Timeout in milliseconds.</param>
    /// <returns>True if the webhook is reachable, false otherwise.</returns>
    Task<bool> ValidateWebhookAsync(string webhookUrl, int timeoutMs);
}

/// <summary>
/// Implementation of webhook dispatcher using HttpClient
/// </summary>
public class WebhookDispatcher : IWebhookDispatcher
{
    private readonly HttpClient _httpClient;
    private readonly ILogger<WebhookDispatcher> _logger;
    private readonly IPayloadBuilder _payloadBuilder;

    /// <summary>Initializes the webhook dispatcher with dependencies</summary>
    public WebhookDispatcher(
        HttpClient httpClient,
        ILogger<WebhookDispatcher> logger,
        IPayloadBuilder payloadBuilder)
    {
        _httpClient = httpClient;
        _logger = logger;
        _payloadBuilder = payloadBuilder;
    }

    /// <summary>
    /// Sends a notification to the configured webhook endpoint
    /// </summary>
    public async Task<NotificationResult> SendToWebhookAsync(
        ChannelConfiguration config,
        DeploymentNotification notification)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(notification);
        var stopwatch = Stopwatch.StartNew();

        try
        {
            // Validate configuration
            if (!config.IsValid())
            {
                throw new ChannelConfigurationException(
                    "Channel configuration is invalid",
                    config.ChannelType,
                    config.Id);
            }

            // Build the appropriate payload based on channel type
            var payload = _payloadBuilder.BuildPayload(notification, config);

            if (!payload.IsValid())
            {
                throw new NotificationException("Payload validation failed");
            }

            // Send the webhook
            var result = await SendPayloadAsync(
                config.WebhookUrl,
                payload,
                config.CustomHeaders,
                config.TimeoutMs);

            // Treat 401 Unauthorized as a hard failure — credentials are invalid and retrying won't help
            if (result.HttpStatusCode == 401)
            {
                throw new NotificationDeliveryException(
                    $"Authentication failed (401 Unauthorized) for {config.ChannelType}: " +
                    "the token or webhook URL may have been revoked. Verify your credentials.",
                    config.ChannelType,
                    401);
            }

            stopwatch.Stop();
            result.DurationMs = stopwatch.ElapsedMilliseconds;
            result.ConfigurationId = config.Id;
            result.Channel = config.ChannelType;

            _logger.LogInformation(
                "Webhook sent to {Channel} for {Project} v{Version}: {Status}",
                config.ChannelType,
                notification.ProjectName,
                notification.Version,
                result.Status);

            return result;
        }
        catch (Exception ex)
        {
            stopwatch.Stop();
            _logger.LogError(
                ex,
                "Failed to send webhook to {Channel} for {Project}",
                config.ChannelType,
                notification.ProjectName);

            return NotificationResult.CreateFailure(
                notification.Id,
                config.ChannelType,
                config.Id,
                ex.Message,
                ex.GetType().Name);
        }
    }

    /// <summary>
    /// Sends a raw JSON payload to a webhook URL with retry logic
    /// </summary>
    public async Task<NotificationResult> SendPayloadAsync(
        string webhookUrl,
        WebhookPayload payload,
        Dictionary<string, string> headers,
        int timeoutMs)
    {
        ArgumentException.ThrowIfNullOrEmpty(webhookUrl);
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentNullException.ThrowIfNull(headers);
        var targetHost = Uri.TryCreate(webhookUrl, UriKind.Absolute, out var webhookUri)
            ? webhookUri.Host
            : "invalid-host";

        try
        {
            var stopwatch = Stopwatch.StartNew();

            using var request = new HttpRequestMessage(HttpMethod.Post, webhookUrl)
            {
                Content = new StringContent(
                    payload.ToJson(),
                    System.Text.Encoding.UTF8,
                    "application/json")
            };

            // Content-* headers describe the body; everything else (Authorization, X-Api-Key,
            // User-Agent, custom signatures) is a request header
            foreach (var header in headers)
            {
                if (header.Key.StartsWith("Content-", StringComparison.OrdinalIgnoreCase))
                {
                    if (!request.Content.Headers.Contains(header.Key))
                    {
                        request.Content.Headers.TryAddWithoutValidation(header.Key, header.Value);
                    }
                }
                else
                {
                    request.Headers.TryAddWithoutValidation(header.Key, header.Value);
                }
            }

            // Create a timeout token
            using var cts = new CancellationTokenSource(timeoutMs);

            // Send the POST request
            _logger.LogDebug(
                "Sending webhook to {TargetHost}, attempt {AttemptNumber}",
                targetHost,
                1);

            using var response = await _httpClient.SendAsync(request, cts.Token);
            var responseContent = await response.Content.ReadAsStringAsync();

            if (response.IsSuccessStatusCode)
            {
                _logger.LogInformation(
                    "Webhook dispatched successfully to {TargetHost} in {ElapsedMs}ms",
                    targetHost,
                    stopwatch.ElapsedMilliseconds);
            }
            else
            {
                _logger.LogWarning(
                    "Webhook dispatch to {TargetHost} returned HTTP status {StatusCode}",
                    targetHost,
                    (int)response.StatusCode);
            }

            // Convert HttpResponse to NotificationResult using unified mapping
            var httpResponse = new HttpResponse<string>
            {
                IsSuccessful = response.IsSuccessStatusCode,
                StatusCode = (int)response.StatusCode,
                Content = responseContent,
                ErrorMessage = response.IsSuccessStatusCode ? null : responseContent,
                ElapsedTime = stopwatch.Elapsed
            };

            // ConfigurationId is non-empty by contract; SendToWebhookAsync overwrites it with the real config Id
            return httpResponse.ToNotificationResult(payload.EventId, NotificationChannel.Webhook, NotificationChannel.Webhook.ToString());
        }
        catch (OperationCanceledException ex)
        {
            _logger.LogWarning(ex, "Webhook request to {TargetHost} timed out after {TimeoutMs}ms", targetHost, timeoutMs);
            var timeoutResult = new NotificationResult
            {
                NotificationId = payload.EventId,
                Status = DeliveryStatus.Timeout,
                ErrorMessage = "Webhook request timed out",
                AttemptedAt = DateTime.UtcNow,
                DurationMs = timeoutMs
            };
            return timeoutResult;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Exception sending webhook to {TargetHost}", targetHost);
            var errorResult = new NotificationResult
            {
                NotificationId = payload.EventId,
                Status = DeliveryStatus.Failed,
                ErrorMessage = ex.Message,
                ExceptionType = ex.GetType().Name,
                AttemptedAt = DateTime.UtcNow,
                DurationMs = 0
            };
            return errorResult;
        }
    }

    /// <summary>
    /// Tests webhook connectivity with a simple health check
    /// </summary>
    public async Task<bool> ValidateWebhookAsync(string webhookUrl, int timeoutMs)
    {
        var targetHost = Uri.TryCreate(webhookUrl, UriKind.Absolute, out var webhookUri)
            ? webhookUri.Host
            : "invalid-host";

        try
        {
            var testPayload = new WebhookPayload
            {
                EventType = "health_check",
                Data = new WebhookData
                {
                    ProjectName = "health-check",
                    Version = "1.0.0",
                    Status = "test"
                }
            };

            var result = await SendPayloadAsync(
                webhookUrl,
                testPayload,
                new Dictionary<string, string>(),
                timeoutMs);

            return result.IsSuccessful;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Webhook validation failed for {TargetHost}", targetHost);
            return false;
        }
    }
}
