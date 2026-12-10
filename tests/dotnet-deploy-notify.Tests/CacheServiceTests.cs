// Copyright (c) 2024
// SPDX-License-Identifier: MIT

using System;
using System.Threading.Tasks;
using DotNetDeployNotify.Caching;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DotNetDeployNotify.Tests;

public class CacheServiceTests
{
    private static readonly TimeSpan SweepInterval = TimeSpan.FromMilliseconds(10);

    [Fact]
    public async Task Sweep_RemovesExpiredEntry_WhenNeverRead()
    {
        // Arrange
        using var cache = new MemoryCacheService(NullLogger<MemoryCacheService>.Instance, SweepInterval);
        cache.Set("live", "keep", TimeSpan.FromMinutes(1));
        cache.Set("short-lived", 1, TimeSpan.FromMilliseconds(300));
        Assert.Equal(2, cache.Count);

        // Act
        var swept = await WaitForAsync(() => cache.Count == 1, TimeSpan.FromSeconds(5));

        // Assert
        Assert.True(swept);
        Assert.Equal("keep", cache.Get<string>("live"));
    }

    [Fact]
    public async Task Dispose_StopsSweepLoop_ExpiredEntriesAreNotRemoved()
    {
        // Arrange
        var cache = new MemoryCacheService(NullLogger<MemoryCacheService>.Instance, SweepInterval);
        cache.Dispose();
        cache.Set("stale", 1, TimeSpan.FromMilliseconds(1));

        // Act: many sweep intervals pass; a running loop would have removed the entry by now
        await Task.Delay(200);

        // Assert
        Assert.Equal(1, cache.Count);
    }

    [Fact]
    public void Dispose_CalledTwice_DoesNotThrow()
    {
        // Arrange
        var cache = new MemoryCacheService(NullLogger<MemoryCacheService>.Instance, SweepInterval);

        // Act
        var exception = Record.Exception(() =>
        {
            cache.Dispose();
            cache.Dispose();
        });

        // Assert
        Assert.Null(exception);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Set_NullOrEmptyKey_ThrowsArgumentException(string? key)
    {
        // Arrange
        using var cache = new MemoryCacheService(NullLogger<MemoryCacheService>.Instance, SweepInterval);

        // Act & Assert
        Assert.ThrowsAny<ArgumentException>(() => cache.Set(key!, 1));
        Assert.Equal(0, cache.Count);
    }

    private static async Task<bool> WaitForAsync(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (condition())
            {
                return true;
            }

            await Task.Delay(10);
        }

        return condition();
    }
}
