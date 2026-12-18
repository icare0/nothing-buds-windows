// Checks this fork's GitHub releases for a newer build: at startup, then once a day.
// Asks GitHub for the latest release, then whether its tag has commits this build doesn't have.
// Sends nothing about you: one anonymous request to api.github.com.

using System.Net.Http;
using System.Reflection;
using System.Text.Json;

namespace NothingBuds.Services;

public static class UpdateCheck
{
    public const string Repo = "icare0/nothing-buds-windows";
    /// <summary>The page of the newest release seen by the last check, or the "latest" page.</summary>
    public static string ReleasePage { get; private set; } = $"https://github.com/{Repo}/releases/latest";

    /// <summary>The commit this build was made from (the SDK adds it to the version: "0.1.0+sha").</summary>
    public static string? BuildCommit
    {
        get
        {
            var v = typeof(UpdateCheck).Assembly
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            int plus = v?.IndexOf('+') ?? -1;
            return plus > 0 ? v![(plus + 1)..] : null;
        }
    }

    /// <summary>True when the release has something newer, false when up to date, null if unknown
    /// (offline, rate-limited, or a local build GitHub has never seen).</summary>
    public static async Task<bool?> IsUpdateAvailableAsync()
    {
        var mine = BuildCommit;
        if (string.IsNullOrEmpty(mine)) return null;
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("NothingBuds-update-check");
            http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
            string tag;
            using (var latest = await http.GetAsync($"https://api.github.com/repos/{Repo}/releases/latest"))
            {
                if (!latest.IsSuccessStatusCode) return null;
                using var rel = JsonDocument.Parse(await latest.Content.ReadAsStringAsync());
                tag = rel.RootElement.GetProperty("tag_name").GetString() ?? "";
                if (tag.Length == 0) return null;
                if (rel.RootElement.TryGetProperty("html_url", out var url) && url.GetString() is { Length: > 0 } u) ReleasePage = u;
            }
            // "ahead" = the release tag has commits this build lacks.
            using var res = await http.GetAsync($"https://api.github.com/repos/{Repo}/compare/{mine}...{Uri.EscapeDataString(tag)}");
            if (!res.IsSuccessStatusCode) return null;
            using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
            var root = doc.RootElement;
            string status = root.GetProperty("status").GetString() ?? "";
            int aheadBy = root.TryGetProperty("ahead_by", out var a) ? a.GetInt32() : 0;
            Log.Info($"Update check: build {mine[..7]} vs {tag}: {status} ({aheadBy})");
            // "diverged" is a local build with its own commits: not worth nagging about.
            return status == "ahead" && aheadBy > 0;
        }
        catch (Exception ex)
        {
            Log.Info($"Update check failed: {ex.Message}");
            return null;
        }
    }
}
