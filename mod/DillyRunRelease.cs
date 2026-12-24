using System;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Dillyrun;

internal sealed class DillyRunRelease
{
    internal const string LatestPage = "https://github.com/dillyg10/dillyrun/releases/latest";
    private const string Endpoint = "https://api.github.com/repos/dillyg10/dillyrun/releases/latest";

    internal readonly string Tag;
    private readonly Version number;
    internal string Page => "https://github.com/dillyg10/dillyrun/releases/tag/" + Tag;

    private DillyRunRelease(string tag, Version version) => (Tag, number) = (tag, version);

    // Keep the original tag for GitHub, but compare v1.5, 1.5.0 and 1.5.0.0 equally.
    private static Version NumericVersion(string tag)
    {
        if (string.IsNullOrEmpty(tag)) return null;
        if (tag[0] is 'v' or 'V') tag = tag.Substring(1);
        foreach (char c in tag)
            if (c != '.' && (c < '0' || c > '9')) return null;
        if (!Version.TryParse(tag, out var version)) return null;
        return new Version(version.Major, version.Minor, Math.Max(0, version.Build), Math.Max(0, version.Revision));
    }

    internal bool ShouldNotify(string installed, string skipped) =>
        NumericVersion(installed) is {} current && number > current &&
        (NumericVersion(skipped) is not {} ignored || number > ignored);

    internal static async Task<DillyRunRelease> FetchAsync(CancellationToken cancel)
    {
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(10),
            MaxResponseContentBufferSize = 1024 * 1024 };
        return await FetchAsync(client, cancel).ConfigureAwait(false);
    }

    internal static async Task<DillyRunRelease> FetchAsync(HttpClient client, CancellationToken cancel)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, Endpoint);
        request.Headers.UserAgent.ParseAdd("DillyRun");
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var response = await client.SendAsync(request, cancel).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(cancel).ConfigureAwait(false));
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object ||
            (root.TryGetProperty("draft", out var draft) && draft.ValueKind != JsonValueKind.False) ||
            (root.TryGetProperty("prerelease", out var pre) && pre.ValueKind != JsonValueKind.False) ||
            !root.TryGetProperty("tag_name", out var value) || value.ValueKind != JsonValueKind.String) return null;
        string tag = value.GetString();
        return NumericVersion(tag) is {} version ? new DillyRunRelease(tag, version) : null;
    }
}
