#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using DotNetDeployNotify.Utilities;
using FluentAssertions;
using Xunit;

namespace DotNetDeployNotify.Tests;

/// <summary>
/// Tests for UrlRedactor, which strips webhook credentials from URLs before they reach logs
/// </summary>
public class UrlRedactorTests
{
    [Fact]
    public void ForLog_SlackHooksUrl_KeepsHostAndElidesTokenPath()
    {
        // Arrange
        const string url = "https://hooks.slack.com/services/T00000000/B00000000/XXXXSECRETTOKENXXXX";

        // Act
        var result = UrlRedactor.ForLog(url);

        // Assert
        result.Should().Be("https://hooks.slack.com/...");
        result.Should().NotContain("SECRETTOKEN");
    }

    [Fact]
    public void ForLog_TelegramBotUrl_RemovesBotTokenFromPath()
    {
        // Arrange
        const string url = "https://api.telegram.org/bot123456:ABC-def_SECRETTOKEN/sendMessage";

        // Act
        var result = UrlRedactor.ForLog(url);

        // Assert
        result.Should().Be("https://api.telegram.org/...");
        result.Should().NotContain("SECRETTOKEN");
        result.Should().NotContain("bot123456");
    }

    [Fact]
    public void ForLog_InvalidUrl_ReturnsPlaceholderWithoutEchoingInput()
    {
        // Arrange: no scheme, so it is not an absolute URI, but it still carries a token-like value
        const string url = "hooks.slack.com/services/SECRETTOKEN";

        // Act
        var result = UrlRedactor.ForLog(url);

        // Assert
        result.Should().Be("[invalid url]");
        result.Should().NotContain("SECRETTOKEN");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ForLog_NullOrWhitespace_ReturnsPlaceholder(string? url)
    {
        // Act
        var result = UrlRedactor.ForLog(url);

        // Assert
        result.Should().Be("[invalid url]");
    }

    [Fact]
    public void ForLog_RootPathWithPortUserInfoAndQuery_KeepsSchemeHostAndPortOnly()
    {
        // Arrange
        const string url = "https://user:SECRETPASS@example.com:8443/?key=SECRETQUERY";

        // Act
        var result = UrlRedactor.ForLog(url);

        // Assert
        result.Should().Be("https://example.com:8443");
        result.Should().NotContain("SECRET");
    }
}
