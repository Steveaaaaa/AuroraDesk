using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using AuroraDesk.Core.Models;

namespace AuroraDesk.Core.Services;

public sealed record CategoryTemplateInfo(string Id, string Name, string Description);

public sealed class ConfigService
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };
    private readonly string _configPath;
    private readonly string _backupPath;
    private bool _keepBackup;

    public AppConfig Current { get; }

    public ConfigService(string dataDir, string? legacyDataDir = null)
    {
        Directory.CreateDirectory(dataDir);
        _configPath = Path.Combine(dataDir, "config.json");
        _backupPath = _configPath + ".bak";

        var current = ReadConfig(_configPath);
        var recovered = current == null ? ReadConfig(_backupPath) : null;
        var legacy = current == null && recovered == null && legacyDataDir != null
            ? ReadConfig(Path.Combine(legacyDataDir, "config.json")) : null;
        _keepBackup = current == null;
        Current = current ?? recovered ?? legacy ?? CreateDefault();
        NormalizeConfig(Current);
        if (current == null && (recovered != null || legacy != null))
            Save();
    }

    private static void NormalizeConfig(AppConfig config)
    {
        if (string.IsNullOrWhiteSpace(config.DesktopHubPath))
            config.DesktopHubPath = DefaultHubPath;

        config.CategoryOverrides = config.CategoryOverrides != null
            ? new Dictionary<string, string>(config.CategoryOverrides, StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        config.PublisherCategoryPreferences = config.PublisherCategoryPreferences != null
            ? new Dictionary<string, string>(config.PublisherCategoryPreferences, StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        config.HiddenDesktopItems ??= [];
        config.ClockWeatherPos ??= new() { Left = 680, Top = 64 };
        config.AudioVisualizerPos ??= new() { Left = 660, Top = 820 };
        config.TelemetryPos ??= new() { Left = 28, Top = 602 };
        config.WeatherCountryCode ??= "";
        config.WeatherCity ??= "";
        if (string.IsNullOrWhiteSpace(config.WeatherCountryCode))
            config.WeatherCountryCode = WeatherLocationCatalog.DetectDefaultCountryCode();
        if (config.AudioVisualizerSensitivity <= 0.1 || config.AudioVisualizerSensitivity > 4.0)
            config.AudioVisualizerSensitivity = 1.0;
        config.ThemeId = ThemeCatalog.GetById(config.ThemeId).Id;
        if (string.IsNullOrWhiteSpace(config.SearchHotkey))
            config.SearchHotkey = "Alt+Space";
    }

    public void Save()
    {
        var temporaryPath = _configPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write))
            {
                JsonSerializer.Serialize(stream, Current, JsonOpts);
                stream.Flush(flushToDisk: true);
            }

            if (File.Exists(_configPath))
                File.Replace(temporaryPath, _configPath, _keepBackup ? null : _backupPath);
            else
                File.Move(temporaryPath, _configPath);
            _keepBackup = false;
        }
        finally
        {
            File.Delete(temporaryPath);
        }
    }

    public void ApplyTemplate(string templateId)
    {
        Current.TemplateId = templateId;
        Current.Categories = GetTemplateCategories(templateId);
        EnsureCategoryFolders();
        Save();
    }

    public void EnsureCategoryFolders()
    {
        if (string.IsNullOrWhiteSpace(Current.DesktopHubPath))
        {
            Current.DesktopHubPath = DefaultHubPath;
        }
        if (!Directory.Exists(Current.DesktopHubPath))
        {
            Directory.CreateDirectory(Current.DesktopHubPath);
        }
        foreach (var cat in Current.Categories)
        {
            var dir = Path.Combine(Current.DesktopHubPath, cat.FolderName);
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
        }
    }

    private static AppConfig? ReadConfig(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            var config = JsonSerializer.Deserialize<AppConfig>(stream);
            return config?.Categories != null &&
                config.LeftSystemPos != null && config.LeftRecentPos != null &&
                config.LeftMostPos != null && config.RightHubPos != null ? config : null;
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
        catch (JsonException) { return null; }
    }

    private static string DefaultHubPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "DesktopHub");

    private static AppConfig CreateDefault() => new()
    {
        DesktopHubPath = DefaultHubPath,
        Categories = DetectExistingOrDefault(DefaultHubPath)
    };

    private static List<CategoryDef> DetectExistingOrDefault(string hubPath)
    {
        // If user already has the 8-folder AuroraDesk layout in DesktopHub, inherit them cleanly!
        if (Directory.Exists(hubPath))
        {
            var dirs = Directory.GetDirectories(hubPath);
            if (dirs.Length >= 4)
            {
                string[] palette = ["#38BDF8", "#A78BFA", "#F472B6", "#34D399", "#FBBF24", "#E879F9", "#FB923C", "#94A3B8"];
                var detected = new List<CategoryDef>();
                Array.Sort(dirs, StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < dirs.Length; i++)
                {
                    string folder = Path.GetFileName(dirs[i]);
                    string title = folder.Length > 3 && char.IsDigit(folder[0]) && char.IsDigit(folder[1]) && folder[2] == '_'
                        ? folder[3..]
                        : folder;
                    detected.Add(new CategoryDef
                    {
                        FolderName = folder,
                        Title = title,
                        Subtitle = "",
                        AccentHex = palette[i % palette.Length]
                    });
                }
                return detected;
            }
        }
        return GetTemplateCategories("1");
    }

    public static IReadOnlyList<CategoryTemplateInfo> AvailableTemplates { get; } =
    [
        new("1", "通用办公 / 学生", "课程学习、工科编程、办公表格、社交影音与游戏"),
        new("2", "程序员 / 开发者", "IDE 开发、工科与 AI、简历论文、社交与系统工具"),
        new("3", "设计与视频剪辑", "平面 UI、剪辑三维、素材交付、方案文档与沟通"),
        new("4", "科研与学术", "文献论文、仿真数据、实验汇报、学术沟通与工具"),
        new("5", "财务与行政运营", "表格财务、合同公文、会议协作、客户资料与驱动"),
        new("6", "游戏与主播娱乐", "游戏平台、加速外设、直播剪辑、语音开黑与攻略"),
        new("7", "极简四栏", "工作学习、日常社交、游戏娱乐、工具其他")
    ];

    public static List<CategoryDef> GetTemplateCategories(string templateId) => templateId switch
    {
        "2" =>
        [
            new() { FolderName = "01_开发工具与IDE",   Title = "开发工具与 IDE",   Subtitle = "VSCode · IDEA · Docker · Git", AccentHex = "#38BDF8", Extensions = ".py,.java,.js,.ts,.c,.cpp,.go,.rs,.sql,.sh,.ps1,.bat" },
            new() { FolderName = "02_工科软件与AI",     Title = "工科软件与 AI",    Subtitle = "MATLAB · CAD · Keil · EDA",    AccentHex = "#A78BFA", Extensions = ".m,.slx,.dwg" },
            new() { FolderName = "03_社交影音与浏览",   Title = "社交影音与浏览",   Subtitle = "QQ · 微信 · 浏览器 · 音乐",    AccentHex = "#E879F9" },
            new() { FolderName = "04_游戏与娱乐休闲",   Title = "游戏与娱乐休闲",   Subtitle = "Steam · WeGame · 游戏大作",    AccentHex = "#F472B6", Extensions = ".url" },
            new() { FolderName = "05_简历面试与论文",   Title = "简历面试与论文",   Subtitle = "简历 · 面经 · 论文 · 笔记",    AccentHex = "#FBBF24", Extensions = ".pdf,.ppt,.pptx,.md" },
            new() { FolderName = "06_个人与日常文档",   Title = "个人与日常文档",   Subtitle = "日常文档 · 图片 · 表格",       AccentHex = "#FB923C", Extensions = ".doc,.docx,.xls,.xlsx,.csv,.txt,.jpg,.png" },
            new() { FolderName = "07_安装包与系统工具", Title = "安装包与系统工具", Subtitle = "驱动 · 压缩包 · 硬件工具箱",   AccentHex = "#34D399", Extensions = ".exe,.msi,.zip,.7z,.rar,.iso" },
            new() { FolderName = "08_其他与待整理",     Title = "其他与待整理",     Subtitle = "临时文件 · 其他快捷方式",      AccentHex = "#94A3B8" }
        ],
        "3" =>
        [
            new() { FolderName = "01_平面与UI设计",     Title = "平面与 UI 设计",   Subtitle = "PS · AI · Figma · Eagle",      AccentHex = "#38BDF8", Keywords = "Photoshop,Illustrator,Figma,Sketch,CorelDRAW,InDesign,Affinity,Canva,Pixso,MasterGo,即时设计,墨刀,蓝湖,Eagle,Lightroom,Capture One,Krita,SAI,Clip Studio", Extensions = ".psd,.psb,.ai,.xd,.fig,.sketch,.eps,.cdr,.svg,.raw,.cr2,.cr3,.nef,.arw,.dng" },
            new() { FolderName = "02_视频剪辑与三维",   Title = "视频剪辑与三维",   Subtitle = "PR · AE · 达芬奇 · Blender",   AccentHex = "#A78BFA", Keywords = "Premiere,After Effects,DaVinci,达芬奇,剪映,CapCut,Vegas,Audition,Blender,Cinema 4D,C4D,Maya,3ds Max,ZBrush,Houdini,Substance,Unreal,Unity,KeyShot,Octane,OBS,HandBrake", Extensions = ".prproj,.aep,.drp,.blend,.c4d,.fbx,.obj,.glb,.gltf,.mp4,.mov,.mkv,.avi,.wav,.mp3" },
            new() { FolderName = "03_素材与成品交付",   Title = "素材与成品交付",   Subtitle = "样机 · 字体 · 海报 · 成片",    AccentHex = "#F472B6", Keywords = "素材,样机,字体,灵感,参考,海报,成片,交付,作品集,配色", Extensions = ".jpg,.jpeg,.png,.webp,.gif,.tif,.tiff,.ttf,.otf,.woff2" },
            new() { FolderName = "04_需求文档与方案",   Title = "需求文档与方案",   Subtitle = "方案 · 脚本 · 合同 · PPT",     AccentHex = "#FBBF24", Keywords = "方案,报价,合同,需求,排期,脚本,分镜", Extensions = ".pdf,.doc,.docx,.ppt,.pptx,.xls,.xlsx,.md,.txt" },
            new() { FolderName = "05_沟通与网盘浏览",   Title = "沟通与网盘浏览",   Subtitle = "微信 · 钉钉 · 网盘 · 浏览器",  AccentHex = "#E879F9" },
            new() { FolderName = "06_游戏与休闲娱乐",   Title = "游戏与休闲娱乐",   Subtitle = "Steam · 音乐 · 视频",          AccentHex = "#FB923C", Extensions = ".url" },
            new() { FolderName = "07_系统与效率工具",   Title = "系统与效率工具",   Subtitle = "截图 · 压缩 · 驱动工具",       AccentHex = "#34D399", Extensions = ".exe,.msi,.zip,.7z,.rar,.iso" },
            new() { FolderName = "08_其他与待整理",     Title = "其他与待整理",     Subtitle = "临时文件 · 其他快捷方式",      AccentHex = "#94A3B8" }
        ],
        "4" =>
        [
            new() { FolderName = "01_文献与论文写作",   Title = "文献与论文写作",   Subtitle = "Zotero · LaTeX · 论文 · PDF",  AccentHex = "#38BDF8", Keywords = "Zotero,EndNote,Mendeley,NoteExpress,CAJViewer,知网,LaTeX,TeXstudio,Overleaf,MikTeX,论文,文献,投稿,审稿,期刊,开题,答辩,毕设", Extensions = ".pdf,.caj,.bib,.tex,.doc,.docx,.md" },
            new() { FolderName = "02_仿真建模与数据",   Title = "仿真建模与数据",   Subtitle = "MATLAB · Python · Origin",     AccentHex = "#A78BFA", Keywords = "MATLAB,Origin,SPSS,RStudio,Python,Jupyter,Anaconda,PyCharm,VS Code,Mathematica,Stata,SAS,GraphPad,Prism,ImageJ,ChemDraw,VASP,ANSYS,COMSOL,Abaqus,SolidWorks,AutoCAD", Extensions = ".m,.slx,.py,.ipynb,.r,.csv,.xlsx,.sav,.opj,.opju,.dwg" },
            new() { FolderName = "03_实验记录与汇报",   Title = "实验记录与汇报",   Subtitle = "组会 PPT · 笔记 · 图表",       AccentHex = "#34D399", Keywords = "实验,数据,组会,汇报,课件,讲义,Obsidian,Notion,XMind,Visio,Draw.io,Typora,OneNote", Extensions = ".ppt,.pptx,.xls,.txt,.png,.jpg" },
            new() { FolderName = "04_学术沟通与浏览",   Title = "学术沟通与浏览",   Subtitle = "浏览器 · 会议 · 邮件 · 社交",  AccentHex = "#E879F9" },
            new() { FolderName = "05_科研工具与环境",   Title = "科研工具与环境",   Subtitle = "压缩包 · 终端 · 系统工具",     AccentHex = "#FB923C", Extensions = ".exe,.msi,.zip,.7z,.rar,.iso" },
            new() { FolderName = "06_休闲与游戏影音",   Title = "休闲与游戏影音",   Subtitle = "游戏 · 音乐 · 视频",           AccentHex = "#F472B6", Extensions = ".url" },
            new() { FolderName = "07_其他与待整理",     Title = "其他与待整理",     Subtitle = "临时文件 · 其他快捷方式",      AccentHex = "#94A3B8" }
        ],
        "5" =>
        [
            new() { FolderName = "01_表格与财务软件",   Title = "表格与财务软件",   Subtitle = "Excel · 金蝶 · 用友 · 税务",   AccentHex = "#34D399", Keywords = "Excel,WPS,金蝶,用友,税控,电子税务,开票,财务,报表,账单,报销,发票,对账,工资,预算,成本,Power BI,Tableau,千牛,旺旺,店小秘,聚水潭", Extensions = ".xls,.xlsx,.csv,.et,.ofd" },
            new() { FolderName = "02_合同公文与汇报",   Title = "合同公文与汇报",   Subtitle = "Word · 合同 · 制度 · PPT",     AccentHex = "#38BDF8", Keywords = "Word,合同,协议,制度,公告,通知,审批,请示,纪要,简历,考勤,绩效,入职,方案,策划,标书,述职,周报,月报,复盘", Extensions = ".doc,.docx,.pdf,.ppt,.pptx,.wps,.dps" },
            new() { FolderName = "03_沟通会议与协作",   Title = "沟通会议与协作",   Subtitle = "企业微信 · 钉钉 · 飞书 · 邮箱", AccentHex = "#A78BFA", Keywords = "微信,企业微信,钉钉,飞书,QQ,TIM,腾讯会议,Zoom,Outlook,Foxmail,邮箱,浏览器,Chrome,Edge,百度网盘,夸克" },
            new() { FolderName = "04_客户与业务资料",   Title = "客户与业务资料",   Subtitle = "客户档案 · 证照 · 图片",       AccentHex = "#FBBF24", Keywords = "客户,供应商,名片,资质,营业执照,证照,资料,档案", Extensions = ".jpg,.jpeg,.png,.txt,.md" },
            new() { FolderName = "05_常用工具与驱动",   Title = "常用工具与驱动",   Subtitle = "打印 · 扫描 · 证书 · 压缩",    AccentHex = "#FB923C", Keywords = "打印,扫描,CA,证书,驱动,解压", Extensions = ".exe,.msi,.zip,.7z,.rar" },
            new() { FolderName = "06_影音与休闲娱乐",   Title = "影音与休闲娱乐",   Subtitle = "音乐 · 视频 · 休闲",           AccentHex = "#F472B6", Extensions = ".url" },
            new() { FolderName = "07_其他与待整理",     Title = "其他与待整理",     Subtitle = "临时文件 · 其他快捷方式",      AccentHex = "#94A3B8" }
        ],
        "6" =>
        [
            new() { FolderName = "01_游戏平台与大作",   Title = "游戏平台与大作",   Subtitle = "Steam · WeGame · 热门游戏",    AccentHex = "#F472B6", Extensions = ".url" },
            new() { FolderName = "02_加速模组与外设",   Title = "加速模组与外设",   Subtitle = "加速器 · Mod · 罗技 · 显卡",   AccentHex = "#38BDF8", Keywords = "加速器,雷神,UU,AK加速器,奇游,迅游,ModOrganizer,Vortex,CurseForge,PCL,HMCL,罗技,Logitech,G HUB,雷蛇,Razer,Synapse,SteelSeries,Afterburner,小飞机,NVIDIA,RTX,图吧,HWiNFO" },
            new() { FolderName = "03_直播录屏与剪辑",   Title = "直播录屏与剪辑",   Subtitle = "OBS · 剪映 · PR · 音效",       AccentHex = "#A78BFA", Keywords = "OBS,剪映,CapCut,Premiere,After Effects,DaVinci,Audition,直播姬,虎牙,斗鱼,直播伴侣,Voicemeeter,FxSound,PotPlayer,VLC,格式工厂", Extensions = ".mp4,.mkv,.mov,.wav,.mp3" },
            new() { FolderName = "04_语音社交与浏览",   Title = "语音社交与浏览",   Subtitle = "KOOK · Discord · QQ · 音乐",   AccentHex = "#E879F9", Keywords = "KOOK,开黑啦,OOPZ,Discord,TeamSpeak,YY,QQ,微信,浏览器,Chrome,Edge,音乐,网易云,Spotify" },
            new() { FolderName = "05_攻略文档与素材",   Title = "攻略文档与素材",   Subtitle = "攻略 · 封面 · 表格 · 文本",    AccentHex = "#FBBF24", Extensions = ".pdf,.doc,.docx,.txt,.md,.xls,.xlsx,.png,.jpg" },
            new() { FolderName = "06_系统工具与驱动",   Title = "系统工具与驱动",   Subtitle = "安装包 · 驱动 · 硬件工具",     AccentHex = "#34D399", Extensions = ".exe,.msi,.zip,.7z,.rar,.iso" },
            new() { FolderName = "07_其他与待整理",     Title = "其他与待整理",     Subtitle = "临时文件 · 其他快捷方式",      AccentHex = "#94A3B8" }
        ],
        "7" =>
        [
            new() { FolderName = "01_工作与学习",       Title = "工作与学习",       Subtitle = "文档 · 表格 · 开发 · 笔记",    AccentHex = "#38BDF8", Extensions = ".pdf,.doc,.docx,.xls,.xlsx,.ppt,.pptx,.csv,.md,.txt,.py,.java,.js,.ts,.c,.cpp,.m,.dwg" },
            new() { FolderName = "02_日常与社交",       Title = "日常与社交",       Subtitle = "微信 · QQ · 浏览器 · 影音",    AccentHex = "#A78BFA", Extensions = ".jpg,.jpeg,.png,.mp3,.mp4" },
            new() { FolderName = "03_游戏与娱乐",       Title = "游戏与娱乐",       Subtitle = "游戏平台 · 休闲应用",          AccentHex = "#F472B6", Extensions = ".url" },
            new() { FolderName = "04_工具与其他",       Title = "工具与其他",       Subtitle = "系统工具 · 安装包 · 暂存",     AccentHex = "#34D399", Extensions = ".exe,.msi,.zip,.7z,.rar,.iso" }
        ],
        _ =>
        [
            new() { FolderName = "01_课程学习与论文",   Title = "课程学习与论文",   Subtitle = "PPT · PDF · 论文 · 笔记",      AccentHex = "#38BDF8", Extensions = ".pdf,.ppt,.pptx,.md" },
            new() { FolderName = "02_工科仿真与编程",   Title = "工科仿真与编程",   Subtitle = "MATLAB · CAD · Keil · Code",   AccentHex = "#A78BFA", Extensions = ".py,.java,.c,.cpp,.m,.slx,.dwg" },
            new() { FolderName = "03_常用办公与表格",   Title = "常用办公与表格",   Subtitle = "Word · Excel · WPS · 表格",    AccentHex = "#34D399", Extensions = ".doc,.docx,.xls,.xlsx,.csv" },
            new() { FolderName = "04_社交影音与浏览",   Title = "社交影音与浏览",   Subtitle = "微信 · QQ · 浏览器 · 音乐",    AccentHex = "#E879F9" },
            new() { FolderName = "05_游戏与娱乐休闲",   Title = "游戏与娱乐休闲",   Subtitle = "Steam · WeGame · 游戏大作",    AccentHex = "#F472B6", Extensions = ".url" },
            new() { FolderName = "06_个人与生活文档",   Title = "个人与生活文档",   Subtitle = "照片 · 个人资料 · 文本",       AccentHex = "#FBBF24", Extensions = ".txt,.jpg,.jpeg,.png,.bmp" },
            new() { FolderName = "07_安装包与系统工具", Title = "安装包与系统工具", Subtitle = "安装包 · 驱动 · 杀软工具",     AccentHex = "#FB923C", Extensions = ".exe,.msi,.zip,.7z,.rar,.iso" },
            new() { FolderName = "08_其他与待整理",     Title = "其他与待整理",     Subtitle = "临时文件 · 其他快捷方式",      AccentHex = "#94A3B8" }
        ]
    };
}
