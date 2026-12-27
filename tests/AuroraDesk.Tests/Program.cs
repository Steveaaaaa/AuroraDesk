using System;
using System.IO;
using System.Linq;
using AuroraDesk.Core.Helpers;
using AuroraDesk.Core.Models;
using AuroraDesk.Core.Services;
using AuroraDesk.Native;

int passed = 0;
int failed = 0;

void AssertTrue(bool cond, string name)
{
    if (cond) { passed++; Console.WriteLine($"  [PASS] {name}"); }
    else { failed++; Console.Error.WriteLine($"  [FAIL] {name}"); }
}

Console.WriteLine("=== AuroraDesk.Core Automated Tests ===");

var installedVersion = ReleaseVersion.Parse("1.2.0")!;
var ignoredVersion = ReleaseVersion.Parse("v1.3.0")!;
var nextVersion = ReleaseVersion.Parse("v1.10.0")!;
AssertTrue(ReleaseVersion.Parse("v1.2") == installedVersion && ReleaseVersion.Parse("1.2.0.0") == installedVersion &&
    !ReleaseVersion.ShouldOffer(installedVersion, installedVersion, null), "Updates treat equivalent numeric versions as the same version");
AssertTrue(!ReleaseVersion.ShouldOffer(ignoredVersion, installedVersion, "1.3.0") &&
    !ReleaseVersion.ShouldOffer(ReleaseVersion.Parse("1.2.1")!, installedVersion, "1.3.0") &&
    ReleaseVersion.ShouldOffer(nextVersion, installedVersion, "1.3.0"), "Updates suppress ignored and older versions but offer the next numerical version");
AssertTrue(ReleaseVersion.Parse("nightly") == null && ReleaseVersion.PackageName(nextVersion) == "AuroraDesk_Portable_v1.10.0.zip",
    "Updates ignore non-version tags and determine the exact release asset name");

// 1. PinyinHelper Tests
AssertTrue(PinyinHelper.GetInitials("微信") == "wx", "Pinyin initials: 微信 -> wx");
AssertTrue(PinyinHelper.GetInitials("燕云十六声") == "yysls", "Pinyin initials: 燕云十六声 -> yysls");
AssertTrue(PinyinHelper.GetInitials("毕业论文2026") == "bylw2026", "Pinyin initials alphanumeric: 毕业论文2026");
AssertTrue(PinyinHelper.MatchScore("wx", "微信") >= 80, "MatchScore: wx matches 微信");
AssertTrue(PinyinHelper.MatchScore("yyls", "燕云十六声") > 0, "MatchScore subsequence: yyls matches 燕云十六声");
AssertTrue(PinyinHelper.MatchScore("zzzz", "微信") == 0, "MatchScore non-match returns 0");

// 2. MathEvaluator Tests
AssertTrue(MathEvaluator.TryEvaluate("128*1.25", out double r1) && Math.Abs(r1 - 160) < 1e-6, "Math: 128*1.25 == 160");
AssertTrue(MathEvaluator.TryEvaluate("(10+20)/3", out double r2) && Math.Abs(r2 - 10) < 1e-6, "Math: (10+20)/3 == 10");
AssertTrue(MathEvaluator.TryEvaluate("2^10", out double r3) && Math.Abs(r3 - 1024) < 1e-6, "Math: 2^10 == 1024");
AssertTrue(!MathEvaluator.TryEvaluate("10/0", out _), "Math: divide by zero rejected");
AssertTrue(!MathEvaluator.TryEvaluate("hello", out _), "Math: plain text rejected");

// 3. ClassifierService Tests (Template 1 & Template 2 + Engineering software)
var classifier = new ClassifierService();
var cfg1 = new AppConfig { Categories = ConfigService.GetTemplateCategories("1") };
var cfg2 = new AppConfig { Categories = ConfigService.GetTemplateCategories("2") };

AssertTrue(classifier.ClassifyItem(@"C:\Fake\MATLAB R2024b.lnk", cfg1) == "02_工科仿真与编程", "T1 Engineering: MATLAB");
AssertTrue(classifier.ClassifyItem(@"C:\Fake\SolidWorks 2024.lnk", cfg1) == "02_工科仿真与编程", "T1 Engineering: SolidWorks");
AssertTrue(classifier.ClassifyItem(@"C:\Fake\Keil uVision5.lnk", cfg2) == "02_工科软件与AI", "T2 Engineering: Keil uVision5");
AssertTrue(classifier.ClassifyItem(@"C:\Fake\IntelliJ IDEA.lnk", cfg2) == "01_开发工具与IDE", "T2 Dev: IntelliJ IDEA");
AssertTrue(classifier.ClassifyItem(@"C:\Fake\微信.lnk", cfg2) == "03_社交影音与浏览", "T2 Social: 微信");
AssertTrue(classifier.ClassifyItem(@"C:\Fake\Stardew Valley.url", cfg2) == "04_游戏与娱乐休闲", "T2 Game: .url");
AssertTrue(classifier.ClassifyItem(@"C:\Fake\毕业论文终稿.pdf", cfg1) == "01_课程学习与论文", "T1 Study: 毕业论文.pdf");
AssertTrue(classifier.ClassifyItem(@"C:\Fake\神秘未知文件夹", cfg1) == "08_其他与待整理", "T1 Fallback: unknown -> 08_其他与待整理");

// 3b. Additional industry templates (Design, Research, Finance, Gaming/Streaming, Minimalist)
var cfg3 = new AppConfig { Categories = ConfigService.GetTemplateCategories("3") };
var cfg4 = new AppConfig { Categories = ConfigService.GetTemplateCategories("4") };
var cfg5 = new AppConfig { Categories = ConfigService.GetTemplateCategories("5") };
var cfg6 = new AppConfig { Categories = ConfigService.GetTemplateCategories("6") };
var cfg7 = new AppConfig { Categories = ConfigService.GetTemplateCategories("7") };
AssertTrue(ConfigService.AvailableTemplates.Count >= 7, "AvailableTemplates provides 7 industry templates");
AssertTrue(classifier.ClassifyItem(@"C:\Fake\Adobe Photoshop 2025.lnk", cfg3) == "01_平面与UI设计", "T3 Design: Photoshop");
AssertTrue(classifier.ClassifyItem(@"C:\Fake\DaVinci Resolve.lnk", cfg3) == "02_视频剪辑与三维", "T3 Design: DaVinci Resolve");
AssertTrue(classifier.ClassifyItem(@"C:\Fake\Zotero.lnk", cfg4) == "01_文献与论文写作", "T4 Research: Zotero");
AssertTrue(classifier.ClassifyItem(@"C:\Fake\2026Q1财务报表.xlsx", cfg5) == "01_表格与财务软件", "T5 Finance: 财务报表.xlsx");
AssertTrue(classifier.ClassifyItem(@"C:\Fake\OBS Studio.lnk", cfg6) == "03_直播录屏与剪辑", "T6 Gaming/Streaming: OBS");
AssertTrue(classifier.ClassifyItem(@"C:\Fake\Visual Studio Code.lnk", cfg7) == "01_工作与学习", "T7 Minimalist: VS Code");

// 3c. ThemeCatalog presets
AssertTrue(ThemeCatalog.Presets.Count == 5 && ThemeCatalog.GetById(null).Id == "aurora-glass", "ThemeCatalog provides 5 distinct presets with aurora-glass default");
AssertTrue(ThemeCatalog.GetById("sakura-cream").ChromeStyle == ThemeChromeStyle.SakuraCream &&
           ThemeCatalog.GetById("sakura-cream").IsLightTheme &&
           ThemeCatalog.GetById("starlight-lilac").LayoutStyle == ThemeLayoutStyle.LilacHorizon &&
           ThemeCatalog.GetById("ink-paper").IsLightTheme &&
           ThemeCatalog.GetById("tactical-hud").LayoutStyle == ThemeLayoutStyle.TacticalCockpit,
           "ThemeCatalog maps Sakura Cream, Starlight Lilac, Ink Paper, and Tactical HUD accurately");

// 3d. GlobalHotkeyHelper parsing & preset validation
AssertTrue(GlobalHotkeyHelper.PresetHotkeys.All(p => GlobalHotkeyHelper.TryParseHotkey(p, out _, out _, out _)),
    "All GlobalHotkeyHelper preset hotkeys parse cleanly");
AssertTrue(GlobalHotkeyHelper.TryParseHotkey("ctrl + alt + q", out uint hkMod, out uint hkVk, out string hkCanon) &&
           hkMod == (0x0002 | 0x0001) && hkVk == 'Q' && hkCanon == "Ctrl+Alt+Q",
    "GlobalHotkeyHelper parses custom modifier+key combinations canonically");
AssertTrue(!GlobalHotkeyHelper.TryParseHotkey("Space", out _, out _, out _) &&
           !GlobalHotkeyHelper.TryParseHotkey("Alt+InvalidKey", out _, out _, out _),
    "GlobalHotkeyHelper rejects modifier-less or unknown key combinations");

// 4. UsageStatsService Tests
string tmpDir = Path.Combine(Path.GetTempPath(), "AuroraDeskTest_" + Guid.NewGuid().ToString("N")[..8]);
Directory.CreateDirectory(tmpDir);
try
{
    string f1 = Path.Combine(tmpDir, "AppA.txt");
    string f2 = Path.Combine(tmpDir, "AppB.txt");
    File.WriteAllText(f1, "a");
    File.WriteAllText(f2, "b");

    var stats = new UsageStatsService(tmpDir);
    stats.RecordLaunch(f1);
    stats.RecordLaunch(f1);
    System.Threading.Thread.Sleep(20);
    stats.RecordLaunch(f2);

    var recent = stats.GetRecent(8);
    var most = stats.GetMostUsed(8);
    AssertTrue(recent.Count == 2 && recent[0].Name == "AppB", "Recent order: AppB is latest");
    AssertTrue(most.Count == 2 && most[0].Name == "AppA" && most[0].Count == 2, "Most order: AppA has count 2");

    stats.TogglePin(f2);
    most = stats.GetMostUsed(8);
    AssertTrue(most[0].Name == "AppB", "Pinned item moves to top of MostUsed");

    stats.Flush();
    var reloaded = new UsageStatsService(tmpDir);
    AssertTrue(reloaded.GetMostUsed(8).Count == 2, "UsageStats persisted and reloaded cleanly");

    string openedFolder = Directory.CreateDirectory(Path.Combine(tmpDir, "OpenedFolder")).FullName;
    string unopenedFolder = Directory.CreateDirectory(Path.Combine(tmpDir, "UnopenedFolder")).FullName;
    string unopenedFile = Path.Combine(tmpDir, "A-Unopened.txt");
    File.WriteAllText(unopenedFile, "unopened");
    string[] drawerEntries = [unopenedFile, f1, unopenedFolder, f2, openedFolder];
    AssertTrue(reloaded.SortDrawerEntries(drawerEntries).SequenceEqual([f2, f1, openedFolder, unopenedFolder, unopenedFile]),
        "Drawer uses existing launch history and keeps original order for unused items");

    reloaded.RecordFolderOpen(openedFolder);
    AssertTrue(reloaded.SortDrawerEntries(drawerEntries)[0] == openedFolder && reloaded.GetRecent(8).Count == 2,
        "Opening a subfolder moves it to the top without adding it to the recent apps widget");
    reloaded.RecordLaunch(f2);
    reloaded.RecordLaunch(f1);
    AssertTrue(reloaded.SortDrawerEntries(drawerEntries).SequenceEqual([f1, f2, openedFolder, unopenedFolder, unopenedFile]),
        "The most recent click wins over pinning, item type, and previous usage");

    reloaded.Flush();
    AssertTrue(new UsageStatsService(tmpDir).SortDrawerEntries(drawerEntries).SequenceEqual([f1, f2, openedFolder, unopenedFolder, unopenedFile]),
        "Drawer retains its recent order after restart");

    string desktop = Directory.CreateDirectory(Path.Combine(tmpDir, "desktop")).FullName;
    string hub = Directory.CreateDirectory(Path.Combine(desktop, "DesktopHub")).FullName;
    string original = Path.Combine(desktop, "AuroraDeskKeepInPlace7857.pdf");
    File.WriteAllText(original, "desktop original");
    File.WriteAllText(Path.Combine(desktop, "desktop.ini"), "desktop metadata");
    var desktopConfig = new AppConfig
    {
        DesktopHubPath = hub,
        Categories = ConfigService.GetTemplateCategories("1"),
        KeepDesktopFilesInPlace = true,
        AutoTidyDesktop = true
    };
    string studyCategory = Path.Combine(hub, "01_课程学习与论文");
    var desktopIndex = new DesktopCategoryIndex(desktop, classifier);
    desktopIndex.Refresh(desktopConfig);
    AssertTrue(desktopIndex.Count == 1 && desktopIndex.GetEntries(studyCategory).SequenceEqual([original]),
        "In-place mode classifies desktop originals without listing DesktopHub or desktop.ini");
    var search = new SearchService();
    search.RebuildIndex(desktopConfig, desktopIndex);
    AssertTrue(search.Query("AuroraDeskKeepInPlace7857").Any(result => result.TargetPath == original),
        "In-place search opens the original desktop path");
    var backup = new BackupRestoreService(Path.Combine(tmpDir, "backup"));
    AssertTrue(backup.TidyDesktop(desktopConfig, classifier) == 0 && File.ReadAllText(original) == "desktop original" &&
        !Directory.Exists(studyCategory), "In-place mode bypasses moving even when auto-archive was enabled");
    desktopConfig.KeepDesktopFilesInPlace = false;
    desktopIndex.Refresh(desktopConfig);
    AssertTrue(desktopIndex.GetEntries(studyCategory).Count == 0, "Disabling in-place mode clears virtual entries without moving originals");

    // 5. Dual-desktop (Public Desktop), overrides, hidden items, subtitle/count sync, .url classification, safe tidy
    string publicDesktop = Directory.CreateDirectory(Path.Combine(tmpDir, "public_desktop")).FullName;
    string publicApp = Path.Combine(publicDesktop, "MATLAB R2026a.lnk");
    File.WriteAllText(publicApp, "fake-lnk");
    string tempDownloading = Path.Combine(publicDesktop, "Installer.crdownload");
    File.WriteAllText(tempDownloading, "partial");

    string steamUrl = Path.Combine(tmpDir, "CyberGame.url");
    File.WriteAllText(steamUrl, "[InternetShortcut]\r\nURL=steam://rungameid/12345\r\n");
    string webUrl = Path.Combine(tmpDir, "毕业论文参考.url");
    File.WriteAllText(webUrl, "[InternetShortcut]\r\nURL=https://arxiv.org/abs/1234\r\n");
    AssertTrue(classifier.ClassifyItem(steamUrl, cfg1) == "05_游戏与娱乐休闲", "URL shortcut with steam:// scheme classifies as game");
    AssertTrue(classifier.ClassifyItem(webUrl, cfg1) == "01_课程学习与论文", "Web https:// .url shortcut classifies by title instead of forcing game");
    AssertTrue(classifier.ClassifyItem(@"C:\Fake\backup_plan.txt", cfg1) == "06_个人与生活文档", "Word-boundary fix prevents 'backup' from matching AK game rule");
    AssertTrue(classifier.ClassifyItem(@"C:\Fake\digital_summary.docx", cfg1) == "03_常用办公与表格", "Word-boundary fix prevents 'digital' from matching Git dev rule");
    AssertTrue(classifier.ClassifyItem(@"C:\Fake\QQ群导出的实验报告.docx", cfg1) == "01_课程学习与论文", "Document separation prevents QQ-named report from being hijacked into social");

    AssertTrue(NowPlayingService.TryParseTrackTitle("晴天 - 周杰伦 - 网易云音乐", "网易云音乐", out var np1) &&
        np1.Title == "晴天" && np1.Artist == "周杰伦", "NowPlaying parses NetEase track and artist cleanly");
    AssertTrue(!NowPlayingService.TryParseTrackTitle("网易云音乐", "网易云音乐", out _),
        "NowPlaying ignores idle player window titles");
    AssertTrue(WeatherService.MapWmoCode(0, isDay: true) == ("晴", WeatherIconKind.ClearDay) &&
        WeatherService.MapWmoCode(0, isDay: false) == ("晴", WeatherIconKind.ClearNight) &&
        WeatherService.MapWmoCode(95, isDay: true) == ("雷阵雨", WeatherIconKind.Thunderstorm),
        "WeatherService maps WMO codes for day/night and precipitation accurately");
    AssertTrue(WeatherService.MapMetNorwaySymbol("clearsky_night") == ("晴", WeatherIconKind.ClearNight) &&
        WeatherService.MapMetNorwaySymbol("heavyrainandthunder") == ("雷阵雨", WeatherIconKind.Thunderstorm),
        "WeatherService maps MET Norway fallback symbols cleanly");
    AssertTrue(WeatherLocationCatalog.GetCitiesForCountry("CN").Count >= 50 &&
        WeatherLocationCatalog.FindCityByName("杭州市", "CN")?.City == "杭州" &&
        WeatherLocationCatalog.GetCitiesForCountry("JP").Any(c => c.City == "东京"),
        "WeatherLocationCatalog provides structured Country -> City options with exact coordinates");
    AssertTrue(HardwareTelemetryService.FormatSpeed(1536 * 1024) == "1.5 M/s",
        "HardwareTelemetryService formats network throughput cleanly");
    AssertTrue(SearchService.TryExtractFileOnlyPrefix("f: 论文 .pdf", out string fq) && fq == "论文 .pdf" &&
        !SearchService.TryExtractFileOnlyPrefix("微信", out _),
        "SearchService parses f:/file: prefix for file-only full-disk search");
    AssertTrue(search.Query("AuroraDeskKeepInPlace7857 .pdf").Any(r => r.TargetPath == original) &&
        !search.Query("AuroraDeskKeepInPlace7857 .docx").Any(),
        "SearchService supports multi-term AND matching with extension filtering");

    var dualIndex = new DesktopCategoryIndex(desktop, classifier, publicDesktop);
    desktopConfig.KeepDesktopFilesInPlace = false;
    desktopConfig.IncludePublicDesktop = true;
    dualIndex.Refresh(desktopConfig);
    string engCategory = Path.Combine(hub, "02_工科仿真与编程");
    AssertTrue(dualIndex.GetEntries(engCategory).Contains(publicApp, StringComparer.OrdinalIgnoreCase) &&
        dualIndex.IsPublicDesktopEntry(publicApp) &&
        dualIndex.Count == 1,
        "Public desktop shortcuts are indexed even in move mode while skipping .crdownload temp files");

    search.RebuildIndex(desktopConfig, dualIndex);
    AssertTrue(search.Query("MATLAB").Any(result => string.Equals(result.TargetPath, publicApp, StringComparison.OrdinalIgnoreCase)),
        "Search indexes public desktop shortcuts even when in-place mode is off");

    DesktopCategoryIndex.SetCategoryOverride(desktopConfig, publicApp, "08_其他与待整理");
    dualIndex.Refresh(desktopConfig);
    string otherCategory = Path.Combine(hub, "08_其他与待整理");
    AssertTrue(dualIndex.GetEntries(otherCategory).Contains(publicApp, StringComparer.OrdinalIgnoreCase) &&
        !dualIndex.GetEntries(engCategory).Contains(publicApp, StringComparer.OrdinalIgnoreCase),
        "Manual category override moves virtual/public desktop shortcut to chosen category");

    DesktopCategoryIndex.HideItem(desktopConfig, publicApp);
    dualIndex.Refresh(desktopConfig);
    AssertTrue(dualIndex.Count == 0 && File.Exists(publicApp),
        "Hiding a virtual desktop item removes it from drawers without deleting original");

    var staleCat = new CategoryDef { FolderName = "02_工科仿真与编程", Title = "工科", Subtitle = "已收录 11 个项目" };
    var customCat = new CategoryDef { FolderName = "02_工科仿真与编程", Title = "工科", Subtitle = "MATLAB · CAD" };
    AssertTrue(CategoryEntryHelper.IsAutoGeneratedSubtitle(staleCat.Subtitle) &&
        !CategoryEntryHelper.IsAutoGeneratedSubtitle(customCat.Subtitle),
        "CategoryEntryHelper distinguishes legacy static count subtitles from custom descriptions");
    string liveSub = CategoryEntryHelper.ResolveCardSubtitle(staleCat, [publicApp], reloaded);
    AssertTrue(liveSub.Contains("MATLAB R2026a", StringComparison.OrdinalIgnoreCase) && !liveSub.Contains("11"),
        "Legacy static count subtitle dynamically renders live item preview");
    AssertTrue(CategoryEntryHelper.ResolveCardSubtitle(customCat, [publicApp], reloaded) == "MATLAB · CAD",
        "Custom category subtitle is preserved intact");

    // Safe tidy protects DesktopHub inside desktop and reports locked files instead of losing them
    string lockedFile = Path.Combine(desktop, "LockedInstall.txt");
    File.WriteAllText(lockedFile, "busy");
    using (var lockStream = new FileStream(lockedFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
    {
        var tidyRes = backup.TidyDesktopDetailed(desktopConfig, classifier, includePublicDesktop: false, desktopOverride: desktop);
        AssertTrue(tidyRes.SkippedLockedCount >= 1 && Directory.Exists(hub) && File.Exists(lockedFile),
            "Safe tidy never moves DesktopHub itself and reports locked files for retry");
    }

    // DiskFileIndexService tests (Everything-class syntax, realtime watcher, binary cache, Pinyin, noise exclusion)
    string diskRoot = Directory.CreateDirectory(Path.Combine(tmpDir, "disk_root")).FullName;
    string diskSub = Directory.CreateDirectory(Path.Combine(diskRoot, "reports_sub")).FullName;
    string diskData = Directory.CreateDirectory(Path.Combine(tmpDir, "disk_data")).FullName;
    string paperFile = Path.Combine(diskRoot, "毕业论文答辩终稿2026.pdf");
    string draftFile = Path.Combine(diskRoot, "毕业论文草稿2026.pdf");
    string sheetFile = Path.Combine(diskSub, "年度预算表.xlsx");
    File.WriteAllText(paperFile, "pdf");
    File.WriteAllText(draftFile, "draft");
    File.WriteAllText(sheetFile, "xlsx");
    string noiseDir = Directory.CreateDirectory(Path.Combine(diskRoot, "node_modules")).FullName;
    File.WriteAllText(Path.Combine(noiseDir, "毕业论文答辩终稿2026.pdf"), "noise");

    using (var diskIdx = new DiskFileIndexService(diskData, [diskRoot]))
    {
        diskIdx.BuildSync();
        AssertTrue(diskIdx.IndexedCount == 4, "DiskFileIndex skips node_modules noise and indexes user files and folders");
        AssertTrue(diskIdx.Search("bylw .pdf !草稿", 5).Select(r => r.FullPath).SequenceEqual([paperFile]),
            "DiskFileIndex supports Pinyin + extension + !NOT exclusion");
        AssertTrue(diskIdx.Search("ext:xlsx|pdf !草稿", 10).Count == 2,
            "DiskFileIndex supports ext: multi-extension OR and !NOT");
        AssertTrue(diskIdx.Search("folder:reports", 5).Select(r => r.FullPath).SequenceEqual([diskSub]),
            "DiskFileIndex supports folder: filter");
        AssertTrue(diskIdx.Search("*终稿*2026.pdf", 5).Select(r => r.FullPath).SequenceEqual([paperFile]),
            "DiskFileIndex supports * wildcard matching");
        AssertTrue(diskIdx.Search("path:reports_sub .xlsx", 5).Select(r => r.FullPath).SequenceEqual([sheetFile]),
            "DiskFileIndex supports path: matching");

        // Realtime watcher detects brand-new & deleted files within <1s without full rescan
        diskIdx.StartRealtimeWatchers();
        string brandNew = Path.Combine(diskRoot, "即时新建测试文件.txt");
        File.WriteAllText(brandNew, "live");
        System.Threading.Thread.Sleep(250);
        AssertTrue(diskIdx.Search("即时新建测试", 5).Any(r => r.FullPath == brandNew),
            "DiskFileIndex realtime watcher indexes newly created file immediately");
        File.Delete(brandNew);
        System.Threading.Thread.Sleep(250);
        AssertTrue(!diskIdx.Search("即时新建测试", 5).Any(r => r.FullPath == brandNew),
            "DiskFileIndex realtime watcher removes deleted file immediately");

        // 1. Moving/dropping a populated folder recursively ingests its child files immediately
        string externalStaging = Directory.CreateDirectory(Path.Combine(tmpDir, "outside_staging")).FullName;
        string droppedSrc = Directory.CreateDirectory(Path.Combine(externalStaging, "解压素材包")).FullName;
        File.WriteAllText(Path.Combine(droppedSrc, "海报封面最终版.psd"), "psd");
        string droppedDst = Path.Combine(diskRoot, "解压素材包");
        Directory.Move(droppedSrc, droppedDst);
        System.Threading.Thread.Sleep(350);
        string droppedChild = Path.Combine(droppedDst, "海报封面最终版.psd");
        AssertTrue(diskIdx.Search("海报封面最终版", 5).Any(r => r.FullPath == droppedChild),
            "DiskFileIndex recursively ingests child files when a folder is moved/extracted in");

        // 2. Renaming a folder propagates updated paths to all indexed descendants
        string renamedDir = Path.Combine(diskRoot, "reports_renamed");
        Directory.Move(diskSub, renamedDir);
        System.Threading.Thread.Sleep(300);
        string renamedSheet = Path.Combine(renamedDir, "年度预算表.xlsx");
        AssertTrue(diskIdx.Search("年度预算表", 5).Any(r => r.FullPath == renamedSheet) &&
                   !diskIdx.Search("年度预算表", 5).Any(r => r.FullPath == sheetFile),
            "DiskFileIndex propagates folder rename to all descendant file paths");

        // 3. Deleting a folder removes all descendant files from search results immediately
        Directory.Delete(droppedDst, recursive: true);
        System.Threading.Thread.Sleep(300);
        AssertTrue(!diskIdx.Search("海报封面最终版", 5).Any(),
            "DiskFileIndex removes descendant files immediately when parent folder is deleted");

        // 4. Newly created realtime file persists to disk_index.bin on Dispose and survives restart without rescan
        string persistedLive = Path.Combine(diskRoot, "重启后仍在的新文件.txt");
        File.WriteAllText(persistedLive, "persist");
        System.Threading.Thread.Sleep(250);

        search.AttachDiskIndex(diskIdx);
        var asyncResults = search.QueryWithSystemFilesAsync("f: bylw .pdf !草稿", 5).GetAwaiter().GetResult();
        AssertTrue(asyncResults.Any(r => r.TargetPath == paperFile) && !asyncResults.Any(r => r.TargetPath == draftFile),
            "SearchService queries standalone built-in full-disk index with advanced syntax");
    }

    AssertTrue(File.Exists(Path.Combine(diskData, "disk_index.bin")),
        "DiskFileIndex persists compact binary cache for instant startup");

    using (var reloadedIdx = new DiskFileIndexService(diskData, [diskRoot]))
    {
        bool loaded = reloadedIdx.LoadCacheSync();
        string persistedPath = Path.Combine(diskRoot, "重启后仍在的新文件.txt");
        AssertTrue(loaded && reloadedIdx.Search("重启后仍在的新文件", 5).Any(r => r.FullPath == persistedPath),
            "DiskFileIndex persists realtime additions to binary cache across restarts");

        // Simulate offline changes while app was closed: add a new file & delete an existing cached file
        string offlineAdded = Path.Combine(diskRoot, "离线下载的会议纪要.docx");
        File.WriteAllText(offlineAdded, "offline");
        File.Delete(persistedPath);

        int reconciled = reloadedIdx.ReconcileHotFolders();
        AssertTrue(reconciled >= 2 &&
                   reloadedIdx.Search("离线下载的会议纪要", 5).Any(r => r.FullPath == offlineAdded) &&
                   !reloadedIdx.Search("重启后仍在的新文件", 5).Any(),
            "DiskFileIndex startup hot-folder reconciliation syncs offline additions and deletions");
    }

    string legacyDir = Path.Combine(tmpDir, "legacy");
    string configDir = Path.Combine(tmpDir, "settings");
    var legacyConfig = new ConfigService(legacyDir);
    legacyConfig.Current.Initialized = true;
    legacyConfig.Current.AutoStart = false;
    legacyConfig.Current.KeepDesktopFilesInPlace = true;
    legacyConfig.Current.HideDesktopIcons = false;
    legacyConfig.Current.EnableTaskbarTransparency = false;
    legacyConfig.Current.TaskbarMode = "Acrylic";
    legacyConfig.Current.TaskbarDarkOnMaximize = false;
    legacyConfig.Current.GlassOpacity = 0.71;
    legacyConfig.Current.LeftRecentPos = new() { Left = 73, Top = 140, HasCustomPosition = true };
    legacyConfig.Save();

    var migrated = new ConfigService(configDir, legacyDir);
    AssertTrue(migrated.Current.Initialized && !migrated.Current.EnableTaskbarTransparency &&
        migrated.Current.TaskbarMode == "Acrylic" && !migrated.Current.TaskbarDarkOnMaximize,
        "Config migrates active settings from the old installation");
    AssertTrue(!migrated.Current.AutoStart && !migrated.Current.HideDesktopIcons && migrated.Current.KeepDesktopFilesInPlace &&
        migrated.Current.LeftRecentPos.Left == 73 && migrated.Current.LeftRecentPos.HasCustomPosition,
        "Config restores system toggles and custom widget positions");

    migrated.Current.TaskbarMode = "Translucent";
    migrated.Save();
    var anotherLaunch = new ConfigService(configDir, Path.Combine(tmpDir, "other-copy"));
    AssertTrue(anotherLaunch.Current.TaskbarMode == "Translucent" && anotherLaunch.Current.GlassOpacity == 0.71,
        "Config survives save and restart from a different installation");
    File.WriteAllText(Path.Combine(configDir, "config.json"), "{incomplete");
    var recovered = new ConfigService(configDir);
    AssertTrue(recovered.Current.TaskbarMode == "Acrylic" && recovered.Current.Initialized,
        "Config recovers previous settings when the main file is damaged");
    AssertTrue(new ConfigService(configDir).Current.TaskbarMode == "Acrylic" &&
        Directory.GetFiles(configDir, "*.tmp").Length == 0,
        "Config repairs the main file without leaving partial writes");
}
finally
{
    string resolvedTemp = Path.GetFullPath(tmpDir);
    string tempRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()));
    if (Path.GetDirectoryName(resolvedTemp)?.Equals(tempRoot, StringComparison.OrdinalIgnoreCase) == true)
        Directory.Delete(resolvedTemp, true);
}

Console.WriteLine($"\nSummary: {passed} passed, {failed} failed.");
return failed == 0 ? 0 : 1;
