using System.Net.Http.Headers;
using System.Text.Json;

namespace AgyQuotaMonitor.Core.Services;

public sealed record AppUpdateInfo(string LatestVersion, string ReleaseUrl);

public sealed class GitHubUpdateChecker
{
    private const string LatestReleaseApiUrl = "https://api.github.com/repos/ba1z3r-studio/AgyQuotaMonitor/releases/latest";
    private const string AllowedReleaseUrlPrefix = "https://github.com/ba1z3r-studio/AgyQuotaMonitor/";
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(8);
    private static readonly HttpClient SharedHttpClient = new(new SocketsHttpHandler
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(10)
    })
    {
        Timeout = RequestTimeout
    };

    public static async Task<AppUpdateInfo?> CheckForUpdateAsync(Version currentVersion, CancellationToken cancellationToken)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, LatestReleaseApiUrl);
            request.Headers.UserAgent.Add(new ProductInfoHeaderValue("AgyQuotaMonitor", currentVersion.ToString(3)));
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));

            using var response = await SharedHttpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return ParseLatestReleaseJson(json, currentVersion);
        }
        catch
        {
            return null;
        }
    }

    public static AppUpdateInfo? ParseLatestReleaseJson(string json, Version currentVersion)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            if (root.TryGetProperty("draft", out var draftProp) && draftProp.ValueKind == JsonValueKind.True)
            {
                return null;
            }

            if (root.TryGetProperty("prerelease", out var preProp) && preProp.ValueKind == JsonValueKind.True)
            {
                return null;
            }

            var tagName = root.TryGetProperty("tag_name", out var tagProp) ? tagProp.GetString() : null;
            var htmlUrl = root.TryGetProperty("html_url", out var urlProp) ? urlProp.GetString() : null;

            if (string.IsNullOrWhiteSpace(tagName) || string.IsNullOrWhiteSpace(htmlUrl))
            {
                return null;
            }

            if (!htmlUrl.StartsWith(AllowedReleaseUrlPrefix, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            var cleanTag = tagName.Trim().TrimStart('v', 'V');
            if (cleanTag.Contains('-'))
            {
                // Ignore pre-release semver tags
                return null;
            }

            if (!Version.TryParse(cleanTag, out var latestVersion))
            {
                return null;
            }

            return latestVersion > currentVersion
                ? new AppUpdateInfo(latestVersion.ToString(), htmlUrl)
                : null;
        }
        catch
        {
            return null;
        }
    }
}
