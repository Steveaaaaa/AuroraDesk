using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using AuroraDesk.Core.Models;
using AuroraDesk.Native;

namespace AuroraDesk.Core.Services;

public sealed class ClassifierService
{
    private enum DomainBucket
    {
        Dev,
        Engineering,
        Design,
        FinanceOffice,
        Social,
        Game,
        StudyDoc,
        OfficeDoc,
        PersonalMedia,
        Tools
    }

    private static readonly HashSet<string> DocumentOrMediaExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".pdf", ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx", ".csv", ".txt", ".md", ".rtf",
        ".wps", ".et", ".dps", ".jpg", ".jpeg", ".png", ".bmp", ".gif", ".webp", ".svg", ".ico",
        ".mp3", ".flac", ".wav", ".aac", ".ogg", ".mp4", ".mkv", ".avi", ".mov", ".wmv",
        ".zip", ".7z", ".rar", ".tar", ".gz", ".iso",
        ".py", ".java", ".js", ".ts", ".c", ".cpp", ".h", ".hpp", ".cs", ".go", ".rs", ".sql",
        ".json", ".yaml", ".yml", ".xml", ".html", ".css", ".sh", ".ps1", ".bat",
        ".m", ".slx", ".dwg", ".dxf", ".step", ".stp", ".sldprt", ".sldasm"
    };

    private static readonly HashSet<string> GenericPublishers = new(StringComparer.OrdinalIgnoreCase)
    {
        "Microsoft", "Microsoft Corporation", "Google", "Google LLC", "Apple", "Apple Inc.",
        "Tencent", "Tencent Technology", "ByteDance", "Adobe", "Adobe Inc.", "Oracle", "Unknown"
    };

    // Strict word-boundary regexes to prevent substring false positives (e.g. "backup" matching "AK" or "digital" matching "Git")
    private static readonly Regex ReEngMech = new(
        @"AutoCAD|\bacad\b|SolidWorks|SLDWORKS|CATIA|\bCreo\b|\bProE\b|Inventor|Revit|SketchUp|Rhino|PKPM|天正|TArch|广联达|CAXA|Mastercam|3ds\s*Max|Blender|ANSYS|Fluent|Workbench|Abaqus|COMSOL|Adams|Simpack|MATLAB|Simulink|OriginLab|OriginPro|Mathematica|Maple|SPSS|Minitab|Aspen|ChemDraw|VASP|Materials\s*Studio|MathWorks|Autodesk|Dassault|Siemens",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex ReEngElec = new(
        @"\bKeil\b|uVision|\bMDK\b|STM32|CubeMX|Proteus|Multisim|Altium|OrCAD|Cadence|Allegro|KiCad|立创|LCEDA|Quartus|Vivado|Xilinx|Modelsim|LabVIEW|TIA\s*Portal|博途|GX\s*Works|\bPLC\b|XCOM|SSCOM|串口|MobaXterm|SecureCRT|Xshell|Putty|WinSCP|J-Flash|ST-LINK|Saleae|National\s*Instruments|STMicroelectronics|Keysight",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex ReDev = new(
        @"Code\.exe|VS\s*Code|Visual\s*Studio|IntelliJ|PyCharm|CLion|WebStorm|GoLand|DataGrip|Rider|Android\s*Studio|JetBrains|Eclipse|Dev-C\+\+|CodeBlocks|Anaconda|Miniconda|Jupyter|Spyder|Docker|VMware|VirtualBox|\bGit\b|GitHub|Postman|Apifox|Apipost|DBeaver|Navicat|SQLyog|MySQL|Redis|FinalShell|DeepSeek|Gemini|ChatGPT|Claude|Kimi|Cursor|Anysphere|Anthropic|OpenAI|Antigravity|Trae|Node\.js|Python|LightC|Harness|WorkBuddy|牛客",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex ReSciDoc = new(
        @"Zotero|EndNote|NoteExpress|CAJViewer|知网|Overleaf|TeXstudio|MikTeX|LaTeX|Visio|Draw\.io|XMind|Obsidian|Typora|Notion|简历|面经|论文|毕设|课程|实验|报告|讲义|复习|考研|笔记|学习|合同",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex ReSocial = new(
        @"\bQQ\b|微信|WeChat|Weixin|\bTIM\b|钉钉|DingTalk|飞书|Feishu|腾讯会议|WeMeeting|\bZoom\b|Discord|Telegram|Chrome|Edge|Firefox|Brave|浏览器|夸克|百度网盘|阿里云盘|OneDrive|音乐|Music|Spotify|网易云|CloudMusic|酷狗|KuGou|酷我|视频|Bilibili|哔哩哔哩|抖音|Douyin|爱奇艺|iQIYI|Clash|v2ray|FxSound|PotPlayer|\bVLC\b|\bOBS\b|猫猫云|随云",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex ReGame = new(
        @"Steam|steamapps|Valve|WeGame|Epic\s*Games|Ubisoft|Riot\s*Games|Battle\.net|Blizzard|Electronic\s*Arts|miHoYo|HoYoverse|Cognosphere|Kuro\s*Game|Hypergryph|Mojang|CD\s*PROJEKT|Rockstar|Bethesda|FromSoftware|Capcom|Paradox|Krafton|Bungie|原神|鸣潮|星穹|绝区零|英雄联盟|League\s*of\s*Legends|Valorant|无畏契约|\bCS2\b|\bCSGO\b|Minecraft|\bPCL2?\b|ModOrganizer|\bApex\b|\bPUBG\b|永劫|三角洲|黑神话|加速器|雷神|UU加速器|\bUU\b|AK加速器|MuMu|雷电|游戏|Slay|Skyrim|Witcher|Cyberpunk|燕云|王者|Stardew|Elden\s*Ring|Hollow\s*Knight|Baldur",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex ReTools = new(
        @"卡巴斯基|Kaspersky|火绒|Huorong|360|电脑管家|图吧|DiskGenius|Bandizip|Bandisoft|7-Zip|WinRAR|Everything|voidtools|Geek\s*Uninstaller|Uninstall|NVIDIA|RTX|驱动|ToDesk|向日葵|Sunlogin|Oray|PowerToys|HWiNFO|CPU-Z|GPU-Z|CrystalDisk|Rufus|CCleaner|Snipaste|PixPin",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex ReDesign = new(
        @"Photoshop|Illustrator|Premiere|After\s*Effects|InDesign|Lightroom|Audition|Figma|Sketch|CorelDRAW|Affinity|Canva|Pixso|MasterGo|即时设计|墨刀|蓝湖|Eagle|DaVinci|达芬奇|剪映|CapCut|Cinema\s*4D|\bC4D\b|\bMaya\b|ZBrush|Houdini|Substance|KeyShot|Capture\s*One|Krita|Clip\s*Studio",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex ReFinance = new(
        @"金蝶|用友|税控|电子税务|开票|Power\s*BI|Tableau|千牛|旺旺|店小秘|聚水潭|报销|对账|发票|财务|工资表|预算表",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex ReGameUrlScheme = new(
        @"^(steam|com\.epicgames\.launcher|epicgames|uplay|ubisoft|battlenet|wegame|riotclient|xbox|origin|ea|gog)://",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public string ClassifyItem(string fullPath, AppConfig config)
    {
        // 0. Check explicit user category overrides first (full path, then file name)
        if (config.CategoryOverrides is { Count: > 0 })
        {
            string normalizedFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(fullPath));
            string fileNameOnly = Path.GetFileName(normalizedFull);
            if ((config.CategoryOverrides.TryGetValue(normalizedFull, out var overrideFolder) ||
                 config.CategoryOverrides.TryGetValue(fileNameOnly, out overrideFolder)) &&
                CategoryExists(config, overrideFolder))
            {
                return overrideFolder;
            }
        }

        string name = Path.GetFileName(fullPath);
        string ext = Path.GetExtension(fullPath).ToLowerInvariant();
        bool isDocumentOrMedia = !string.IsNullOrEmpty(ext) && DocumentOrMediaExts.Contains(ext);

        string targetPath = "";
        string targetInfo = "";
        string publisher = "";
        bool isWebUrlShortcut = false;
        bool isGameUrlShortcut = false;

        if (ext == ".lnk")
        {
            var info = ShortcutResolver.ResolveLnkDetailed(fullPath);
            targetPath = info.TargetPath;
            var pe = ShortcutResolver.ReadPeMetadata(targetPath);
            publisher = pe.CompanyName;
            targetInfo = $"{info.TargetPath} {info.Description} {info.Arguments} {info.WorkingDirectory} {info.IconLocation} {pe.CompanyName} {pe.ProductName} {pe.FileDescription}";
        }
        else if (ext == ".exe")
        {
            targetPath = fullPath;
            var pe = ShortcutResolver.ReadPeMetadata(fullPath);
            publisher = pe.CompanyName;
            targetInfo = $"{pe.CompanyName} {pe.ProductName} {pe.FileDescription}";
        }
        else if (ext == ".url")
        {
            if (File.Exists(fullPath))
            {
                var (url, iconFile) = ShortcutResolver.ResolveUrlShortcut(fullPath);
                targetInfo = $"{url} {iconFile}";
                if (ReGameUrlScheme.IsMatch(url)) isGameUrlShortcut = true;
                else if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                         url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                    isWebUrlShortcut = true;
                else
                    isGameUrlShortcut = true;
            }
            else
            {
                isGameUrlShortcut = true;
            }
        }

        string probe = $"{name} {targetInfo}";

        // 1. Check user custom category keywords first
        foreach (var cat in config.Categories)
        {
            if (!string.IsNullOrWhiteSpace(cat.Keywords))
            {
                var kws = cat.Keywords.Split([',', '，', ';', '；'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                if (kws.Any(k => probe.Contains(k, StringComparison.OrdinalIgnoreCase)))
                {
                    return cat.FolderName;
                }
            }
        }

        // 1b. Strong study/paper/resume document semantics beat generic office extensions (e.g. "实验报告.docx", "个人简历.docx")
        if (isDocumentOrMedia && ReSciDoc.IsMatch(name))
        {
            var studyCat = MapBucketToCategory(DomainBucket.StudyDoc, config);
            if (studyCat != null) return studyCat;
        }

        // 1c. Check category configured extensions
        if (!string.IsNullOrEmpty(ext))
        {
            foreach (var cat in config.Categories)
            {
                if (string.IsNullOrWhiteSpace(cat.Extensions)) continue;
                if (ext == ".url" && isWebUrlShortcut) continue;
                var exts = cat.Extensions.Split([',', '，', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                if (exts.Any(e => string.Equals(e.StartsWith('.') ? e : "." + e, ext, StringComparison.OrdinalIgnoreCase)))
                {
                    return cat.FolderName;
                }
            }
        }

        // 2. Check locally learned publisher preferences (from previous manual user moves)
        if (!string.IsNullOrWhiteSpace(publisher) &&
            config.PublisherCategoryPreferences is { Count: > 0 } &&
            config.PublisherCategoryPreferences.TryGetValue(publisher, out var learnedFolder) &&
            CategoryExists(config, learnedFolder))
        {
            return learnedFolder;
        }

        // 3. Separate document/media classification so filenames like "QQ导出的作业.docx" are never hijacked as social/game apps
        if (isDocumentOrMedia)
        {
            if (ReSciDoc.IsMatch(name))
                return MapBucketToCategory(DomainBucket.StudyDoc, config) ?? FallbackFolder(config);

            if (ext is ".py" or ".java" or ".js" or ".ts" or ".c" or ".cpp" or ".h" or ".hpp" or ".cs" or ".go" or ".rs" or ".sql" or ".sh" or ".ps1" or ".bat")
                return MapBucketToCategory(DomainBucket.Dev, config) ?? FallbackFolder(config);

            if (ext is ".m" or ".slx" or ".dwg" or ".dxf" or ".step" or ".stp" or ".sldprt" or ".sldasm")
                return MapBucketToCategory(DomainBucket.Engineering, config) ?? FallbackFolder(config);

            if (ext is ".zip" or ".7z" or ".rar" or ".tar" or ".gz" or ".iso")
                return MapBucketToCategory(DomainBucket.Tools, config) ?? FallbackFolder(config);

            if (ext is ".doc" or ".docx" or ".xls" or ".xlsx" or ".csv" or ".wps" or ".et")
                return MapBucketToCategory(DomainBucket.OfficeDoc, config) ?? FallbackFolder(config);

            if (ext is ".pdf" or ".ppt" or ".pptx" or ".md" or ".dps")
                return MapBucketToCategory(DomainBucket.StudyDoc, config) ?? FallbackFolder(config);

            return MapBucketToCategory(DomainBucket.PersonalMedia, config) ?? FallbackFolder(config);
        }

        // 4. Multi-signal weighted scoring for apps, shortcuts (.lnk/.url), installers, and folders
        var scores = new Dictionary<DomainBucket, int>();
        void AddScore(DomainBucket bucket, int weight) =>
            scores[bucket] = scores.GetValueOrDefault(bucket) + weight;

        if (isGameUrlShortcut) AddScore(DomainBucket.Game, 120);
        if (ReGame.IsMatch(name)) AddScore(DomainBucket.Game, 90);
        if (ReGame.IsMatch(targetInfo)) AddScore(DomainBucket.Game, 110);

        if (ReDev.IsMatch(name)) AddScore(DomainBucket.Dev, 95);
        if (ReDev.IsMatch(targetInfo)) AddScore(DomainBucket.Dev, 100);

        if (ReEngMech.IsMatch(name) || ReEngElec.IsMatch(name)) AddScore(DomainBucket.Engineering, 95);
        if (ReEngMech.IsMatch(targetInfo) || ReEngElec.IsMatch(targetInfo)) AddScore(DomainBucket.Engineering, 105);

        if (ReSocial.IsMatch(name)) AddScore(DomainBucket.Social, 90);
        if (ReSocial.IsMatch(targetInfo)) AddScore(DomainBucket.Social, 95);

        if (ReSciDoc.IsMatch(name)) AddScore(DomainBucket.StudyDoc, 85);
        if (ReSciDoc.IsMatch(targetInfo)) AddScore(DomainBucket.StudyDoc, 80);

        if (ReTools.IsMatch(name)) AddScore(DomainBucket.Tools, 90);
        if (ReTools.IsMatch(targetInfo)) AddScore(DomainBucket.Tools, 95);

        if (ReDesign.IsMatch(name)) AddScore(DomainBucket.Design, 95);
        if (ReDesign.IsMatch(targetInfo)) AddScore(DomainBucket.Design, 100);

        if (ReFinance.IsMatch(name)) AddScore(DomainBucket.FinanceOffice, 95);
        if (ReFinance.IsMatch(targetInfo)) AddScore(DomainBucket.FinanceOffice, 95);

        if (ext is ".exe" or ".msi" && scores.Count == 0) AddScore(DomainBucket.Tools, 40);

        if (scores.Count > 0)
        {
            var winner = scores.OrderByDescending(kv => kv.Value).First().Key;
            return MapBucketToCategory(winner, config) ?? FallbackFolder(config);
        }

        return FallbackFolder(config);
    }

    /// <summary>
    /// Learns publisher-level preferences when the user manually moves an application shortcut
    /// into a category, while ignoring multi-domain mega-publishers (Microsoft, Google, etc.).
    /// </summary>
    public static void LearnFromManualMove(AppConfig config, string itemPath, string targetFolderName)
    {
        if (string.IsNullOrWhiteSpace(itemPath) || string.IsNullOrWhiteSpace(targetFolderName)) return;
        string ext = Path.GetExtension(itemPath).ToLowerInvariant();
        string? exePath = ext switch
        {
            ".lnk" => ShortcutResolver.ResolveLnkDetailed(itemPath).TargetPath,
            ".exe" => itemPath,
            _ => null
        };
        if (string.IsNullOrWhiteSpace(exePath)) return;

        var pe = ShortcutResolver.ReadPeMetadata(exePath);
        string company = pe.CompanyName.Trim();
        if (company.Length < 3 || GenericPublishers.Contains(company)) return;

        config.PublisherCategoryPreferences ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        config.PublisherCategoryPreferences[company] = targetFolderName;
    }

    private static bool CategoryExists(AppConfig config, string folderName) =>
        config.Categories.Any(c => string.Equals(c.FolderName, folderName, StringComparison.OrdinalIgnoreCase));

    private static string? MapBucketToCategory(DomainBucket bucket, AppConfig config)
    {
        string? FindCat(params string[] keywords)
        {
            foreach (string k in keywords)
            {
                var match = config.Categories.FirstOrDefault(c => c.FolderName.Contains(k) || c.Title.Contains(k));
                if (match != null) return match.FolderName;
            }
            return null;
        }

        return bucket switch
        {
            DomainBucket.Dev => FindCat("开发", "IDE", "编程", "仿真", "科研工具", "AI", "工作"),
            DomainBucket.Engineering => FindCat("工科", "仿真", "建模", "AI", "开发", "工作"),
            DomainBucket.Design => FindCat("设计", "平面", "剪辑", "三维", "直播", "工科", "工作", "工具"),
            DomainBucket.FinanceOffice => FindCat("财务", "表格", "办公", "合同", "工作", "文档"),
            DomainBucket.Social => FindCat("社交", "沟通", "语音", "影音", "浏览", "协作", "日常"),
            DomainBucket.Game => FindCat("游戏", "娱乐", "大作", "休闲"),
            DomainBucket.StudyDoc => FindCat("论文", "文献", "学习", "简历", "实验", "方案", "合同", "攻略", "工作", "文档"),
            DomainBucket.OfficeDoc => FindCat("办公", "表格", "合同", "方案", "实验", "工作", "日常", "个人", "文档"),
            DomainBucket.PersonalMedia => FindCat("素材", "客户", "个人", "生活", "日常", "家庭", "攻略", "社交", "文档"),
            DomainBucket.Tools => FindCat("工具", "安装包", "安全", "系统", "外设", "驱动"),
            _ => null
        };
    }

    private static string FallbackFolder(AppConfig config)
    {
        return config.Categories.FirstOrDefault(c => c.FolderName.Contains("其他") || c.FolderName.Contains("待整理"))?.FolderName
            ?? config.Categories.LastOrDefault()?.FolderName
            ?? "08_其他与待整理";
    }
}
