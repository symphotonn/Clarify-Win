using System.Net.Http;
using System.Text.Json;

namespace Clarify.Windows.Services;

/// <summary>A newer release than the one running: its version, tag (v1.2.0) and page.</summary>
public sealed record AvailableUpdate(Version Version, string Tag, string Url);

/// <summary>What a check found: whether GitHub could be asked, and the newer release, if any.</summary>
public sealed record UpdateCheckResult(bool Succeeded, AvailableUpdate? Update);

/// <summary>Asks GitHub for Clarify's latest release and says whether it is newer than the running
/// version. Nothing is downloaded or installed, and nothing about the user is sent; any failure
/// (offline, rate limit) just means "no update known", logged.</summary>
public sealed class UpdateChecker
{
    public const string LatestReleaseApi = "https://api.github.com/repos/symphotonn/Clarify-Win/releases/latest";
    public const string ReleasesPage = "https://github.com/symphotonn/Clarify-Win/releases/latest";

    private readonly HttpClient _httpClient;

    public UpdateChecker(HttpClient httpClient) => _httpClient = httpClient;

    public async Task<AvailableUpdate?> CheckAsync(Version current, CancellationToken cancellationToken = default) =>
        (await CheckWithResultAsync(current, cancellationToken)).Update;

    /// <summary>Like <see cref="CheckAsync"/>, but says whether the check itself worked (for "Check
    /// for updates" in Settings, which reports "up to date" or "couldn't check").</summary>
    public async Task<UpdateCheckResult> CheckWithResultAsync(Version current, CancellationToken cancellationToken = default)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, LatestReleaseApi);
            // GitHub's API refuses requests without a User-Agent.
            request.Headers.UserAgent.ParseAdd("Clarify-Win-update-check");
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
            using var response = await _httpClient.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                Logger.Info($"Update check: HTTP {(int)response.StatusCode}");
                return new UpdateCheckResult(false, null);
            }

            var json = await response.Content.ReadAsStringAsync(cancellationToken);
            var update = ParseRelease(json, current);
            Logger.Info(update is null ? "Update check: up to date" : $"Update check: {update.Tag} is available");
            return new UpdateCheckResult(true, update);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            Logger.Info($"Update check failed: {ex.Message}");
            return new UpdateCheckResult(false, null);
        }
    }

    /// <summary>The update a releases/latest response describes, or null when it isn't newer, is a
    /// draft or pre-release, or can't be read.</summary>
    public static AvailableUpdate? ParseRelease(string json, Version current)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (Flag(root, "draft") || Flag(root, "prerelease"))
                return null;
            var tag = root.TryGetProperty("tag_name", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
            if (!IsNewer(tag, current, out var version))
                return null;
            var url = root.TryGetProperty("html_url", out var u) && u.ValueKind == JsonValueKind.String ? u.GetString() : null;
            return new AvailableUpdate(version, tag!, IsGitHubPage(url) ? url! : ReleasesPage);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>True when the tag (v1.2.0, 1.2, …) is a release newer than <paramref name="current"/>.
    /// Pre-release tags (v1.2.0-beta) and anything unreadable are never newer.</summary>
    public static bool IsNewer(string? tag, Version current, out Version version)
    {
        version = new Version(0, 0, 0);
        if (!TryParseTag(tag, out var parsed))
            return false;
        version = parsed;
        return parsed > Normalize(current);
    }

    public static bool TryParseTag(string? tag, out Version version)
    {
        version = new Version(0, 0, 0);
        if (string.IsNullOrWhiteSpace(tag))
            return false;
        var text = tag.Trim();
        if (text.StartsWith('v') || text.StartsWith('V'))
            text = text[1..];
        if (text.Contains('-') || text.Contains('+'))
            return false;
        if (!Version.TryParse(text, out var parsed))
            return false;
        version = Normalize(parsed);
        return true;
    }

    // Compare as major.minor.patch: 1.1 and 1.1.0.0 are the same release.
    private static Version Normalize(Version v) => new(v.Major, Math.Max(v.Minor, 0), Math.Max(v.Build, 0));

    private static bool Flag(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    // Only ever open a page on this repository's GitHub.
    private static bool IsGitHubPage(string? url) =>
        url is not null && url.StartsWith("https://github.com/symphotonn/Clarify-Win/", StringComparison.OrdinalIgnoreCase);
}
