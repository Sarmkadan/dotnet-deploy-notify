#nullable enable

// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using System.Net.Http;
using System.Text.Json;
using DotNetDeployNotify.Core;
using DotNetDeployNotify.Core.Models;
using DotNetDeployNotify.Integration;
using DotNetDeployNotify.Validation;
using FluentAssertions;
using Xunit;

namespace DotNetDeployNotify.Tests;

/// <summary>
/// Unit tests for <see cref="HttpRequestBuilder"/> covering malformed and edge-case inputs.
/// </summary>
public class HttpRequestBuilderTests
{
    private const string ApiUrl = "https://example.com/api";

    private static readonly HttpRequestOptionsKey<TimeSpan> TimeoutKey = new("RequestTimeout");

    private static DeploymentNotification CreateNotification() => new()
    {
        ProjectName = "dotnet-deploy-notify",
        Version = "1.2.3",
        Status = BuildStatus.DeploymentSuccess,
        Message = "Rolled out to production",
        BuildUrl = "https://ci.example.com/builds/42",
        Metadata = new Dictionary<string, object> { ["chatId"] = "-100123" }
    };

    #region Base URL validation

    [Fact]
    public void Constructor_WithNullMethod_ThrowsArgumentNullException()
    {
        var act = () => new HttpRequestBuilder(null!, ApiUrl);

        act.Should().Throw<ArgumentNullException>().Which.ParamName.Should().Be("method");
    }

    [Fact]
    public void Constructor_WithNullUrl_ThrowsArgumentNullException()
    {
        var act = () => new HttpRequestBuilder(HttpMethod.Get, null!);

        act.Should().Throw<ArgumentNullException>().Which.ParamName.Should().Be("url");
    }

    [Fact]
    public void Constructor_WithEmptyUrl_ThrowsArgumentException()
    {
        var act = () => new HttpRequestBuilder(HttpMethod.Get, string.Empty);

        act.Should().Throw<ArgumentException>().Which.ParamName.Should().Be("url");
    }

    [Theory]
    [InlineData("   ")]
    [InlineData("\t")]
    [InlineData("not a url")]
    [InlineData("/relative/path")]
    [InlineData("example.com/api")]
    public void Constructor_WithNonAbsoluteUrl_ThrowsValidationFailedException(string url)
    {
        var act = () => new HttpRequestBuilder(HttpMethod.Get, url);

        act.Should().Throw<ValidationFailedException>()
            .Which.ParamName.Should().Be("url");
    }

    [Theory]
    [InlineData("ftp://example.com/file")]
    [InlineData("file:///etc/hosts")]
    [InlineData("ws://example.com/socket")]
    public void Constructor_WithNonHttpScheme_ThrowsValidationFailedException(string url)
    {
        var act = () => new HttpRequestBuilder(HttpMethod.Get, url);

        act.Should().Throw<ValidationFailedException>();
    }

    [Fact]
    public void Constructor_WithInvalidUrl_DoesNotEchoUrlInMessage()
    {
        // Webhook URLs can carry secrets such as Telegram bot tokens; the exception must not leak them.
        const string secretUrl = "bot123:SECRET-TOKEN/sendMessage";

        var act = () => new HttpRequestBuilder(HttpMethod.Post, secretUrl);

        act.Should().Throw<ValidationFailedException>()
            .Which.Message.Should().NotContain("SECRET-TOKEN")
            .And.NotContain("bot123");
    }

    [Fact]
    public void Constructor_WithHttpUrl_Succeeds()
    {
        var builder = new HttpRequestBuilder(HttpMethod.Get, "http://localhost:8080/health");

        var request = builder.Build();

        request.RequestUri.Should().Be(new Uri("http://localhost:8080/health"));
    }

    #endregion

    #region Header resolution

    [Fact]
    public void AddHeader_WithCaseInsensitiveDuplicate_LastValueWins()
    {
        var builder = new HttpRequestBuilder(HttpMethod.Get, ApiUrl);

        builder.AddHeader("Content-Type", "application/json");
        builder.AddHeader("content-type", "application/xml");

        var request = builder.Build();
        request.Content.Should().NotBeNull();
        request.Content!.Headers.GetValues("CONTENT-TYPE").Should().ContainSingle().Which.Should().Be("application/xml");
    }

    [Fact]
    public void AddHeader_WithContentTypeAndJsonBody_ContentTypeOverridesDefault()
    {
        var request = new HttpRequestBuilder(HttpMethod.Post, ApiUrl)
            .AddJsonContent("{\"a\":1}")
            .AddHeader("content-type", "text/plain")
            .Build();

        request.Content!.Headers.GetValues("Content-Type").Should().ContainSingle().Which.Should().StartWith("text/plain");
    }

    [Fact]
    public void AddHeader_WithContentTypeAndNoBody_CarriesTypeOnEmptyBody()
    {
        var request = new HttpRequestBuilder(HttpMethod.Post, ApiUrl)
            .AddHeader("Content-Type", "application/json")
            .Build();

        request.Content.Should().NotBeNull();
        request.Content!.Headers.ContentType!.MediaType.Should().Be("application/json");
        request.Content.ReadAsByteArrayAsync().Result.Should().BeEmpty();
    }

    [Fact]
    public void AddHeader_WithMixedCaseRepeats_KeepsSingleLastValue()
    {
        var builder = new HttpRequestBuilder(HttpMethod.Get, ApiUrl);

        builder.AddHeader("X-Custom-Header", "value1");
        builder.AddHeader("x-custom-header", "value2");
        builder.AddHeader("X-Custom-Header", "value3");

        var request = builder.Build();
        request.Headers.TryGetValues("x-custom-header", out var values).Should().BeTrue();
        values!.Should().ContainSingle().Which.Should().Be("value3");
    }

    [Fact]
    public void AddHeader_WithCaseInsensitiveDuplicate_ResultIsSameAcrossBuilds()
    {
        var builder = new HttpRequestBuilder(HttpMethod.Get, ApiUrl);
        builder.AddHeader("Accept", "text/html");
        builder.AddHeader("accept", "application/json");

        var first = builder.Build();
        var second = builder.Build();

        first.Headers.GetValues("Accept").Should().Equal("application/json");
        second.Headers.GetValues("Accept").Should().Equal("application/json");
    }

    [Fact]
    public void Build_WithDistinctHeaders_AddsEachHeader()
    {
        var builder = new HttpRequestBuilder(HttpMethod.Get, ApiUrl)
            .AddHeader("X-Trace-Id", "abc")
            .AddHeader("X-Channel", "slack");

        var request = builder.Build();

        request.Headers.GetValues("X-Trace-Id").Should().Equal("abc");
        request.Headers.GetValues("X-Channel").Should().Equal("slack");
    }

    [Fact]
    public void AddHeader_WithEmptyName_ThrowsArgumentException()
    {
        var builder = new HttpRequestBuilder(HttpMethod.Get, ApiUrl);

        var act = () => builder.AddHeader(string.Empty, "value");

        act.Should().Throw<ArgumentException>().Which.ParamName.Should().Be("name");
    }

    [Fact]
    public void AddHeader_WithEmptyValue_ThrowsArgumentException()
    {
        var builder = new HttpRequestBuilder(HttpMethod.Get, ApiUrl);

        var act = () => builder.AddHeader("X-Name", string.Empty);

        act.Should().Throw<ArgumentException>().Which.ParamName.Should().Be("value");
    }

    #endregion

    #region Payload serialization per channel

    [Theory]
    [InlineData(NotificationChannel.Slack, "https://hooks.slack.com/services/T00/B00/XXXX")]
    [InlineData(NotificationChannel.Discord, "https://discord.com/api/webhooks/123/ABC")]
    [InlineData(NotificationChannel.Telegram, "https://api.telegram.org/bot123:ABC/sendMessage")]
    public void AddJsonContent_WithChannelPayload_ProducesValidJsonWithJsonContentType(
        NotificationChannel channel, string url)
    {
        var payload = WebhookPayloadBuilderFactory.CreateBuilder(channel)
            .BuildPayload(CreateNotification());

        var request = new HttpRequestBuilder(HttpMethod.Post, url)
            .AddJsonContent(payload)
            .Build();

        request.Content.Should().NotBeNull();
        request.Content!.Headers.ContentType.Should().NotBeNull();
        request.Content.Headers.ContentType!.MediaType.Should().Be("application/json");
        request.Content.Headers.ContentType.CharSet.Should().Be("utf-8");

        var body = request.Content.ReadAsStringAsync().Result;
        body.Should().Be(payload);
        using var document = JsonDocument.Parse(body);
        document.RootElement.ValueKind.Should().Be(JsonValueKind.Object);
    }

    [Fact]
    public void AddJsonContent_WithSlackPayload_HasTextAndAttachments()
    {
        var payload = new SlackWebhookPayloadBuilder().BuildPayload(CreateNotification());

        var request = new HttpRequestBuilder(HttpMethod.Post, "https://hooks.slack.com/services/T00/B00/XXXX")
            .AddJsonContent(payload)
            .Build();

        using var document = JsonDocument.Parse(request.Content!.ReadAsStringAsync().Result);
        document.RootElement.TryGetProperty("text", out var text).Should().BeTrue();
        text.ValueKind.Should().Be(JsonValueKind.String);
        document.RootElement.TryGetProperty("attachments", out var attachments).Should().BeTrue();
        attachments.ValueKind.Should().Be(JsonValueKind.Array);
    }

    [Fact]
    public void AddJsonContent_WithDiscordPayload_HasEmbedsArray()
    {
        var payload = new DiscordWebhookPayloadBuilder().BuildPayload(CreateNotification());

        var request = new HttpRequestBuilder(HttpMethod.Post, "https://discord.com/api/webhooks/123/ABC")
            .AddJsonContent(payload)
            .Build();

        using var document = JsonDocument.Parse(request.Content!.ReadAsStringAsync().Result);
        document.RootElement.TryGetProperty("embeds", out var embeds).Should().BeTrue();
        embeds.ValueKind.Should().Be(JsonValueKind.Array);
        embeds.GetArrayLength().Should().BeGreaterThan(0);
    }

    [Fact]
    public void AddJsonContent_WithTelegramPayload_HasChatIdTextAndParseMode()
    {
        var payload = new TelegramWebhookPayloadBuilder().BuildPayload(CreateNotification());

        var request = new HttpRequestBuilder(HttpMethod.Post, "https://api.telegram.org/bot123:ABC/sendMessage")
            .AddJsonContent(payload)
            .Build();

        using var document = JsonDocument.Parse(request.Content!.ReadAsStringAsync().Result);
        document.RootElement.GetProperty("chat_id").GetString().Should().Be("-100123");
        document.RootElement.GetProperty("text").GetString().Should().NotBeNullOrWhiteSpace();
        document.RootElement.GetProperty("parse_mode").GetString().Should().Be("Markdown");
    }

    [Fact]
    public void AddJsonContent_WithSpecialCharacters_RoundTripsExactly()
    {
        const string json = "{\"text\":\"quote \\\" backslash \\\\ newline \\n emoji ✅\"}";

        var request = new HttpRequestBuilder(HttpMethod.Post, ApiUrl)
            .AddJsonContent(json)
            .Build();

        request.Content!.ReadAsStringAsync().Result.Should().Be(json);
    }

    #endregion

    #region Reuse across Build() calls and query escaping

    [Fact]
    public void Build_CalledRepeatedly_ReturnsIndependentMessages()
    {
        var builder = new HttpRequestBuilder(HttpMethod.Post, ApiUrl)
            .AddHeader("Accept", "application/json")
            .AddJsonContent("{\"a\":1}");

        var first = builder.Build();
        var second = builder.Build();
        var third = builder.Build();

        first.Should().NotBeSameAs(second);
        second.Should().NotBeSameAs(third);
        first.Headers.GetValues("Accept").Should().ContainSingle();
        third.Headers.GetValues("Accept").Should().ContainSingle();
    }

    [Fact]
    public void Build_CalledRepeatedly_ProducesIdenticalRequestAndBody()
    {
        var builder = new HttpRequestBuilder(HttpMethod.Post, ApiUrl)
            .AddJsonContent("{\"a\":1}");

        var first = builder.Build();
        var second = builder.Build();

        second.RequestUri.Should().Be(first.RequestUri);
        second.Method.Should().Be(HttpMethod.Post);
        second.Content!.ReadAsStringAsync().Result.Should().Be("{\"a\":1}");
        first.Content!.ReadAsStringAsync().Result.Should().Be("{\"a\":1}");
    }

    [Fact]
    public void Build_CalledRepeatedly_DoesNotDoubleEncodeQueryString()
    {
        var builder = new HttpRequestBuilder(HttpMethod.Get, "https://example.com/api?key=value&foo=bar");

        var uris = Enumerable.Range(0, 3)
            .Select(_ => builder.Build().RequestUri!.AbsoluteUri)
            .ToList();

        uris.Should().AllBe("https://example.com/api?key=value&foo=bar");
    }

    [Fact]
    public void Build_CalledRepeatedly_EncodesSpacesOnceAndKeepsExistingEscapes()
    {
        var builder = new HttpRequestBuilder(HttpMethod.Get, "https://example.com/api?name=John Doe&city=New%20York");

        var first = builder.Build().RequestUri!;
        var second = builder.Build().RequestUri!;

        first.Query.Should().Be("?name=John%20Doe&city=New%20York");
        second.AbsoluteUri.Should().Be(first.AbsoluteUri);
        second.AbsoluteUri.Should().NotContain("%2520", "existing escapes must not be encoded a second time");
    }

    [Fact]
    public void Build_WithEncodedReservedCharacters_PreservesEscapedValueAcrossBuilds()
    {
        // %26 is an encoded '&' inside a value; it must stay encoded, not split the parameter.
        var builder = new HttpRequestBuilder(HttpMethod.Get, "https://example.com/api?q=a%26b&x=1");

        var results = Enumerable.Range(0, 2)
            .Select(_ => builder.Build().RequestUri!.Query)
            .ToList();

        results.Should().AllBe("?q=a%26b&x=1");
    }

    #endregion

    #region Timeout

    [Fact]
    public void SetTimeout_AppliesToEveryBuild()
    {
        var builder = new HttpRequestBuilder(HttpMethod.Get, ApiUrl)
            .SetTimeout(TimeSpan.FromSeconds(5));

        var first = builder.Build();
        var second = builder.Build();

        first.Options.TryGetValue(TimeoutKey, out var firstTimeout).Should().BeTrue();
        firstTimeout.Should().Be(TimeSpan.FromSeconds(5));
        second.Options.TryGetValue(TimeoutKey, out var secondTimeout).Should().BeTrue();
        secondTimeout.Should().Be(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void Build_WithoutSetTimeout_LeavesTimeoutOptionUnset()
    {
        var request = new HttpRequestBuilder(HttpMethod.Get, ApiUrl).Build();

        request.Options.TryGetValue(TimeoutKey, out _).Should().BeFalse();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void SetTimeout_WithZeroOrNegativeSeconds_ThrowsArgumentOutOfRangeException(int seconds)
    {
        var builder = new HttpRequestBuilder(HttpMethod.Get, ApiUrl);

        var act = () => builder.SetTimeout(TimeSpan.FromSeconds(seconds));

        act.Should().Throw<ArgumentOutOfRangeException>().Which.ParamName.Should().Be("timeout");
    }

    #endregion
}
