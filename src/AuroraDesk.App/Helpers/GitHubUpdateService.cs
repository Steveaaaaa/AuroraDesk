using System;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AuroraDesk.Core.Services;

namespace AuroraDesk.App.Helpers;

internal sealed record GitHubRelease(Version Version, Uri? PackageUrl);

internal static class GitHubUpdateService
{
    private const string Repository = "Steveaaaaa/AuroraDesk";
    internal const string ExecutableName = "AuroraDesk.exe";
    internal const string TapName = "AuroraDesk.TaskbarTap.dll";
    private const long PackageLimit = 512L * 1024 * 1024;
    private static readonly HttpClient Client = new() { Timeout = Timeout.InfiniteTimeSpan };

    public static Version InstalledVersion { get; } = ReleaseVersion.Parse(typeof(GitHubUpdateService).Assembly.GetName().Version?.ToString())!;
    [UnconditionalSuppressMessage("SingleFile", "IL3000", Justification = "An empty assembly location identifies the self-contained single-file package.")]
    public static bool IsPortableBuild => string.IsNullOrEmpty(typeof(GitHubUpdateService).Assembly.Location) &&
        string.Equals(Path.GetFileName(Environment.ProcessPath), ExecutableName, StringComparison.OrdinalIgnoreCase);

    public static string? InstalledTaskbarComponent
    {
        get
        {
            string path = Path.Combine(AppContext.BaseDirectory, $"AuroraDesk.TaskbarTap.{ReleaseVersion.Display(InstalledVersion)}.dll");
            return File.Exists(path) ? path : null;
        }
    }

    public static async Task<GitHubRelease?> CheckAsync(string? ignoredVersion, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        GitHubRelease? latest = null;
        for (int page = 1; ; page++)
        {
            using var request = CreateRequest(new Uri($"https://api.github.com/repos/{Repository}/releases?per_page=100&page={page}"));
            using var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            await using var body = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            using var document = await JsonDocument.ParseAsync(body, cancellationToken: timeout.Token).ConfigureAwait(false);

            foreach (var release in document.RootElement.EnumerateArray())
            {
                if (release.GetProperty("draft").GetBoolean()) continue;
                string? tag = release.GetProperty("tag_name").GetString();
                var version = ReleaseVersion.Parse(tag);
                if (version == null || !ReleaseVersion.ShouldOffer(version, InstalledVersion, ignoredVersion) ||
                    (latest != null && version < latest.Version)) continue;

                Uri? packageUrl = null;
                string packageName = ReleaseVersion.PackageName(version);
                foreach (var asset in release.GetProperty("assets").EnumerateArray())
                {
                    if (asset.GetProperty("name").GetString() != packageName) continue;
                    packageUrl = new Uri($"https://github.com/{Repository}/releases/download/{Uri.EscapeDataString(tag!)}/{packageName}");
                    break;
                }

                if (latest == null || version > latest.Version || (latest.PackageUrl == null && packageUrl != null))
                    latest = new GitHubRelease(version, packageUrl);
            }
            if (document.RootElement.GetArrayLength() < 100) return latest;
        }
    }

    public static async Task StageAndStartInstallerAsync(GitHubRelease release, IProgress<int> progress, CancellationToken cancellationToken)
    {
        if (!IsPortableBuild || release.PackageUrl == null) throw new InvalidOperationException("此版本不能自动安装。");
        string directory = Path.GetDirectoryName(Environment.ProcessPath!)!;
        string staging = Path.Combine(directory, UpdateInstaller.StagePrefix + Guid.NewGuid().ToString("N"));
        string zipPath = Path.Combine(staging, "update.zip");
        Directory.CreateDirectory(staging);
        bool handedOff = false;
        try
        {
            await DownloadAsync(release.PackageUrl, zipPath, progress, cancellationToken).ConfigureAwait(false);
            await ExtractAsync(zipPath, staging, cancellationToken).ConfigureAwait(false);
            var info = FileVersionInfo.GetVersionInfo(Path.Combine(staging, ExecutableName));
            var packagedVersion = new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart, info.FilePrivatePart);
            if (packagedVersion != release.Version)
                throw new InvalidDataException("安装包的程序版本和 Release 版本号不一致。");

            File.Delete(zipPath);
            cancellationToken.ThrowIfCancellationRequested();
            UpdateInstaller.Start(staging, release.Version);
            handedOff = true;
        }
        finally
        {
            if (!handedOff)
            {
                foreach (string name in new[] { "update.zip", ExecutableName, TapName, UpdateInstaller.HelperName })
                {
                    try { File.Delete(Path.Combine(staging, name)); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
                try { Directory.Delete(staging); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    private static HttpRequestMessage CreateRequest(Uri uri)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.UserAgent.ParseAdd("AuroraDesk/" + ReleaseVersion.Display(InstalledVersion));
        return request;
    }

    private static async Task DownloadAsync(Uri uri, string path, IProgress<int> progress, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(20));
        using var request = CreateRequest(uri);
        using var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        long? length = response.Content.Headers.ContentLength;
        if (length is > PackageLimit) throw new InvalidDataException("更新包太大，已停止下载。");

        await using var input = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
        await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
        byte[] buffer = new byte[81920];
        long written = 0;
        int lastProgress = -1;
        int count;
        while ((count = await input.ReadAsync(buffer, timeout.Token).ConfigureAwait(false)) > 0)
        {
            written += count;
            if (written > PackageLimit) throw new InvalidDataException("更新包太大，已停止下载。");
            await output.WriteAsync(buffer.AsMemory(0, count), timeout.Token).ConfigureAwait(false);
            if (length is > 0)
            {
                int percent = (int)Math.Clamp(written * 100 / length.Value, 0, 100);
                if (percent != lastProgress) progress.Report(lastProgress = percent);
            }
        }
        if (length.HasValue && written != length.Value) throw new InvalidDataException("更新包下载不完整。");
    }

    private static async Task ExtractAsync(string zipPath, string staging, CancellationToken cancellationToken)
    {
        using var archive = ZipFile.OpenRead(zipPath);
        foreach (string name in new[] { ExecutableName, TapName })
        {
            var entry = archive.GetEntry("AuroraDesk/" + name);
            if (entry == null || entry.Length <= 0 || entry.Length > PackageLimit)
                throw new InvalidDataException("更新包不完整：缺少或无法读取 " + name + "。");
            await using var input = entry.Open();
            await using var output = new FileStream(Path.Combine(staging, name), FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
            await input.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
            if (output.Length != entry.Length) throw new InvalidDataException("更新包中的文件大小不完整。");
        }
    }

}
