#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

namespace DotNetDeployNotify.Utilities;

/// <summary>
/// Produces log-safe forms of webhook URLs. Webhook credentials sit in the URL itself
/// (Slack/Discord/Teams tokens in the path, the Telegram bot token in /bot&lt;token&gt;/),
/// so logs must never receive the path, query or user info.
/// </summary>
internal static class UrlRedactor
{
    private const string InvalidUrlPlaceholder = "[invalid url]";
    private const string ElidedPath = "/...";

    /// <summary>
    /// Returns the URL reduced to scheme://host[:port], with "/..." appended when the URL has a non-root path.
    /// Path, query, fragment and user info are dropped.
    /// </summary>
    /// <param name="url">The URL to redact. May be null, empty or malformed.</param>
    /// <returns>
    /// The redacted URL, or "[invalid url]" when the input is not an absolute URI with a host.
    /// The input is never echoed back on failure, because a malformed value may still contain a token.
    /// </returns>
    public static string ForLog(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || string.IsNullOrEmpty(uri.Host))
        {
            return InvalidUrlPlaceholder;
        }

        var authority = uri.IsDefaultPort
            ? $"{uri.Scheme}://{uri.Host}"
            : $"{uri.Scheme}://{uri.Host}:{uri.Port}";

        var hasPath = uri.AbsolutePath.Length > 1;
        return hasPath ? authority + ElidedPath : authority;
    }
}
