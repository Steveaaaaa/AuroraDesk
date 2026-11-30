using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Windows;
using AuroraDesk.App.Helpers;
using AuroraDesk.Core.Services;

namespace AuroraDesk.App.Windows;

public partial class UpdateWindow : Window
{
    private readonly GitHubRelease _release;
    private readonly ConfigService _config;
    private readonly bool _canInstall;
    private CancellationTokenSource? _download;

    internal UpdateWindow(GitHubRelease release, ConfigService config)
    {
        _release = release;
        _config = config;
        _canInstall = GitHubUpdateService.IsPortableBuild && release.PackageUrl != null;
        InitializeComponent();
        VersionText.Text = $"当前 {ReleaseVersion.Display(GitHubUpdateService.InstalledVersion)}  →  新版 {ReleaseVersion.Display(release.Version)}";
        if (!_canInstall)
        {
            StatusText.Text = "当前没有可自动安装的更新包。你可以到 GitHub 发布页查看这个版本。";
            DownloadButton.Content = "查看发布页";
        }

        Closing += (_, args) =>
        {
            if (_download == null) return;
            args.Cancel = true;
            CancelDownload();
        };
    }

    private void Skip_Click(object sender, RoutedEventArgs args)
    {
        string? previous = _config.Current.IgnoredUpdateVersion;
        _config.Current.IgnoredUpdateVersion = ReleaseVersion.Display(_release.Version);
        try
        {
            _config.Save();
            Close();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            _config.Current.IgnoredUpdateVersion = previous;
            StatusText.Text = "无法保存忽略记录。可以点「稍后」关闭，或检查设置目录的写入权限。";
        }
    }

    private void Later_Click(object sender, RoutedEventArgs args)
    {
        if (_download == null) Close();
        else CancelDownload();
    }

    private void CancelDownload()
    {
        _download?.Cancel();
        LaterButton.IsEnabled = false;
        StatusText.Text = "正在取消下载…";
    }

    private async void Download_Click(object sender, RoutedEventArgs args)
    {
        if (!_canInstall)
        {
            try
            {
                Process.Start(new ProcessStartInfo("https://github.com/Steveaaaaa/AuroraDesk/releases") { UseShellExecute = true })?.Dispose();
            }
            catch (System.ComponentModel.Win32Exception)
            {
                StatusText.Text = "无法打开浏览器。请访问 github.com/Steveaaaaa/AuroraDesk/releases。";
            }
            return;
        }
        if (_download != null) return;

        using var cancellation = new CancellationTokenSource();
        _download = cancellation;
        DownloadButton.IsEnabled = false;
        SkipButton.IsEnabled = false;
        LaterButton.Content = "取消下载";
        DownloadProgress.IsIndeterminate = true;
        DownloadProgress.Visibility = Visibility.Visible;
        StatusText.Text = "正在从 GitHub 下载更新…";
        var progress = new Progress<int>(percent =>
        {
            if (_download != cancellation || cancellation.IsCancellationRequested) return;
            DownloadProgress.IsIndeterminate = percent == 100;
            DownloadProgress.Value = percent;
            StatusText.Text = percent == 100 ? "正在准备安装…" : $"正在下载更新… {percent}%";
        });

        bool installStarted = false;
        try
        {
            await GitHubUpdateService.StageAndStartInstallerAsync(_release, progress, cancellation.Token);
            installStarted = true;
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = cancellation.IsCancellationRequested ? "已取消更新，当前版本没有改动。" : "下载超时，请稍后重试。";
        }
        catch (HttpRequestException)
        {
            StatusText.Text = "无法下载更新。请检查网络，或稍后重试。";
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or
                                     InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            StatusText.Text = "未能准备更新，当前版本没有改动。" +
                              (error is InvalidDataException ? "\n" + error.Message : "请确认 AuroraDesk 所在目录可写，再试一次。");
        }
        finally
        {
            _download = null;
            DownloadProgress.Visibility = Visibility.Collapsed;
            DownloadButton.IsEnabled = !installStarted;
            SkipButton.IsEnabled = !installStarted;
            LaterButton.IsEnabled = !installStarted;
            LaterButton.Content = "稍后";
        }

        if (installStarted) System.Windows.Application.Current.Shutdown();
    }
}
