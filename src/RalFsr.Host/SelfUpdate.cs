using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;
using RalFsrHelper.Core;

namespace RalFsrHelper.Host;

/// <summary>
/// Updates the widget itself from the latest GitHub release.
///
/// Checking: github.com/{repo}/releases/latest redirects to .../releases/tag/v1.0.10, so the version comes from the
/// redirect, with no GitHub API call (no rate limit). Checked at most every 6 hours.
///
/// Installing: the release's FSR4Lite_x64.zip is unpacked into ProgramData (outside AppData, so it isn't redirected into
/// the package's private storage) and its own install.ps1 runs, the same installer as Install.cmd. Installing the update
/// closes the widget and helper, so the installer can't be their child process: Explorer starts it, minimized, through
/// Update.cmd, which logs its output to install.log next to it and closes itself.
/// </summary>
public static class SelfUpdate
{
    public const string Repo = "WSYYDG/OptiScaler-for-Game-Bar";
    private const string LatestUrl = "https://github.com/" + Repo + "/releases/latest";
    // Pinned from the 1.1.94 install.ps1 (unchanged in 1.1.95 and 1.1.96). Every automatic update must carry this exact installer and signer certificate.
    // Rebuilds with a new certificate must ship a new widget build with the new fingerprint, never trust an arbitrary
    // one from the downloaded zip.
    private const string ExpectedInstallerSha256 = "d752341cc213fc111858dce99decfeb0a4bdbe087e3751fba03a465fa2c57c00";
    private const string ExpectedSignerThumbprint = "7263952A726EC816FA04BE8F3D5D7D0F8CE41C84";
    private static readonly Regex StableTag = new(@"^[vV]?\d+(?:\.\d+){2,3}$", RegexOptions.CultureInvariant);
    private const long MaxUpdateZipBytes = 300L << 20;
    /// <summary>Background check interval (the helper can run for days as the notification watcher).</summary>
    public static readonly TimeSpan CheckEvery = TimeSpan.FromHours(6);

    /// <summary>When the widget is opened: look again if the last check is older than this.</summary>
    public static readonly TimeSpan CheckOnOpenEvery = TimeSpan.FromMinutes(30);

    private static readonly HttpClient Probe = Client(redirects: false);
    private static readonly HttpClient Download = Client(redirects: true);
    private static HttpClient Client(bool redirects)
    {
        var c = new HttpClient(new HttpClientHandler { AllowAutoRedirect = redirects }) { Timeout = TimeSpan.FromMinutes(5) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) RALFsr4Lite/1.0");
        return c;
    }

    private static DateTime _checkedAt = DateTime.MinValue;
    private static (string Tag, Version Version)? _latest;
    private static DateTime? _assetPendingSince;

    /// <summary>The installed widget's version, from its package.</summary>
    public static Version Installed
    {
        get
        {
            try
            {
                var v = Windows.ApplicationModel.Package.Current.Id.Version;
                return new Version(v.Major, v.Minor, v.Build, v.Revision);
            }
            catch
            {
                return new Version(0, 0, 0, 0);
            }
        }
    }

    public static string Display(Version v) => v.Revision == 0 ? $"{v.Major}.{v.Minor}.{v.Build}" : v.ToString();

    /// <summary>The newest release when it's newer than the installed widget, else null. Never throws.</summary>
    public sealed record CheckResult(bool Ok, (string Tag, Version Version)? Newer, string? Error);

    private static (string Tag, Version Version)? CurrentNewer() =>
        _latest is { } latest && latest.Version > Installed ? latest : null;

    public static async Task<CheckResult> CheckWithResultAsync(bool force = false, TimeSpan? maxAge = null)
    {
        try
        {
            var pendingAsset = _latest is null && _assetPendingSince is not null;
            if (force || DateTime.UtcNow - _checkedAt > (pendingAsset ? TimeSpan.FromMinutes(2) : maxAge ?? CheckEvery))
            {
                _checkedAt = DateTime.UtcNow;
                using var response = await Probe.GetAsync(LatestUrl, HttpCompletionOption.ResponseHeadersRead);
                var location = response.Headers.Location?.ToString() ?? "";
                var tag = location.Contains("/releases/tag/") ? location[(location.LastIndexOf('/') + 1)..] : "";
                // A release can exist a few minutes before GitHub finishes building and attaches its zip. Only offer it
                // once the download is really there, or players get "404 Not Found" if they tap Update too early.
                if (IsSafeTag(tag) && TryParse(tag, out var version))
                {
                    var name = Uri.UnescapeDataString(tag);
                    if (await AssetExistsAsync(name)) { _latest = (name, version); _assetPendingSince = null; }
                    else
                    {
                        _assetPendingSince ??= DateTime.UtcNow;
                        Log.Info($"Widget update {name} found, but its download isn't attached yet; checking again later");
                    }
                }
                else
                {
                    Log.Warn($"Widget update check: no release tag in the redirect ({(int)response.StatusCode})");
                    return new CheckResult(false, CurrentNewer(),
                        $"GitHub 返回了无法识别的版本信息（HTTP {(int)response.StatusCode}）。");
                }
            }
            return new CheckResult(true, CurrentNewer(), null);
        }
        catch (Exception ex)
        {
            Log.Warn($"Widget update check failed: {ex.Message}");
            return new CheckResult(false, CurrentNewer(), ex.Message);
        }
    }

    public static async Task<(string Tag, Version Version)?> CheckAsync(bool force = false, TimeSpan? maxAge = null)
    {
        var result = await CheckWithResultAsync(force, maxAge);
        return result.Ok ? result.Newer : CurrentNewer();
    }

    /// <summary>Whether the release's zip is downloadable yet (GitHub answers its download link with a redirect).</summary>
    private static async Task<bool> AssetExistsAsync(string tag)
    {
        try
        {
            var url = $"https://github.com/{Repo}/releases/download/{Uri.EscapeDataString(tag)}/FSR4Lite_x64.zip";
            using var request = new HttpRequestMessage(HttpMethod.Head, url);
            using var response = await Probe.SendAsync(request);
            return (int)response.StatusCode is >= 200 and < 400;
        }
        catch
        {
            return false;
        }
    }

    private static bool TryParse(string tag, out Version version)
    {
        version = new Version(0, 0);
        var text = tag.TrimStart('v', 'V');
        var cut = text.IndexOfAny(new[] { '-', '+' });
        if (cut >= 0) text = text[..cut];
        if (!Version.TryParse(text, out var v)) return false;
        version = new Version(v.Major, v.Minor, Math.Max(v.Build, 0), Math.Max(v.Revision, 0));
        return true;
    }

    /// <summary>Only the plain release tag form is allowed; anything else stays out of paths and command lines.</summary>
    public static bool IsSafeTag(string tag) => StableTag.IsMatch(tag ?? "");

    // No spaces anywhere in this path: it's passed through Task Scheduler and PowerShell, where a space in
    // "ROG Ally Life" is the kind of thing that stops the installer from starting at all.
    private static string UpdateRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "ROGAllyLife", "FSR4LiteUpdate");

    /// <summary>Progress for the widget: a message, a percentage (null = indeterminate), and whether it failed.</summary>
    public sealed record UpdateProgress(string Message, int? Percent = null, bool Failed = false, bool ManualWindow = false);

    /// <summary>
    /// Downloads and unpacks a release, starts its installer outside the package, then follows the installer's own output
    /// (install.log) until it reports success or failure. The widget is closed by Windows when the new version installs,
    /// so a successful run usually ends with this process being stopped. If the background installer hasn't started
    /// within 20 seconds, the installer opens in its own window instead (Install.cmd through Explorer, also outside the
    /// package), so the update still happens.
    /// </summary>
    public static async Task RunUpdateAsync(string tag, Action<UpdateProgress> report)
    {
        if (!IsSafeTag(tag)) throw new InvalidDataException("更新版本号格式不正确。");
        var version = tag.TrimStart('v', 'V');

        // An install of this version started in the last few minutes is still running (the widget reopened during it
        // and offered the update again): don't start a second one.
        if (InstallInProgress(tag))
        {
            report(new UpdateProgress($"新版小组件 {version} 正在安装。Game Bar " +
                                      "装完会关闭，之后再打开它就行。"));
            return;
        }

        // A fresh folder for every attempt, so a second attempt can never collide with files the first is still using.
        var dir = Path.Combine(UpdateRoot, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        CleanOldAttempts(dir);

        // 1. Download, with a percentage.
        report(new UpdateProgress($"正在下载新版小组件 {version}…", 0));
        var zip = Path.Combine(dir, "FSR4Lite_x64.zip");
        var url = $"https://github.com/{Repo}/releases/download/{Uri.EscapeDataString(tag)}/FSR4Lite_x64.zip";
        using (var response = await Download.GetAsync(url, HttpCompletionOption.ResponseHeadersRead))
        {
            response.EnsureSuccessStatusCode();
            var total = response.Content.Headers.ContentLength ?? 0;
            if (total > MaxUpdateZipBytes) throw new InvalidDataException("更新包太大了。");
            await using var source = await response.Content.ReadAsStreamAsync();
            await using var file = File.Create(zip);
            var buffer = new byte[81920];
            long done = 0;
            var lastPercent = -1;
            int read;
            while ((read = await source.ReadAsync(buffer)) > 0)
            {
                done += read;
                if (done > MaxUpdateZipBytes) throw new InvalidDataException("更新包太大了。");
                await file.WriteAsync(buffer.AsMemory(0, read));
                if (total > 0)
                {
                    var percent = (int)(done * 100 / total);
                    if (percent != lastPercent)
                    {
                        lastPercent = percent;
                        report(new UpdateProgress($"正在下载新版小组件 {version}… {percent}%", percent));
                    }
                }
            }
            if (total > 0 && done != total) throw new InvalidDataException("更新包没有下载完整，请重试。");
        }

        // 2. Unpack and check it's a real release.
        report(new UpdateProgress("正在准备更新…"));
        var files = Path.Combine(dir, "files");
        ArchiveUtil.ExtractAll(zip, files);
        var installer = Path.Combine(files, "install.ps1");
        if (!File.Exists(installer) || !Directory.EnumerateFiles(files, "*.msix").Any())
            throw new InvalidDataException("下载的文件不像是小组件的更新包。");
        VerifyDownloadedPayload(files);

        // 3. Start the installer outside the widget and follow its output. Task Scheduler turned out not to run the
        //    installer on some devices (the task was created but never started), so the main route is the one that
        //    always worked: Explorer opens Update.cmd, minimized, which logs the installer's output and closes itself.
        var log = Path.Combine(dir, "install.log");
        File.WriteAllText(Path.Combine(UpdateRoot, "pending.txt"), tag + "\n" + log);
        // A short countdown, so Game Bar closing is never a surprise. The installer then shows Windows notifications
        // under the widget's name and reopens Game Bar by itself when it's done.
        for (var i = 3; i >= 1; i--)
        {
            report(new UpdateProgress($"准备安装新版小组件 {version}。Game Bar 还有 {i} 秒关闭…"));
            await Task.Delay(1000);
        }
        report(new UpdateProgress("正在安装。Game Bar 现在会关闭，几秒后再打开就是新版了。"));
        StartInstallerWindow(files, log);
        Log.Info($"Widget update {tag} started; installer log: {log}");

        var started = DateTime.UtcNow;
        while (true)
        {
            await Task.Delay(1000);
            var text = ReadShared(log);

            if (text.Length == 0)
            {
                if (DateTime.UtcNow - started > TimeSpan.FromSeconds(30))
                    throw new InvalidOperationException("安装程序没启动起来。请再试一次，或到 Releases 页面下载 zip 手动安装。");
                continue;
            }

            var failed = text.IndexOf("Install failed", StringComparison.OrdinalIgnoreCase);
            if (failed >= 0)
            {
                var reason = text[failed..].Split('\n')[0].Replace("Install failed:", "").Trim();
                throw new InvalidOperationException(reason.Length > 0 ? reason : "安装程序报错了。");
            }
            if (text.Contains("Installed", StringComparison.Ordinal))
                report(new UpdateProgress($"新版小组件 {version} 已安装。Game Bar 现在会关闭，几秒后再打开就是新版了。"));
            else if (text.Contains("> Installing the widget", StringComparison.Ordinal))
                report(new UpdateProgress($"正在安装新版小组件 {version}。Game Bar 会关一下，几秒后再打开…"));
            else if (text.Contains("> Installing runtime packages", StringComparison.Ordinal))
                report(new UpdateProgress("正在检查小组件需要的组件…"));
            else if (text.Contains("administrator permission", StringComparison.OrdinalIgnoreCase))
                report(new UpdateProgress("请在 Windows 弹窗里同意信任 ROG Ally Life 证书…"));
            else
                report(new UpdateProgress("正在检查签名证书…"));

            if (DateTime.UtcNow - started > TimeSpan.FromMinutes(3))
                throw new TimeoutException("安装程序太久没动静。请再试一次，或到 Releases 页面下载 zip 手动安装。");
        }
    }

    /// <summary>
    /// Runs the installer outside the widget's package: Explorer opens Update.cmd (Explorer's child, not ours, so the
    /// install closing the widget can't stop it). Update.cmd starts itself again minimized, runs install.ps1 with its
    /// output going to install.log (which the widget follows for live progress), and closes itself. Unlike Install.cmd,
    /// made for manual installs, it never waits for Enter.
    /// </summary>
    private static void StartInstallerWindow(string files, string log)
    {
        var cmd = Path.Combine(files, "Update.cmd");
        File.WriteAllText(cmd,
            "@echo off\r\n" +
            "if not \"%~1\"==\"min\" (start \"OptiScaler update\" /min \"%~f0\" min & exit /b)\r\n" +
            "title OptiScaler update\r\n" +
            "set RAL_UPDATE=1\r\n" +
            "echo Updating OptiScaler. This window closes by itself.\r\n" +
            // *>&1 merges every PowerShell stream (Write-Host included) into the output that goes to install.log.
            $"powershell.exe -NoProfile -ExecutionPolicy Bypass -Command \"& '%~dp0install.ps1' *>&1\" > \"{log}\" 2>&1\r\n" +
            "exit\r\n");
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{cmd}\"")
        {
            UseShellExecute = true,
        });
    }

    /// <summary>
    /// The update runs a downloaded install.ps1, so only a byte-for-byte known script may run. The bundled certificate
    /// and every MSIX signer must match the pinned certificate. This closes the old "import whatever .cer the zip
    /// brought" hole without requiring a separate signing service.
    /// </summary>
    private static void VerifyDownloadedPayload(string files)
    {
        using (var sha = SHA256.Create())
        using (var stream = File.OpenRead(Path.Combine(files, "install.ps1")))
        {
            var actual = Convert.ToHexString(sha.ComputeHash(stream));
            if (!CryptographicOperations.FixedTimeEquals(
                    Convert.FromHexString(actual), Convert.FromHexString(ExpectedInstallerSha256)))
                throw new InvalidDataException("更新脚本的完整性校验失败。");
        }

        var cerPath = Path.Combine(files, "ROGAllyLife.cer");
        if (!File.Exists(cerPath)) throw new InvalidDataException("更新包里的签名证书缺失。");
        using (var cert = new X509Certificate2(cerPath))
        {
            if (!string.Equals(cert.Thumbprint, ExpectedSignerThumbprint, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("更新包里的签名证书不匹配。");
        }

        foreach (var msix in Directory.EnumerateFiles(files, "*.msix"))
        {
            var signer = AuthenticodeSignerThumbprint(msix);
            if (!string.Equals(signer, ExpectedSignerThumbprint, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("更新包的 MSIX 签名者不匹配。");
        }
    }

    /// <summary>The signer certificate of a valid Authenticode/MSIX signature, or null.</summary>
    private static string? AuthenticodeSignerThumbprint(string msixPath)
    {
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo("powershell.exe")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            psi.ArgumentList.Add("-NoProfile");
            psi.ArgumentList.Add("-NonInteractive");
            psi.ArgumentList.Add("-Command");
            psi.ArgumentList.Add("$s=Get-AuthenticodeSignature -LiteralPath $env:FSR4_MSIX; if($s.Status -eq 'Valid'){ $s.SignerCertificate.Thumbprint }");
            psi.Environment["FSR4_MSIX"] = msixPath;
            using var p = System.Diagnostics.Process.Start(psi);
            if (p is null) return null;
            var outTask = p.StandardOutput.ReadToEndAsync();
            var errTask = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(30000)) { try { p.Kill(); } catch { } return null; }
            var output = outTask.GetAwaiter().GetResult().Trim();
            if (p.ExitCode != 0) { Log.Warn($"Couldn't read the MSIX signature: {errTask.GetAwaiter().GetResult().Trim()}"); return null; }
            return output;
        }
        catch (Exception ex)
        {
            Log.Warn($"Couldn't read the MSIX signature: {ex.Message}");
            return null;
        }
    }

    /// <summary>True when pending.txt names this release and was written in the last 5 minutes.</summary>
    private static bool InstallInProgress(string tag)
    {
        try
        {
            var pending = Path.Combine(UpdateRoot, "pending.txt");
            if (!File.Exists(pending)) return false;
            if (DateTime.UtcNow - File.GetLastWriteTimeUtc(pending) > TimeSpan.FromMinutes(5)) return false;
            var line = File.ReadLines(pending).FirstOrDefault() ?? "";
            return line.Equals(tag, StringComparison.OrdinalIgnoreCase) && Installed < ParseOrZero(tag);
        }
        catch
        {
            return false;
        }
    }

    private static Version ParseOrZero(string tag) => TryParse(tag, out var v) ? v : new Version(0, 0);

    /// <summary>Removes earlier attempt folders that aren't in use any more (best effort).</summary>
    private static void CleanOldAttempts(string keep)
    {
        try
        {
            foreach (var old in Directory.GetDirectories(UpdateRoot))
            {
                if (old.Equals(keep, StringComparison.OrdinalIgnoreCase)) continue;
                if (DateTime.UtcNow - Directory.GetLastWriteTimeUtc(old) < TimeSpan.FromMinutes(10)) continue;
                try { Directory.Delete(old, recursive: true); } catch { }
            }
        }
        catch { }
    }

    private static string ReadShared(string path)
    {
        try
        {
            if (!File.Exists(path)) return "";
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
        catch
        {
            return "";
        }
    }

    /// <summary>
    /// After an update: "Updated to 1.0.10", or why it failed, once. Null when no update was pending.
    /// </summary>
    public static string? TakeResult()
    {
        try
        {
            var pending = Path.Combine(UpdateRoot, "pending.txt");
            if (!File.Exists(pending)) return null;
            var lines = File.ReadAllLines(pending);
            var tag = lines.ElementAtOrDefault(0) ?? "";
            var log = lines.ElementAtOrDefault(1) ?? "";
            if (IsSafeTag(tag) && TryParse(tag, out var target) && Installed >= target)
            {
                File.Delete(pending);
                var attempt = ValidAttemptDir(log);
                if (!string.IsNullOrEmpty(attempt)) TryDelete(attempt);
                return $"已更新到新版小组件 {Display(target)}。";
            }

            var text = ValidAttemptDir(log) is null ? "" : ReadShared(log); // the installer may still have it open
            var failed = text.Contains("Install failed", StringComparison.OrdinalIgnoreCase);
            if (!failed) return null; // still installing, or the installer hasn't written anything yet
            File.Delete(pending);
            var reason = text[text.IndexOf("Install failed", StringComparison.OrdinalIgnoreCase)..].Split('\n')[0].Trim();
            return $"小组件 {tag.TrimStart('v')} 更新失败：{reason}";
        }
        catch
        {
            return null;
        }
    }

    /// <summary>The attempt folder named by pending.txt must be a GUID directory directly under UpdateRoot, and log
    /// must be its install.log. Anything else is untrusted input and is never recursively deleted.</summary>
    private static string? ValidAttemptDir(string log)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(log)) return null;
            var root = Path.GetFullPath(UpdateRoot).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var full = Path.GetFullPath(log);
            if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return null;
            if (!Path.GetFileName(full).Equals("install.log", StringComparison.OrdinalIgnoreCase)) return null;
            var attempt = Path.GetDirectoryName(full);
            if (attempt is null) return null;
            var name = Path.GetFileName(attempt);
            if (name.Length != 32 || !Guid.TryParseExact(name, "N", out _)) return null;
            return attempt;
        }
        catch
        {
            return null;
        }
    }

    private static void TryDelete(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); } catch { }
    }
}
