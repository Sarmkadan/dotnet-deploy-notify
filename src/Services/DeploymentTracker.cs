#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace DotNetDeployNotify.Services;

/// <summary>
/// Tracks deployment lifecycle events and maintains deployment state.
/// </summary>
public sealed class DeploymentTracker : IDisposable
{
    private readonly ILogger<DeploymentTracker> _logger;
    private readonly TimeProvider _timeProvider;
    private readonly ConcurrentDictionary<string, DeploymentRecord> _deployments = new();
    private bool _disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="DeploymentTracker"/> class.
    /// </summary>
    /// <param name="logger">Logger instance.</param>
    /// <param name="timeProvider">Clock used for all timestamps; <c>null</c> uses <see cref="TimeProvider.System"/>.</param>
    public DeploymentTracker(ILogger<DeploymentTracker> logger, TimeProvider? timeProvider = null)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <summary>
    /// Begins tracking a new deployment.
    /// </summary>
    /// <param name="deploymentId">Unique deployment identifier.</param>
    /// <param name="environment">Target environment name.</param>
    /// <param name="version">Version being deployed.</param>
    /// <returns>The created deployment record.</returns>
    public DeploymentRecord StartTracking(string deploymentId, string environment, string version)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(deploymentId);
        ArgumentException.ThrowIfNullOrWhiteSpace(environment);

        var record = new DeploymentRecord
        {
            DeploymentId = deploymentId,
            Environment = environment,
            Version = version,
            Status = DeploymentStatus.InProgress,
            StartedAt = _timeProvider.GetUtcNow()
        };

        if (!_deployments.TryAdd(deploymentId, record))
        {
            _logger.LogWarning("Deployment {DeploymentId} is already being tracked", deploymentId);
            throw new InvalidOperationException($"Deployment '{deploymentId}' is already tracked.");
        }

        _logger.LogInformation("Started tracking deployment {DeploymentId} to {Environment} (v{Version})",
            deploymentId, environment, version);
        return record;
    }

    /// <summary>
    /// Marks a deployment as completed successfully.
    /// </summary>
    /// <param name="deploymentId">The deployment identifier.</param>
    /// <returns><c>true</c> if the deployment was <see cref="DeploymentStatus.InProgress"/> and is now completed; otherwise <c>false</c>.</returns>
    public bool MarkCompleted(string deploymentId)
    {
        var now = _timeProvider.GetUtcNow();
        var updated = Transition(deploymentId, "complete",
            r => r.Status == DeploymentStatus.InProgress
                ? r with { Status = DeploymentStatus.Completed, CompletedAt = now }
                : null);
        if (updated is null)
            return false;

        _logger.LogInformation("Deployment {DeploymentId} completed in {Duration}",
            deploymentId, updated.CompletedAt - updated.StartedAt);
        return true;
    }

    /// <summary>
    /// Marks a deployment as failed with an error message.
    /// </summary>
    /// <param name="deploymentId">The deployment identifier.</param>
    /// <param name="error">Error description.</param>
    /// <returns><c>true</c> if the deployment was <see cref="DeploymentStatus.InProgress"/> and is now failed; otherwise <c>false</c>.</returns>
    public bool MarkFailed(string deploymentId, string error)
    {
        var now = _timeProvider.GetUtcNow();
        var updated = Transition(deploymentId, "fail",
            r => r.Status == DeploymentStatus.InProgress
                ? r with { Status = DeploymentStatus.Failed, CompletedAt = now, ErrorMessage = error }
                : null);
        if (updated is null)
            return false;

        _logger.LogError("Deployment {DeploymentId} failed: {Error}", deploymentId, error);
        return true;
    }

    /// <summary>
    /// Marks a deployment as rolled back. Only <see cref="DeploymentStatus.InProgress"/> or
    /// <see cref="DeploymentStatus.Failed"/> deployments can be rolled back.
    /// </summary>
    /// <param name="deploymentId">The deployment identifier.</param>
    /// <param name="reason">Optional explanation for the rollback; stored on the record.</param>
    /// <returns><c>true</c> if the transition happened; <c>false</c> if the deployment is unknown or in another status.</returns>
    public bool MarkRolledBack(string deploymentId, string? reason)
    {
        var now = _timeProvider.GetUtcNow();
        var updated = Transition(deploymentId, "roll back",
            r => r.Status is DeploymentStatus.InProgress or DeploymentStatus.Failed
                ? r with { Status = DeploymentStatus.RolledBack, CompletedAt = now, RollbackReason = reason }
                : null);
        if (updated is null)
            return false;

        _logger.LogWarning("Deployment {DeploymentId} rolled back: {Reason}", deploymentId, reason ?? "(no reason given)");
        return true;
    }

    /// <summary>
    /// Removes finished deployments whose <see cref="DeploymentRecord.CompletedAt"/> is earlier than
    /// the current time minus <paramref name="olderThan"/>. In-progress deployments are never removed.
    /// </summary>
    /// <param name="olderThan">Minimum age since completion; must not be negative.</param>
    /// <returns>The number of records removed.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="olderThan"/> is negative.</exception>
    public int PruneCompleted(TimeSpan olderThan)
    {
        if (olderThan < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(olderThan), "Age threshold must not be negative.");

        var cutoff = _timeProvider.GetUtcNow() - olderThan;
        var removed = 0;
        foreach (var (id, record) in _deployments)
        {
            if (record.Status != DeploymentStatus.InProgress
                && record.CompletedAt is { } completedAt
                && completedAt < cutoff
                && _deployments.TryRemove(new KeyValuePair<string, DeploymentRecord>(id, record)))
            {
                removed++;
            }
        }

        if (removed > 0)
            _logger.LogInformation("Pruned {Count} finished deployments older than {OlderThan}", removed, olderThan);
        return removed;
    }

    /// <summary>
    /// Atomically applies a state transition to a record using compare-and-swap, retrying if the record
    /// changed concurrently. Returns the updated record, or <c>null</c> if the id is unknown or the
    /// transition is not allowed from the current status.
    /// </summary>
    private DeploymentRecord? Transition(string deploymentId, string operation,
        Func<DeploymentRecord, DeploymentRecord?> transition)
    {
        while (true)
        {
            if (!_deployments.TryGetValue(deploymentId, out var current))
            {
                _logger.LogWarning("Cannot {Operation} unknown deployment {DeploymentId}", operation, deploymentId);
                return null;
            }

            var next = transition(current);
            if (next is null)
            {
                _logger.LogWarning("Cannot {Operation} deployment {DeploymentId} from status {Status}",
                    operation, deploymentId, current.Status);
                return null;
            }

            if (_deployments.TryUpdate(deploymentId, next, current))
                return next;
        }
    }

    /// <summary>
    /// Returns the current record for a tracked deployment.
    /// </summary>
    /// <param name="deploymentId">The deployment identifier.</param>
    /// <returns>The deployment record, or null if not found.</returns>
    public DeploymentRecord? GetDeployment(string deploymentId)
    {
        _deployments.TryGetValue(deploymentId, out var record);
        return record;
    }

    /// <summary>
    /// Lists all deployments matching the given status.
    /// </summary>
    /// <param name="status">Filter by status, or null for all.</param>
    /// <returns>Matching deployment records.</returns>
    public IReadOnlyList<DeploymentRecord> ListDeployments(DeploymentStatus? status = null)
    {
        var query = _deployments.Values.AsEnumerable();
        if (status.HasValue)
            query = query.Where(d => d.Status == status.Value);
        return query.OrderByDescending(d => d.StartedAt).ToList().AsReadOnly();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (!_disposed)
        {
            _deployments.Clear();
            _disposed = true;
        }
    }
}

/// <summary>
/// Represents the state of a tracked deployment.
/// </summary>
public sealed record DeploymentRecord
{
    /// <summary>Unique deployment identifier.</summary>
    public required string DeploymentId { get; init; }

    /// <summary>Target environment.</summary>
    public required string Environment { get; init; }

    /// <summary>Version being deployed.</summary>
    public string? Version { get; init; }

    /// <summary>Current deployment status.</summary>
    public DeploymentStatus Status { get; init; }

    /// <summary>When the deployment started.</summary>
    public DateTimeOffset StartedAt { get; init; }

    /// <summary>When the deployment finished (success, failure or rollback); null while in progress.</summary>
    public DateTimeOffset? CompletedAt { get; init; }

    /// <summary>Error message if failed.</summary>
    public string? ErrorMessage { get; init; }

    /// <summary>Reason supplied when the deployment was rolled back; null if none was given.</summary>
    public string? RollbackReason { get; init; }
}

/// <summary>
/// Possible states of a deployment.
/// </summary>
public enum DeploymentStatus
{
    /// <summary>Deployment is in progress.</summary>
    InProgress,

    /// <summary>Deployment completed successfully.</summary>
    Completed,

    /// <summary>Deployment failed.</summary>
    Failed,

    /// <summary>Deployment was rolled back.</summary>
    RolledBack
}
