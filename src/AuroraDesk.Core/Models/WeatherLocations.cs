using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace AuroraDesk.Core.Models;

public sealed record WeatherCountry(string Code, string Name);

public sealed record WeatherCityOption(
    string CountryCode,
    string Region,
    string City,
    double Latitude,
    double Longitude)
{
    public string DisplayName => string.IsNullOrEmpty(Region) || string.Equals(Region, City, StringComparison.OrdinalIgnoreCase)
        ? City
        : $"{Region} · {City}";
}

/// <summary>
/// Built-in offline catalog of countries and major cities with exact coordinates so users can pick
/// Country -> City cleanly without guessing free-text spelling or relying on geocoding APIs.
/// </summary>
public static class WeatherLocationCatalog
{
    public static IReadOnlyList<WeatherCountry> Countries { get; } =
    [
        new("CN", "中国"),
        new("JP", "日本"),
        new("KR", "韩国"),
        new("SG", "新加坡"),
        new("US", "美国"),
        new("GB", "英国"),
        new("CA", "加拿大"),
        new("AU", "澳大利亚"),
        new("DE", "德国"),
        new("FR", "法国"),
        new("MY", "马来西亚"),
        new("TH", "泰国")
    ];

    public static IReadOnlyList<WeatherCityOption> Cities { get; } =
    [
        // 中国 — 直辖市 & 特别行政区 & 港澳台
        new("CN", "直辖市", "北京", 39.9042, 116.4074),
        new("CN", "直辖市", "上海", 31.2304, 121.4737),
        new("CN", "直辖市", "天津", 39.0842, 117.2009),
        new("CN", "直辖市", "重庆", 29.5630, 106.5516),
        new("CN", "特别行政区", "香港", 22.3193, 114.1694),
        new("CN", "特别行政区", "澳门", 22.1987, 113.5439),
        new("CN", "台湾", "台北", 25.0330, 121.5654),
        new("CN", "台湾", "高雄", 22.6273, 120.3014),

        // 中国 — 华东
        new("CN", "浙江", "杭州", 30.2741, 120.1551),
        new("CN", "浙江", "宁波", 29.8683, 121.5440),
        new("CN", "浙江", "温州", 27.9938, 120.6994),
        new("CN", "浙江", "嘉兴", 30.7469, 120.7555),
        new("CN", "浙江", "绍兴", 30.0298, 120.5803),
        new("CN", "江苏", "南京", 32.0603, 118.7969),
        new("CN", "江苏", "苏州", 31.2990, 120.5853),
        new("CN", "江苏", "无锡", 31.4912, 120.3119),
        new("CN", "江苏", "常州", 31.8107, 119.9741),
        new("CN", "江苏", "徐州", 34.2044, 117.2859),
        new("CN", "江苏", "南通", 31.9802, 120.8943),
        new("CN", "安徽", "合肥", 31.8206, 117.2272),
        new("CN", "安徽", "芜湖", 31.3529, 118.4331),
        new("CN", "福建", "福州", 26.0745, 119.2965),
        new("CN", "福建", "厦门", 24.4798, 118.0894),
        new("CN", "福建", "泉州", 24.8741, 118.6757),
        new("CN", "山东", "济南", 36.6512, 117.1201),
        new("CN", "山东", "青岛", 36.0671, 120.3826),
        new("CN", "山东", "烟台", 37.4638, 121.4479),
        new("CN", "山东", "潍坊", 36.7069, 119.1618),
        new("CN", "江西", "南昌", 28.6829, 115.8582),

        // 中国 — 华南
        new("CN", "广东", "广州", 23.1291, 113.2644),
        new("CN", "广东", "深圳", 22.5431, 114.0579),
        new("CN", "广东", "珠海", 22.2707, 113.5767),
        new("CN", "广东", "佛山", 23.0215, 113.1214),
        new("CN", "广东", "东莞", 23.0207, 113.7518),
        new("CN", "广东", "惠州", 23.1118, 114.4162),
        new("CN", "广东", "汕头", 23.3541, 116.6820),
        new("CN", "广西", "南宁", 22.8170, 108.3665),
        new("CN", "广西", "桂林", 25.2740, 110.2993),
        new("CN", "海南", "海口", 20.0440, 110.1999),
        new("CN", "海南", "三亚", 18.2528, 109.5120),

        // 中国 — 华中
        new("CN", "湖北", "武汉", 30.5928, 114.3055),
        new("CN", "湖北", "宜昌", 30.6919, 111.2865),
        new("CN", "湖南", "长沙", 28.2282, 112.9388),
        new("CN", "河南", "郑州", 34.7466, 113.6253),
        new("CN", "河南", "洛阳", 34.6197, 112.4540),

        // 中国 — 华北 & 东北
        new("CN", "河北", "石家庄", 38.0428, 114.5149),
        new("CN", "河北", "唐山", 39.6305, 118.1802),
        new("CN", "河北", "保定", 38.8740, 115.4646),
        new("CN", "山西", "太原", 37.8706, 112.5489),
        new("CN", "内蒙古", "呼和浩特", 40.8426, 111.7492),
        new("CN", "辽宁", "沈阳", 41.8057, 123.4315),
        new("CN", "辽宁", "大连", 38.9140, 121.6147),
        new("CN", "吉林", "长春", 43.8171, 125.3235),
        new("CN", "黑龙江", "哈尔滨", 45.8038, 126.5350),

        // 中国 — 西南 & 西北
        new("CN", "四川", "成都", 30.5728, 104.0668),
        new("CN", "四川", "绵阳", 31.4675, 104.6796),
        new("CN", "云南", "昆明", 25.0389, 102.7183),
        new("CN", "云南", "大理", 25.6065, 100.2676),
        new("CN", "贵州", "贵阳", 26.6470, 106.6302),
        new("CN", "西藏", "拉萨", 29.6500, 91.1000),
        new("CN", "陕西", "西安", 34.3416, 108.9398),
        new("CN", "甘肃", "兰州", 36.0611, 103.8343),
        new("CN", "宁夏", "银川", 38.4872, 106.2309),
        new("CN", "青海", "西宁", 36.6171, 101.7782),
        new("CN", "新疆", "乌鲁木齐", 43.8256, 87.6168),

        // 日本
        new("JP", "关东", "东京", 35.6762, 139.6503),
        new("JP", "关西", "大阪", 34.6937, 135.5023),
        new("JP", "关西", "京都", 35.0116, 135.7681),
        new("JP", "北海道", "札幌", 43.0618, 141.3545),
        new("JP", "九州", "福冈", 33.5902, 130.4017),

        // 韩国
        new("KR", "首都圈", "首尔", 37.5665, 126.9780),
        new("KR", "岭南", "釜山", 35.1796, 129.0756),
        new("KR", "济州", "济州", 33.4996, 126.5312),

        // 新加坡
        new("SG", "新加坡", "新加坡", 1.3521, 103.8198),

        // 美国
        new("US", "纽约州", "纽约", 40.7128, -74.0060),
        new("US", "加州", "洛杉矶", 34.0522, -118.2437),
        new("US", "加州", "旧金山", 37.7749, -122.4194),
        new("US", "华盛顿州", "西雅图", 47.6062, -122.3321),
        new("US", "伊利诺伊州", "芝加哥", 41.8781, -87.6298),
        new("US", "马萨诸塞州", "波士顿", 42.3601, -71.0589),

        // 英国
        new("GB", "英格兰", "伦敦", 51.5074, -0.1278),
        new("GB", "英格兰", "曼彻斯特", 53.4808, -2.2426),
        new("GB", "苏格兰", "爱丁堡", 55.9533, -3.1883),

        // 加拿大
        new("CA", "安大略", "多伦多", 43.6532, -79.3832),
        new("CA", "不列颠哥伦比亚", "温哥华", 49.2827, -123.1207),
        new("CA", "魁北克", "蒙特利尔", 45.5017, -73.5673),

        // 澳大利亚
        new("AU", "新南威尔士", "悉尼", -33.8688, 151.2093),
        new("AU", "维多利亚", "墨尔本", -37.8136, 144.9631),
        new("AU", "昆士兰", "布里斯班", -27.4698, 153.0251),

        // 德国 & 法国
        new("DE", "柏林", "柏林", 52.5200, 13.4050),
        new("DE", "巴伐利亚", "慕尼黑", 48.1351, 11.5820),
        new("DE", "黑森", "法兰克福", 50.1109, 8.6821),
        new("FR", "法兰西岛", "巴黎", 48.8566, 2.3522),
        new("FR", "奥弗涅", "里昂", 45.7640, 4.8357),

        // 马来西亚 & 泰国
        new("MY", "吉隆坡", "吉隆坡", 3.1390, 101.6869),
        new("MY", "槟城", "槟城", 5.4141, 100.3288),
        new("TH", "曼谷", "曼谷", 13.7563, 100.5018),
        new("TH", "清迈", "清迈", 18.7883, 98.9853)
    ];

    public static IReadOnlyList<WeatherCityOption> GetCitiesForCountry(string countryCode) =>
        Cities.Where(c => string.Equals(c.CountryCode, countryCode, StringComparison.OrdinalIgnoreCase)).ToList();

    public static WeatherCityOption? FindCityByName(string? cityName, string? countryCode = null)
    {
        if (string.IsNullOrWhiteSpace(cityName)) return null;
        string clean = cityName.Trim().TrimEnd('市', '区', '县');
        var scope = string.IsNullOrWhiteSpace(countryCode)
            ? Cities
            : Cities.Where(c => string.Equals(c.CountryCode, countryCode, StringComparison.OrdinalIgnoreCase));

        return scope.FirstOrDefault(c =>
            string.Equals(c.City, clean, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(c.DisplayName, cityName.Trim(), StringComparison.OrdinalIgnoreCase) ||
            clean.Contains(c.City, StringComparison.OrdinalIgnoreCase));
    }

    public static string DetectDefaultCountryCode()
    {
        try
        {
            string iso = RegionInfo.CurrentRegion.TwoLetterISORegionName;
            if (Countries.Any(c => string.Equals(c.Code, iso, StringComparison.OrdinalIgnoreCase)))
                return iso.ToUpperInvariant();
        }
        catch { }
        return "CN";
    }
}
