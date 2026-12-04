using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace RosterRecord.Services;

public sealed record AppRelease(int VersionCode, string DisplayVersion, string Notes, long AssetId, string AssetName, long Size);

/// <summary>
/// Self-update from GitHub Releases of the private repo. CI publishes a release tagged
/// "sales-v{versionCode}" with the signed APK attached and embeds a read-only token
/// (UpdateToken.g.cs, generated at build time, never committed).
/// </summary>
public partial class UpdateService
{
    private const string Owner = "Jeremy0730";
    private const string Repo = "RosterRecord";
    public const string TagPrefix = "sales-v";

    private readonly HttpClient _http;

    public UpdateService()
    {
        // Redirects are followed manually: the asset download redirects to a signed
        // storage URL that must NOT receive the GitHub Authorization header.
        _http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
        {
            Timeout = TimeSpan.FromMinutes(10)
        };
        _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("RosterRecord", "1.0"));
    }

    static partial void ReadEmbeddedToken(ref string token);

    private static string Token
    {
        get
        {
            var token = string.Empty;
            ReadEmbeddedToken(ref token);
            return token;
        }
    }

    public bool IsConfigured => !string.IsNullOrWhiteSpace(Token);

    public static int CurrentVersionCode =>
        int.TryParse(AppInfo.BuildString, out var code) ? code : 0;

    public static string CurrentDisplayVersion => AppInfo.VersionString;

    private HttpRequestMessage ApiRequest(string url, string accept = "application/vnd.github+json")
    {
        var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token);
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(accept));
        req.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
        return req;
    }

    /// <summary>Newest sales release with an APK attached, or null if none.</summary>
    public async Task<AppRelease?> GetLatestAsync(CancellationToken ct = default)
    {
        using var req = ApiRequest($"https://api.github.com/repos/{Owner}/{Repo}/releases?per_page=30");
        using var resp = await _http.SendAsync(req, ct);
        if (resp.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.NotFound)
        {
            var body = await resp.Content.ReadAsStringAsync(ct);
            var detail = string.Empty;
            try { detail = JsonDocument.Parse(body).RootElement.GetProperty("message").GetString() ?? string.Empty; }
            catch { detail = body.Length > 200 ? body[..200] : body; }
            var needed = resp.Headers.TryGetValues("X-Accepted-GitHub-Permissions", out var p) ? string.Join(",", p) : string.Empty;
            throw new InvalidOperationException(
                $"GitHub {(int)resp.StatusCode}: {detail}" + (needed.Length > 0 ? $" (需要权限: {needed})" : string.Empty));
        }
        resp.EnsureSuccessStatusCode();

        await using var stream = await resp.Content.ReadAsStreamAsync(ct);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);

        AppRelease? best = null;
        foreach (var rel in doc.RootElement.EnumerateArray())
        {
            if (rel.TryGetProperty("draft", out var draft) && draft.GetBoolean())
                continue;
            var tag = rel.GetProperty("tag_name").GetString() ?? string.Empty;
            if (!tag.StartsWith(TagPrefix, StringComparison.Ordinal) ||
                !int.TryParse(tag[TagPrefix.Length..], out var code))
                continue;
            if (best is not null && code <= best.VersionCode)
                continue;

            foreach (var asset in rel.GetProperty("assets").EnumerateArray())
            {
                var name = asset.GetProperty("name").GetString() ?? string.Empty;
                if (!name.EndsWith(".apk", StringComparison.OrdinalIgnoreCase))
                    continue;
                var display = rel.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String
                    ? n.GetString() ?? tag
                    : tag;
                var notes = rel.TryGetProperty("body", out var b) && b.ValueKind == JsonValueKind.String
                    ? b.GetString() ?? string.Empty
                    : string.Empty;
                best = new AppRelease(code, display, notes, asset.GetProperty("id").GetInt64(), name,
                    asset.GetProperty("size").GetInt64());
                break;
            }
        }
        return best;
    }

    /// <summary>Downloads the release APK into the cache dir; returns the file path.</summary>
    public async Task<string> DownloadAsync(AppRelease release, IProgress<double>? progress, CancellationToken ct = default)
    {
        var dir = Path.Combine(FileSystem.CacheDirectory, "updates");
        if (Directory.Exists(dir))
            Directory.Delete(dir, recursive: true);
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "update.apk");

        using var req = ApiRequest(
            $"https://api.github.com/repos/{Owner}/{Repo}/releases/assets/{release.AssetId}",
            "application/octet-stream");
        var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        for (var hops = 0; hops < 5 && (int)resp.StatusCode is >= 300 and < 400 && resp.Headers.Location is { } location; hops++)
        {
            resp.Dispose();
            // Signed storage URL: no Authorization header.
            resp = await _http.GetAsync(location, HttpCompletionOption.ResponseHeadersRead, ct);
        }

        using (resp)
        {
            resp.EnsureSuccessStatusCode();
            var total = resp.Content.Headers.ContentLength ?? release.Size;
            await using var src = await resp.Content.ReadAsStreamAsync(ct);
            await using var dst = File.Create(path);
            var buffer = new byte[81920];
            long read = 0;
            int n;
            while ((n = await src.ReadAsync(buffer, ct)) > 0)
            {
                await dst.WriteAsync(buffer.AsMemory(0, n), ct);
                read += n;
                if (total > 0)
                    progress?.Report((double)read / total);
            }
        }
        return path;
    }

    /// <summary>
    /// Opens the system installer. Returns false if the user first has to allow
    /// "install unknown apps" for this app (the settings screen is opened for them).
    /// </summary>
    public bool LaunchInstaller(string apkPath)
    {
#if ANDROID
        var context = Android.App.Application.Context;
        if (OperatingSystem.IsAndroidVersionAtLeast(26) &&
            !context.PackageManager!.CanRequestPackageInstalls())
        {
            var settings = new Android.Content.Intent(
                Android.Provider.Settings.ActionManageUnknownAppSources,
                Android.Net.Uri.Parse($"package:{context.PackageName}"));
            settings.AddFlags(Android.Content.ActivityFlags.NewTask);
            context.StartActivity(settings);
            return false;
        }

        var file = new Java.IO.File(apkPath);
        var uri = AndroidX.Core.Content.FileProvider.GetUriForFile(
            context, $"{context.PackageName}.updatefileprovider", file);
        var intent = new Android.Content.Intent(Android.Content.Intent.ActionView);
        intent.SetDataAndType(uri, "application/vnd.android.package-archive");
        intent.AddFlags(Android.Content.ActivityFlags.NewTask | Android.Content.ActivityFlags.GrantReadUriPermission);
        context.StartActivity(intent);
        return true;
#else
        throw new PlatformNotSupportedException();
#endif
    }
}
