using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;

namespace RalFsrHelper.Core;

/// <summary>REFramework's dinput8.dll, cached locally, and the nightly it came from (e.g. "nightly-01389-1c3d5b1").</summary>
public sealed record RefPackage(string Version, string DllPath)
{
    public string DisplayName => "REFramework " + (Version.StartsWith("nightly-", StringComparison.OrdinalIgnoreCase)
        ? "nightly " + Version.Split('-')[1]
        : Version);
}

/// <summary>
/// REFramework (praydog) for Capcom RE Engine games whose OptiScaler Compatibility List entry says "Requires REFramework"
/// (Monster Hunter Wilds, Onimusha, PRAGMATA, Resident Evil 9 Requiem...). REFramework hooks the engine early and gets past
/// Capcom's integrity checks so OptiScaler can work. One build, REFramework.zip, covers every supported RE Engine game;
/// only its dinput8.dll is used, as REFramework's own release notes say for non-VR use.
///
/// Downloaded from the official praydog/REFramework-nightly releases through the permanent latest/download link (no
/// GitHub API, so no rate limit), at most once a day. The first redirect names the nightly's tag, which is how a new
/// build is recognised without downloading the zip again.
/// </summary>
public static class REFrameworkSource
{
    private const string LatestZip = "https://github.com/praydog/REFramework-nightly/releases/latest/download/REFramework.zip";
    private static readonly TimeSpan CheckEvery = TimeSpan.FromHours(24);

    private static string CacheDir => Path.Combine(AppPaths.Root, "reframework");
    private static string DllPath => Path.Combine(CacheDir, "dinput8.dll");
    private static string VersionFile => Path.Combine(CacheDir, "version.txt");
    private static string LastCheckFile => Path.Combine(CacheDir, "last-check.txt");

    private static readonly HttpClient Probe = Client(redirects: false);
    private static readonly HttpClient Download = Client(redirects: true);
    private static readonly SemaphoreSlim Gate = new(1, 1);

    private static HttpClient Client(bool redirects)
    {
        var c = new HttpClient(new HttpClientHandler { AllowAutoRedirect = redirects }) { Timeout = TimeSpan.FromMinutes(3) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) RALFsr4Lite/1.0");
        return c;
    }

    public static RefPackage? Cached()
    {
        try
        {
            return File.Exists(DllPath) && File.Exists(VersionFile)
                ? new RefPackage(File.ReadAllText(VersionFile).Trim(), DllPath)
                : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>The newest REFramework, downloading it when the cache is missing or a day old. Never throws.</summary>
    public static async Task<RefPackage?> EnsureLatestAsync()
    {
        await Gate.WaitAsync();
        try
        {
            var cached = Cached();
            if (cached is not null && File.Exists(LastCheckFile) &&
                DateTime.UtcNow - File.GetLastWriteTimeUtc(LastCheckFile) < CheckEvery)
                return cached;

            // The latest/download link redirects to .../releases/download/<tag>/REFramework.zip.
            using var probe = await Probe.GetAsync(LatestZip, HttpCompletionOption.ResponseHeadersRead);
            var location = probe.Headers.Location;
            if (probe.StatusCode is not (HttpStatusCode.Redirect or HttpStatusCode.Found or HttpStatusCode.MovedPermanently)
                || location is null)
            {
                Log.Warn($"REFramework check: unexpected response {(int)probe.StatusCode}");
                return cached;
            }
            if (!location.IsAbsoluteUri) location = new Uri(new Uri(LatestZip), location);
            var segments = location.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
            var tag = segments.Length >= 2 ? segments[^2] : "unknown";

            Directory.CreateDirectory(CacheDir);
            if (cached is not null && cached.Version.Equals(tag, StringComparison.OrdinalIgnoreCase))
            {
                File.WriteAllText(LastCheckFile, DateTime.UtcNow.ToString("O"));
                return cached;
            }

            // The redirect only names the tag. Get the asset's GitHub-published SHA-256 before running any new DLL;
            // if the API can't supply it (rate limit etc), keep the old cached build rather than accepting an unchecked one.
            var expectedSha = await LatestZipDigestAsync(tag);
            if (expectedSha is null)
            {
                Log.Warn($"REFramework {tag}: no SHA-256 digest from GitHub; keeping the cached build");
                return cached;
            }

            // Download and keep only dinput8.dll.
            var zipPath = Path.Combine(CacheDir, "REFramework.zip");
            using (var response = await Download.GetAsync(location, HttpCompletionOption.ResponseHeadersRead))
            {
                response.EnsureSuccessStatusCode();
                await using var file = File.Create(zipPath);
                await response.Content.CopyToAsync(file);
            }
            using (var zipStream = File.OpenRead(zipPath))
            {
                var actual = Convert.ToHexString(SHA256.HashData(zipStream));
                if (!actual.Equals(expectedSha, StringComparison.OrdinalIgnoreCase))
                {
                    File.Delete(zipPath);
                    throw new InvalidDataException($"REFramework.zip SHA-256 mismatch for {tag}");
                }
            }

            var temp = DllPath + ".new";
            using (var zip = ZipFile.OpenRead(zipPath))
            {
                var entry = zip.Entries.FirstOrDefault(e => e.Name.Equals("dinput8.dll", StringComparison.OrdinalIgnoreCase))
                            ?? throw new InvalidDataException("REFramework.zip has no dinput8.dll");
                entry.ExtractToFile(temp, overwrite: true);
            }
            File.Move(temp, DllPath, overwrite: true);
            File.Delete(zipPath);
            File.WriteAllText(VersionFile, tag);
            File.WriteAllText(LastCheckFile, DateTime.UtcNow.ToString("O"));
            Log.Info($"REFramework {tag} ready");
            return new RefPackage(tag, DllPath);
        }
        catch (Exception ex)
        {
            Log.Warn($"Couldn't get REFramework: {ex.Message}");
            return Cached();
        }
        finally
        {
            Gate.Release();
        }
    }

    private static async Task<string?> LatestZipDigestAsync(string tag)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get,
                $"https://api.github.com/repos/praydog/REFramework-nightly/releases/tags/{Uri.EscapeDataString(tag)}");
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
            using var response = await Probe.SendAsync(request);
            if (!response.IsSuccessStatusCode)
            {
                Log.Warn($"REFramework digest lookup: HTTP {(int)response.StatusCode}");
                return null;
            }
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            if (doc.RootElement.TryGetProperty("assets", out var assets))
            {
                foreach (var asset in assets.EnumerateArray())
                {
                    if (!asset.TryGetProperty("name", out var n) ||
                        !string.Equals(n.GetString(), "REFramework.zip", StringComparison.OrdinalIgnoreCase)) continue;
                    var digest = asset.TryGetProperty("digest", out var d) ? d.GetString() ?? "" : "";
                    return digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) && digest.Length == 71
                        ? digest[7..].ToLowerInvariant()
                        : null;
                }
            }
            return null;
        }
        catch (Exception ex)
        {
            Log.Warn($"REFramework digest lookup failed: {ex.Message}");
            return null;
        }
    }
}
