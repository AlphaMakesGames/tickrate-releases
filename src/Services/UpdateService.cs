using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace UnityTimeTracker.Services;

public sealed class UpdateStatusDto
{
    public bool Configured { get; set; }
    public string Repo { get; set; } = string.Empty;
    public string CurrentVersion { get; set; } = "1.0.0";
    public string? LatestVersion { get; set; }
    public bool UpdateAvailable { get; set; }
    public string? ReleaseUrl { get; set; }
    public string? ReleaseNotes { get; set; }
    public string? AssetName { get; set; }
    public long AssetSizeBytes { get; set; }
    public string? ExpectedSha256 { get; set; }
    public bool IsChecking { get; set; }
    public bool IsInstalling { get; set; }
    public string InstallStage { get; set; } = "idle";
    public int DownloadProgressPercent { get; set; }
    public string? LastCheckedAtUtc { get; set; }
    public string? Error { get; set; }
}

public sealed class UpdateService
{
    public const string DefaultUpdateRepo = "AlphaMakesGames/tickrate-releases";

    private readonly string _repo;
    private readonly string _currentVersion;
    private readonly string? _exePathOverride;
    private readonly HttpClient _http;
    private readonly Action? _beforeRestart;
    private readonly Action? _requestExit;
    private readonly object _lock = new();

    private PeriodicTimer? _timer;
    private CancellationTokenSource? _cts;
    private Task? _loopTask;

    private UpdateStatusDto _status;
    private string? _downloadUrl;
    private string? _sha256AssetUrl;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private static readonly Regex RepoFormatRegex = new(
        @"^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$",
        RegexOptions.Compiled);

    public UpdateService(
        Action? beforeRestart = null,
        Action? requestExit = null,
        string? repoOverride = null,
        string? currentVersionOverride = null,
        HttpClient? httpClient = null,
        string? exePathOverride = null)
    {
        _beforeRestart = beforeRestart;
        _requestExit = requestExit;
        _exePathOverride = exePathOverride;

        _repo = NormalizeRepo(repoOverride ?? Environment.GetEnvironmentVariable("TICKRATE_UPDATE_REPO") ?? DefaultUpdateRepo);
        _currentVersion = !string.IsNullOrWhiteSpace(currentVersionOverride)
            ? CleanVersionString(currentVersionOverride)
            : GetCurrentAppVersion();

        _http = httpClient ?? new HttpClient
        {
            Timeout = TimeSpan.FromMinutes(10)
        };

        _status = new UpdateStatusDto
        {
            Configured = IsValidRepo(_repo),
            Repo = _repo,
            CurrentVersion = _currentVersion
        };
    }

    public void Start()
    {
        if (_cts != null || !_status.Configured) return;

        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        _timer = new PeriodicTimer(TimeSpan.FromHours(6));
        _loopTask = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(15), token);
                await CheckForUpdatesAsync(token);

                while (!token.IsCancellationRequested && await _timer.WaitForNextTickAsync(token))
                {
                    await CheckForUpdatesAsync(token);
                }
            }
            catch (OperationCanceledException) { }
            catch { }
        }, token);
    }

    public void Stop()
    {
        try
        {
            _cts?.Cancel();
            _loopTask?.Wait(2000);
        }
        catch { }
    }

    public UpdateStatusDto GetStatus()
    {
        lock (_lock)
        {
            return new UpdateStatusDto
            {
                Configured = _status.Configured,
                Repo = _status.Repo,
                CurrentVersion = _status.CurrentVersion,
                LatestVersion = _status.LatestVersion,
                UpdateAvailable = _status.UpdateAvailable,
                ReleaseUrl = _status.ReleaseUrl,
                ReleaseNotes = _status.ReleaseNotes,
                AssetName = _status.AssetName,
                AssetSizeBytes = _status.AssetSizeBytes,
                ExpectedSha256 = _status.ExpectedSha256,
                IsChecking = _status.IsChecking,
                IsInstalling = _status.IsInstalling,
                InstallStage = _status.InstallStage,
                DownloadProgressPercent = _status.DownloadProgressPercent,
                LastCheckedAtUtc = _status.LastCheckedAtUtc,
                Error = _status.Error
            };
        }
    }

    public async Task<UpdateStatusDto> CheckForUpdatesAsync(CancellationToken ct = default)
    {
        lock (_lock)
        {
            if (!_status.Configured)
            {
                _status.Error = null;
                return GetStatus();
            }
            if (_status.IsChecking || _status.IsInstalling)
            {
                return GetStatus();
            }
            _status.IsChecking = true;
            _status.Error = null;
        }

        try
        {
            string url = $"https://api.github.com/repos/{_repo}/releases/latest";
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.UserAgent.Add(new ProductInfoHeaderValue("TickRate", _currentVersion));
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));

            using var res = await _http.SendAsync(req, ct);
            string body = await res.Content.ReadAsStringAsync(ct);

            if (!res.IsSuccessStatusCode)
            {
                lock (_lock)
                {
                    _status.IsChecking = false;
                    _status.LastCheckedAtUtc = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
                    _status.Error = res.StatusCode == System.Net.HttpStatusCode.NotFound
                        ? "No published GitHub release found yet."
                        : $"Update check failed (HTTP {(int)res.StatusCode}).";
                }
                return GetStatus();
            }

            var parsed = ParseGitHubRelease(body, _currentVersion);
            lock (_lock)
            {
                _status.IsChecking = false;
                _status.LastCheckedAtUtc = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

                if (parsed == null)
                {
                    _status.UpdateAvailable = false;
                    _status.Error = "Release found, but no TickRate.exe asset was attached.";
                    _downloadUrl = null;
                    _sha256AssetUrl = null;
                }
                else
                {
                    _status.LatestVersion = parsed.Version;
                    _status.UpdateAvailable = parsed.IsNewer;
                    _status.ReleaseUrl = parsed.ReleaseUrl;
                    _status.ReleaseNotes = parsed.ReleaseNotes;
                    _status.AssetName = parsed.AssetName;
                    _status.AssetSizeBytes = parsed.AssetSizeBytes;
                    _status.ExpectedSha256 = parsed.ExpectedSha256;
                    _status.Error = null;
                    _downloadUrl = parsed.DownloadUrl;
                    _sha256AssetUrl = parsed.Sha256AssetUrl;
                }
            }
        }
        catch (Exception ex)
        {
            lock (_lock)
            {
                _status.IsChecking = false;
                _status.LastCheckedAtUtc = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
                _status.Error = $"Could not check for updates: {ex.Message}";
            }
        }

        return GetStatus();
    }

    public async Task<(bool Started, string Message)> StartInstallAsync()
    {
        string? downloadUrl;
        string? sha256Url;
        string? expectedSha256;
        long expectedSize;
        string targetExe;

        lock (_lock)
        {
            if (!_status.Configured)
            {
                return (false, "Update repository is not configured.");
            }
            if (_status.IsInstalling)
            {
                return (false, "An update is already downloading.");
            }
            if (!_status.UpdateAvailable || string.IsNullOrWhiteSpace(_downloadUrl))
            {
                return (false, "No update is currently available.");
            }

            targetExe = ResolveCurrentExePath();
            if (string.IsNullOrWhiteSpace(targetExe) || !File.Exists(targetExe))
            {
                return (false, "Could not locate the running TickRate.exe.");
            }

            string? targetDir = Path.GetDirectoryName(targetExe);
            if (string.IsNullOrWhiteSpace(targetDir) || !CanWriteToDirectory(targetDir))
            {
                return (false, "TickRate folder is read-only. Move TickRate.exe to a writable folder (e.g. your user folder) to auto-update.");
            }

            downloadUrl = _downloadUrl;
            sha256Url = _sha256AssetUrl;
            expectedSha256 = _status.ExpectedSha256;
            expectedSize = _status.AssetSizeBytes;

            _status.IsInstalling = true;
            _status.InstallStage = "downloading";
            _status.DownloadProgressPercent = 0;
            _status.Error = null;
        }

        _ = Task.Run(() => DownloadVerifyAndSwapAsync(targetExe, downloadUrl!, sha256Url, expectedSha256, expectedSize));
        await Task.CompletedTask;
        return (true, "Update started.");
    }

    private async Task DownloadVerifyAndSwapAsync(
        string targetExe,
        string downloadUrl,
        string? sha256Url,
        string? expectedSha256,
        long expectedSize)
    {
        string targetDir = Path.GetDirectoryName(targetExe)!;
        string tempNewExe = Path.Combine(targetDir, "TickRate.exe.new");
        string backupExe = Path.Combine(targetDir, "TickRate.exe.bak");

        try
        {
            TryDeleteFile(tempNewExe);

            using var req = new HttpRequestMessage(HttpMethod.Get, downloadUrl);
            req.Headers.UserAgent.Add(new ProductInfoHeaderValue("TickRate", _currentVersion));
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/octet-stream"));

            using var res = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead);
            res.EnsureSuccessStatusCode();

            long totalBytes = res.Content.Headers.ContentLength ?? expectedSize;
            long downloaded = 0;

            await using (var remoteStream = await res.Content.ReadAsStreamAsync())
            await using (var localStream = new FileStream(tempNewExe, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true))
            {
                byte[] buffer = new byte[81920];
                int read;
                while ((read = await remoteStream.ReadAsync(buffer)) > 0)
                {
                    await localStream.WriteAsync(buffer.AsMemory(0, read));
                    downloaded += read;

                    if (totalBytes > 0)
                    {
                        int pct = (int)Math.Clamp(downloaded * 100L / totalBytes, 0, 100);
                        lock (_lock)
                        {
                            _status.DownloadProgressPercent = pct;
                        }
                    }
                }
            }

            lock (_lock)
            {
                _status.InstallStage = "verifying";
                _status.DownloadProgressPercent = 100;
            }

            if (string.IsNullOrWhiteSpace(expectedSha256) && !string.IsNullOrWhiteSpace(sha256Url))
            {
                expectedSha256 = await FetchExpectedSha256Async(sha256Url);
            }

            var (valid, reason) = VerifyDownloadedExecutable(tempNewExe, expectedSize, expectedSha256);
            if (!valid)
            {
                TryDeleteFile(tempNewExe);
                SetInstallError(reason);
                return;
            }

            lock (_lock)
            {
                _status.InstallStage = "restarting";
            }

            try { _beforeRestart?.Invoke(); } catch { }

            int currentPid = Environment.ProcessId;
            string scriptPath = Path.Combine(Path.GetTempPath(), $"tickrate_updater_{currentPid}.ps1");
            string script = BuildSwapScript(currentPid, targetExe, tempNewExe, backupExe, scriptPath);
            File.WriteAllText(scriptPath, script, Encoding.UTF8);

            var psi = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = $"-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{scriptPath}\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden
            };
            Process.Start(psi);

            await Task.Delay(600);
            _requestExit?.Invoke();
        }
        catch (Exception ex)
        {
            TryDeleteFile(tempNewExe);
            SetInstallError($"Update failed: {ex.Message}");
        }
    }

    private void SetInstallError(string message)
    {
        lock (_lock)
        {
            _status.IsInstalling = false;
            _status.InstallStage = "error";
            _status.DownloadProgressPercent = 0;
            _status.Error = message;
        }
    }

    private async Task<string?> FetchExpectedSha256Async(string sha256Url)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, sha256Url);
            req.Headers.UserAgent.Add(new ProductInfoHeaderValue("TickRate", _currentVersion));
            using var res = await _http.SendAsync(req);
            if (!res.IsSuccessStatusCode) return null;
            string text = (await res.Content.ReadAsStringAsync()).Trim();
            var match = Regex.Match(text, @"\b([a-fA-F0-9]{64})\b");
            return match.Success ? match.Groups[1].Value.ToLowerInvariant() : null;
        }
        catch
        {
            return null;
        }
    }

    private string ResolveCurrentExePath()
    {
        if (!string.IsNullOrWhiteSpace(_exePathOverride)) return _exePathOverride;
        return Environment.ProcessPath ?? string.Empty;
    }

    private static bool CanWriteToDirectory(string dir)
    {
        try
        {
            string probe = Path.Combine(dir, $".tickrate_write_test_{Guid.NewGuid():N}");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch { }
    }

    private static string BuildSwapScript(int pid, string targetExe, string newExe, string backupExe, string scriptPath)
    {
        static string Esc(string s) => s.Replace("'", "''");
        string pTarget = Esc(targetExe);
        string pNew = Esc(newExe);
        string pBak = Esc(backupExe);
        string pSelf = Esc(scriptPath);
        string pWorkDir = Esc(Path.GetDirectoryName(targetExe) ?? "");

        return $@"
$targetPid = {pid}
$targetExe = '{pTarget}'
$newExe = '{pNew}'
$backupExe = '{pBak}'
$workDir = '{pWorkDir}'
$selfPath = '{pSelf}'

try {{
    # Wait up to 30s for the running TickRate process to exit cleanly
    for ($i = 0; $i -lt 60; $i++) {{
        $proc = Get-Process -Id $targetPid -ErrorAction SilentlyContinue
        if (-not $proc) {{ break }}
        Start-Sleep -Milliseconds 500
    }}

    Start-Sleep -Milliseconds 400

    if (-not (Test-Path $newExe)) {{ exit 1 }}

    # Safe backup + atomic swap with retries (handles brief antivirus scans)
    $swapped = $false
    for ($attempt = 0; $attempt -lt 10; $attempt++) {{
        try {{
            if (Test-Path $backupExe) {{ Remove-Item -Path $backupExe -Force -ErrorAction SilentlyContinue }}
            if (Test-Path $targetExe) {{ Move-Item -Path $targetExe -Destination $backupExe -Force -ErrorAction Stop }}
            Move-Item -Path $newExe -Destination $targetExe -Force -ErrorAction Stop
            $swapped = $true
            break
        }} catch {{
            # Roll back immediately if target was moved before the new move failed
            if ((-not (Test-Path $targetExe)) -and (Test-Path $backupExe)) {{
                try {{ Move-Item -Path $backupExe -Destination $targetExe -Force -ErrorAction SilentlyContinue }} catch {{}}
            }}
            Start-Sleep -Milliseconds 800
        }}
    }}

    if ($swapped) {{
        Remove-Item -Path $backupExe -Force -ErrorAction SilentlyContinue
        Start-Process -FilePath $targetExe -WorkingDirectory $workDir
    }} elseif (Test-Path $backupExe) {{
        Move-Item -Path $backupExe -Destination $targetExe -Force -ErrorAction SilentlyContinue
        Start-Process -FilePath $targetExe -WorkingDirectory $workDir
    }}
}} finally {{
    Remove-Item -Path $newExe -Force -ErrorAction SilentlyContinue
    Remove-Item -Path $selfPath -Force -ErrorAction SilentlyContinue
}}
";
    }

    public static string GetCurrentAppVersion()
    {
        var asm = Assembly.GetEntryAssembly() ?? Assembly.GetExecutingAssembly();
        var infoAttr = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>();
        if (!string.IsNullOrWhiteSpace(infoAttr?.InformationalVersion))
        {
            return CleanVersionString(infoAttr.InformationalVersion);
        }
        var ver = asm.GetName().Version;
        return ver != null ? $"{ver.Major}.{ver.Minor}.{Math.Max(0, ver.Build)}" : "1.0.0";
    }

    public static string CleanVersionString(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "0.0.0";
        string s = raw.Trim();
        int plusIdx = s.IndexOf('+');
        if (plusIdx > 0) s = s[..plusIdx];
        if (s.StartsWith("v", StringComparison.OrdinalIgnoreCase)) s = s[1..];
        int dashIdx = s.IndexOf('-');
        if (dashIdx > 0) s = s[..dashIdx];
        return s.Trim();
    }

    public static bool IsVersionNewer(string candidateRaw, string currentRaw)
    {
        string cClean = CleanVersionString(candidateRaw);
        string curClean = CleanVersionString(currentRaw);

        if (!Version.TryParse(NormalizeToSystemVersion(cClean), out var candidate)) return false;
        if (!Version.TryParse(NormalizeToSystemVersion(curClean), out var current)) return false;

        return candidate > current;
    }

    private static string NormalizeToSystemVersion(string s)
    {
        var parts = s.Split('.');
        return parts.Length switch
        {
            1 => $"{parts[0]}.0.0.0",
            2 => $"{parts[0]}.{parts[1]}.0.0",
            3 => $"{parts[0]}.{parts[1]}.{parts[2]}.0",
            _ => s
        };
    }

    public static string NormalizeRepo(string? repo)
    {
        if (string.IsNullOrWhiteSpace(repo)) return string.Empty;
        string trimmed = repo.Trim();
        if (trimmed.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed["https://github.com/".Length..];
        }
        trimmed = trimmed.Trim('/');
        if (trimmed.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed[..^4];
        }
        return trimmed;
    }

    public static bool IsValidRepo(string? repo) =>
        !string.IsNullOrWhiteSpace(repo) && RepoFormatRegex.IsMatch(repo);

    public sealed class ParsedReleaseInfo
    {
        public string Version { get; set; } = string.Empty;
        public bool IsNewer { get; set; }
        public string ReleaseUrl { get; set; } = string.Empty;
        public string ReleaseNotes { get; set; } = string.Empty;
        public string AssetName { get; set; } = string.Empty;
        public string DownloadUrl { get; set; } = string.Empty;
        public long AssetSizeBytes { get; set; }
        public string? ExpectedSha256 { get; set; }
        public string? Sha256AssetUrl { get; set; }
    }

    public static ParsedReleaseInfo? ParseGitHubRelease(string json, string currentVersion)
    {
        var release = JsonSerializer.Deserialize<GitHubReleaseDto>(json, JsonOptions);
        if (release == null || release.Draft || release.Prerelease || string.IsNullOrWhiteSpace(release.TagName))
        {
            return null;
        }

        var assets = release.Assets ?? new();
        var exeAsset = assets.FirstOrDefault(a =>
                           a.Name.Equals("TickRate.exe", StringComparison.OrdinalIgnoreCase))
                       ?? assets.FirstOrDefault(a =>
                           a.Name.StartsWith("TickRate", StringComparison.OrdinalIgnoreCase) &&
                           a.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase));

        if (exeAsset == null || string.IsNullOrWhiteSpace(exeAsset.BrowserDownloadUrl))
        {
            return null;
        }

        var shaAsset = assets.FirstOrDefault(a =>
            a.Name.Equals("TickRate.exe.sha256", StringComparison.OrdinalIgnoreCase) ||
            a.Name.Equals("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase));

        string? inlineSha = null;
        if (!string.IsNullOrWhiteSpace(exeAsset.Digest) &&
            exeAsset.Digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
        {
            string candidateHex = exeAsset.Digest["sha256:".Length..].Trim().ToLowerInvariant();
            if (candidateHex.Length == 64)
            {
                inlineSha = candidateHex;
            }
        }

        string latestVersion = CleanVersionString(release.TagName);
        return new ParsedReleaseInfo
        {
            Version = latestVersion,
            IsNewer = IsVersionNewer(latestVersion, currentVersion),
            ReleaseUrl = release.HtmlUrl ?? string.Empty,
            ReleaseNotes = (release.Body ?? string.Empty).Trim(),
            AssetName = exeAsset.Name,
            DownloadUrl = exeAsset.BrowserDownloadUrl,
            AssetSizeBytes = exeAsset.Size,
            ExpectedSha256 = inlineSha,
            Sha256AssetUrl = shaAsset?.BrowserDownloadUrl
        };
    }

    public static (bool Valid, string Reason) VerifyDownloadedExecutable(
        string filePath,
        long expectedSizeBytes,
        string? expectedSha256,
        long minSizeBytes = 5 * 1024 * 1024)
    {
        if (!File.Exists(filePath))
        {
            return (false, "Downloaded file is missing.");
        }

        var fi = new FileInfo(filePath);
        if (fi.Length < minSizeBytes)
        {
            return (false, "Downloaded file is unexpectedly small or incomplete.");
        }

        if (expectedSizeBytes > 0 && fi.Length != expectedSizeBytes)
        {
            return (false, $"Download size mismatch ({fi.Length} vs {expectedSizeBytes} bytes).");
        }

        using (var fs = File.OpenRead(filePath))
        {
            int b0 = fs.ReadByte();
            int b1 = fs.ReadByte();
            if (b0 != 'M' || b1 != 'Z')
            {
                return (false, "Downloaded file is not a valid Windows executable.");
            }
        }

        if (!string.IsNullOrWhiteSpace(expectedSha256))
        {
            string actual = ComputeSha256Hex(filePath);
            if (!actual.Equals(expectedSha256.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return (false, "Checksum verification failed (SHA-256 mismatch).");
            }
        }

        return (true, "ok");
    }

    public static string ComputeSha256Hex(string filePath)
    {
        using var sha = SHA256.Create();
        using var fs = File.OpenRead(filePath);
        byte[] hash = sha.ComputeHash(fs);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private sealed class GitHubReleaseDto
    {
        [JsonPropertyName("tag_name")]
        public string TagName { get; set; } = string.Empty;

        [JsonPropertyName("html_url")]
        public string? HtmlUrl { get; set; }

        [JsonPropertyName("body")]
        public string? Body { get; set; }

        [JsonPropertyName("draft")]
        public bool Draft { get; set; }

        [JsonPropertyName("prerelease")]
        public bool Prerelease { get; set; }

        [JsonPropertyName("assets")]
        public List<GitHubAssetDto>? Assets { get; set; }
    }

    private sealed class GitHubAssetDto
    {
        [JsonPropertyName("name")]
        public string Name { get; set; } = string.Empty;

        [JsonPropertyName("size")]
        public long Size { get; set; }

        [JsonPropertyName("digest")]
        public string? Digest { get; set; }

        [JsonPropertyName("browser_download_url")]
        public string BrowserDownloadUrl { get; set; } = string.Empty;
    }
}
