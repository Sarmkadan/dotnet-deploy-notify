#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using DotNetDeployNotify.Core;
using DotNetDeployNotify.Core.Models;
using DotNetDeployNotify.Persistence;
using FluentAssertions;
using Xunit;
using Environment = DotNetDeployNotify.Core.Environment;

namespace DotNetDeployNotify.Tests;

/// <summary>
/// Contains tests for <see cref="JsonFileDeploymentHistoryRepository"/> retention, corrupt-file recovery and concurrent writes.
/// </summary>
public sealed class JsonFileDeploymentHistoryRepositoryTests : IDisposable
{
    private readonly string _directory;
    private readonly string _filePath;

    /// <summary>
    /// Initializes a new instance of the <see cref="JsonFileDeploymentHistoryRepositoryTests"/> class with a fresh temp directory.
    /// </summary>
    public JsonFileDeploymentHistoryRepositoryTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "dotnet-deploy-notify-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
        _filePath = Path.Combine(_directory, "history.json");
    }

    /// <summary>
    /// Removes the temp directory created for the test.
    /// </summary>
    public void Dispose()
    {
        if (Directory.Exists(_directory))
            Directory.Delete(_directory, recursive: true);
    }

    /// <summary>
    /// Tests that AddAsync keeps only the newest <c>maxEntries</c> records by DeployedAt, regardless of insertion order.
    /// </summary>
    /// <returns>A <see cref="Task"/> representing the asynchronous operation.</returns>
    [Fact]
    public async Task AddAsync_WithMaxEntries_KeepsNewestEntries()
    {
        var repository = new JsonFileDeploymentHistoryRepository(_filePath, maxEntries: 3);
        var baseTime = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        // Insert out of chronological order so trimming must sort by DeployedAt, not by position.
        var offsetsInMinutes = new[] { 5, 1, 4, 0, 3, 2 };
        foreach (var offset in offsetsInMinutes)
            await repository.AddAsync(CreateEntry($"v{offset}", baseTime.AddMinutes(offset)));

        var stored = await repository.GetAllAsync();

        stored.Should().HaveCount(3);
        stored.Select(e => e.Version).Should().BeEquivalentTo(new[] { "v5", "v4", "v3" });
    }

    /// <summary>
    /// Tests that AddAsync keeps every entry when no retention limit is configured.
    /// </summary>
    /// <returns>A <see cref="Task"/> representing the asynchronous operation.</returns>
    [Fact]
    public async Task AddAsync_WithoutMaxEntries_KeepsAllEntries()
    {
        var repository = new JsonFileDeploymentHistoryRepository(_filePath);
        var baseTime = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        for (var i = 0; i < 5; i++)
            await repository.AddAsync(CreateEntry($"v{i}", baseTime.AddMinutes(i)));

        var stored = await repository.GetAllAsync();

        stored.Should().HaveCount(5);
    }

    /// <summary>
    /// Tests that the constructor rejects a retention limit below one.
    /// </summary>
    [Fact]
    public void Constructor_WithNonPositiveMaxEntries_ThrowsArgumentOutOfRangeException()
    {
        Action act = () => _ = new JsonFileDeploymentHistoryRepository(_filePath, maxEntries: 0);

        act.Should().Throw<ArgumentOutOfRangeException>().WithParameterName("maxEntries");
    }

    /// <summary>
    /// Tests that a corrupt history file is moved aside, preserved byte-for-byte, and replaced by a working file.
    /// </summary>
    /// <returns>A <see cref="Task"/> representing the asynchronous operation.</returns>
    [Fact]
    public async Task AddAsync_WithCorruptFile_MovesFileAsideAndStartsEmpty()
    {
        const string corruptContent = "[{\"Id\": \"truncated";
        await File.WriteAllTextAsync(_filePath, corruptContent);
        var repository = new JsonFileDeploymentHistoryRepository(_filePath);

        await repository.AddAsync(CreateEntry("v1", DateTime.UtcNow));

        var stored = await repository.GetAllAsync();
        stored.Should().ContainSingle().Which.Version.Should().Be("v1");

        var preserved = Directory.GetFiles(_directory, "history.json.corrupt-*");
        preserved.Should().ContainSingle();
        (await File.ReadAllTextAsync(preserved[0])).Should().Be(corruptContent);
    }

    /// <summary>
    /// Tests that 50 concurrent AddAsync calls on one instance all persist without losing entries.
    /// </summary>
    /// <returns>A <see cref="Task"/> representing the asynchronous operation.</returns>
    [Fact]
    public async Task AddAsync_WithConcurrentCalls_PersistsEveryEntry()
    {
        var repository = new JsonFileDeploymentHistoryRepository(_filePath);
        var entries = Enumerable.Range(0, 50)
            .Select(i => CreateEntry($"v{i}", DateTime.UtcNow.AddSeconds(i)))
            .ToList();

        await Task.WhenAll(entries.Select(e => repository.AddAsync(e)));

        var stored = await repository.GetAllAsync();
        stored.Should().HaveCount(50);
        stored.Select(e => e.Id).Should().BeEquivalentTo(entries.Select(e => e.Id));
    }

    private static DeploymentHistoryEntry CreateEntry(string version, DateTime deployedAt)
    {
        return new DeploymentHistoryEntry
        {
            ProjectName = "MyApp",
            Version = version,
            FinalStatus = BuildStatus.Success,
            TargetEnvironment = Environment.Production,
            BranchName = "main",
            CommitHash = "abc123",
            CommitAuthor = "tester",
            DeployedAt = deployedAt,
        };
    }
}
