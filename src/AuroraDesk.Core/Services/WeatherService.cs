using System;
using System.Globalization;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AuroraDesk.Core.Models;

namespace AuroraDesk.Core.Services;

public enum WeatherIconKind
{
    ClearDay,
    ClearNight,
    PartlyCloudy,
    Cloudy,
    Fog,
    Rain,
    HeavyRain,
    Thunderstorm,
    Snow
}

public sealed record WeatherSnapshot(
    string City,
    string CountryCode,
    double TemperatureC,
    double FeelsLikeC,
    int HumidityPercent,
    double WindKmh,
    string ConditionText,
    WeatherIconKind IconKind,
    string SourceName,
    DateTime UpdatedAt);

public sealed record DetectedLocation(string CountryCode, string City, double Latitude, double Longitude);

/// <summary>
/// Multi-source resilient weather service (zero API keys):
/// - Weather endpoints (3-tier automatic fallback):
///   1. Open-Meteo (global fast forecast)
///   2. MET Norway Locationforecast 2.0 (government-grade high availability)
///   3. wttr.in (global JSON fallback)
/// - Location resolution (offline catalog -> IP multi-source fallback -> geocoding):
///   1. Exact coordinates from WeatherLocationCatalog (Country -> City picker)
///   2. ip-api.com (Chinese city + country code + coords)
///   3. ipwho.is (HTTPS fallback)
///   4. pconline.com.cn (CN mainland fallback matched to local city coordinates)
/// </summary>
public sealed class WeatherService
{
    private static readonly HttpClient Client = new()
    {
        Timeout = TimeSpan.FromSeconds(8)
    };

    static WeatherService()
    {
        Client.DefaultRequestHeaders.UserAgent.ParseAdd("AuroraDesk/1.1 (https://github.com/Steveaaaaa/AuroraDesk)");
    }

    public async Task<WeatherSnapshot?> FetchAsync(AppConfig config, CancellationToken ct = default)
    {
        DetectedLocation? location = await ResolveLocationAsync(config, ct).ConfigureAwait(false);
        if (location == null) return null;

        // 3-tier resilient weather fetch chain: Open-Meteo -> MET Norway -> wttr.in
        var snap = await TryFetchOpenMeteoAsync(location, ct).ConfigureAwait(false)
            ?? await TryFetchMetNorwayAsync(location, ct).ConfigureAwait(false)
            ?? await TryFetchWttrInAsync(location, ct).ConfigureAwait(false);

        return snap;
    }

    public async Task<WeatherSnapshot?> FetchAsync(string? manualCity, CancellationToken ct = default)
    {
        var tempCfg = new AppConfig
        {
            WeatherUseAutoLocation = string.IsNullOrWhiteSpace(manualCity),
            WeatherCity = manualCity ?? ""
        };
        return await FetchAsync(tempCfg, ct).ConfigureAwait(false);
    }

    public async Task<DetectedLocation?> DetectLocationByIpAsync(CancellationToken ct = default)
    {
        // Source 1: ip-api.com (supports zh-CN city names + countryCode + coords)
        try
        {
            using var resp = await Client.GetAsync(
                "http://ip-api.com/json/?lang=zh-CN&fields=status,countryCode,regionName,city,lat,lon", ct).ConfigureAwait(false);
            if (resp.IsSuccessStatusCode)
            {
                await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
                var root = doc.RootElement;
                if (root.TryGetProperty("status", out var st) && st.GetString() == "success" &&
                    root.TryGetProperty("lat", out var latEl) && root.TryGetProperty("lon", out var lonEl))
                {
                    string cc = root.TryGetProperty("countryCode", out var cce) ? cce.GetString() ?? "CN" : "CN";
                    string city = root.TryGetProperty("city", out var ce) ? ce.GetString() ?? "" : "";
                    if (string.IsNullOrWhiteSpace(city) && root.TryGetProperty("regionName", out var re))
                        city = re.GetString() ?? "本地";
                    city = city.TrimEnd('市');
                    return new DetectedLocation(cc.ToUpperInvariant(), string.IsNullOrWhiteSpace(city) ? "本地" : city, latEl.GetDouble(), lonEl.GetDouble());
                }
            }
        }
        catch { }

        // Source 2: ipwho.is (HTTPS global)
        try
        {
            using var resp = await Client.GetAsync("https://ipwho.is/", ct).ConfigureAwait(false);
            if (resp.IsSuccessStatusCode)
            {
                await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
                var root = doc.RootElement;
                if (root.TryGetProperty("success", out var ok) && ok.GetBoolean() &&
                    root.TryGetProperty("latitude", out var latEl) &&
                    root.TryGetProperty("longitude", out var lonEl))
                {
                    string cc = root.TryGetProperty("country_code", out var cce) ? cce.GetString() ?? "CN" : "CN";
                    string city = root.TryGetProperty("city", out var c) ? c.GetString() ?? "本地" : "本地";
                    // Prefer Chinese name from catalog if available
                    var matched = WeatherLocationCatalog.FindCityByName(city, cc);
                    return new DetectedLocation(cc.ToUpperInvariant(), matched?.City ?? city, latEl.GetDouble(), lonEl.GetDouble());
                }
            }
        }
        catch { }

        // Source 3: pconline.com.cn (CN domestic ultra-reliable IP -> match offline catalog coordinates)
        try
        {
            using var resp = await Client.GetAsync("https://whois.pconline.com.cn/ipJson.jsp?json=true", ct).ConfigureAwait(false);
            if (resp.IsSuccessStatusCode)
            {
                byte[] bytes = await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
                Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
                string text = Encoding.GetEncoding("GB18030").GetString(bytes);
                using var doc = JsonDocument.Parse(text);
                string city = doc.RootElement.TryGetProperty("city", out var c) ? c.GetString() ?? "" : "";
                string pro = doc.RootElement.TryGetProperty("pro", out var p) ? p.GetString() ?? "" : "";
                var matched = WeatherLocationCatalog.FindCityByName(city, "CN")
                    ?? WeatherLocationCatalog.FindCityByName(pro, "CN");
                if (matched != null)
                {
                    return new DetectedLocation("CN", matched.City, matched.Latitude, matched.Longitude);
                }
            }
        }
        catch { }

        return null;
    }

    private async Task<DetectedLocation?> ResolveLocationAsync(AppConfig config, CancellationToken ct)
    {
        if (!config.WeatherUseAutoLocation)
        {
            // 1. Direct coordinates stored from the Country -> City selector
            if (config.WeatherLatitude.HasValue && config.WeatherLongitude.HasValue && !string.IsNullOrWhiteSpace(config.WeatherCity))
            {
                string cc = string.IsNullOrWhiteSpace(config.WeatherCountryCode) ? "CN" : config.WeatherCountryCode;
                return new DetectedLocation(cc, config.WeatherCity.Trim(), config.WeatherLatitude.Value, config.WeatherLongitude.Value);
            }

            // 2. Offline catalog lookup by city name
            var catalogMatch = WeatherLocationCatalog.FindCityByName(config.WeatherCity, config.WeatherCountryCode);
            if (catalogMatch != null)
            {
                return new DetectedLocation(catalogMatch.CountryCode, catalogMatch.City, catalogMatch.Latitude, catalogMatch.Longitude);
            }

            // 3. Online geocoding fallback if user typed a smaller town
            if (!string.IsNullOrWhiteSpace(config.WeatherCity))
            {
                var geocoded = await GeocodeCityAsync(config.WeatherCity.Trim(), ct).ConfigureAwait(false);
                if (geocoded != null) return geocoded;
            }
        }

        // Auto-detect by IP (with 3-source fallback)
        var detected = await DetectLocationByIpAsync(ct).ConfigureAwait(false);
        if (detected != null) return detected;

        // Ultimate safe default so widget never stays broken if IP endpoints are blocked
        string fallbackCountry = string.IsNullOrWhiteSpace(config.WeatherCountryCode)
            ? WeatherLocationCatalog.DetectDefaultCountryCode()
            : config.WeatherCountryCode;
        var fallbackCity = WeatherLocationCatalog.FindCityByName(config.WeatherCity, fallbackCountry)
            ?? WeatherLocationCatalog.GetCitiesForCountry(fallbackCountry)[0];
        return new DetectedLocation(fallbackCity.CountryCode, fallbackCity.City, fallbackCity.Latitude, fallbackCity.Longitude);
    }

    private static async Task<WeatherSnapshot?> TryFetchOpenMeteoAsync(DetectedLocation loc, CancellationToken ct)
    {
        try
        {
            string url = string.Create(CultureInfo.InvariantCulture,
                $"https://api.open-meteo.com/v1/forecast?latitude={loc.Latitude:F4}&longitude={loc.Longitude:F4}&current=temperature_2m,relative_humidity_2m,apparent_temperature,is_day,weather_code,wind_speed_10m&timezone=auto");

            using var resp = await Client.GetAsync(url, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;
            await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
            if (!doc.RootElement.TryGetProperty("current", out var cur)) return null;

            double temp = cur.TryGetProperty("temperature_2m", out var t) ? t.GetDouble() : 0;
            double feels = cur.TryGetProperty("apparent_temperature", out var f) ? f.GetDouble() : temp;
            int humidity = cur.TryGetProperty("relative_humidity_2m", out var h) ? h.GetInt32() : 0;
            double wind = cur.TryGetProperty("wind_speed_10m", out var w) ? w.GetDouble() : 0;
            int code = cur.TryGetProperty("weather_code", out var wc) ? wc.GetInt32() : 0;
            bool isDay = !cur.TryGetProperty("is_day", out var day) || day.GetInt32() != 0;

            var (text, icon) = MapWmoCode(code, isDay);
            return new WeatherSnapshot(loc.City, loc.CountryCode, temp, feels, humidity, wind, text, icon, "Open-Meteo", DateTime.Now);
        }
        catch { return null; }
    }

    private static async Task<WeatherSnapshot?> TryFetchMetNorwayAsync(DetectedLocation loc, CancellationToken ct)
    {
        try
        {
            string url = string.Create(CultureInfo.InvariantCulture,
                $"https://api.met.no/weatherapi/locationforecast/2.0/compact?lat={loc.Latitude:F4}&lon={loc.Longitude:F4}");

            using var resp = await Client.GetAsync(url, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;
            await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);

            var series = doc.RootElement.GetProperty("properties").GetProperty("timeseries");
            if (series.GetArrayLength() == 0) return null;

            var data = series[0].GetProperty("data");
            var details = data.GetProperty("instant").GetProperty("details");
            double temp = details.TryGetProperty("air_temperature", out var t) ? t.GetDouble() : 0;
            int humidity = details.TryGetProperty("relative_humidity", out var h) ? (int)Math.Round(h.GetDouble()) : 0;
            double windMs = details.TryGetProperty("wind_speed", out var w) ? w.GetDouble() : 0;

            string symbol = "";
            if (data.TryGetProperty("next_1_hours", out var n1) && n1.TryGetProperty("summary", out var s1) &&
                s1.TryGetProperty("symbol_code", out var sc1))
                symbol = sc1.GetString() ?? "";
            else if (data.TryGetProperty("next_6_hours", out var n6) && n6.TryGetProperty("summary", out var s6) &&
                     s6.TryGetProperty("symbol_code", out var sc6))
                symbol = sc6.GetString() ?? "";

            var (text, icon) = MapMetNorwaySymbol(symbol);
            return new WeatherSnapshot(loc.City, loc.CountryCode, temp, temp, humidity, windMs * 3.6, text, icon, "MET Norway", DateTime.Now);
        }
        catch { return null; }
    }

    private static async Task<WeatherSnapshot?> TryFetchWttrInAsync(DetectedLocation loc, CancellationToken ct)
    {
        try
        {
            string url = string.Create(CultureInfo.InvariantCulture,
                $"https://wttr.in/{loc.Latitude:F4},{loc.Longitude:F4}?format=j1");

            using var resp = await Client.GetAsync(url, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;
            await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);

            var arr = doc.RootElement.GetProperty("current_condition");
            if (arr.GetArrayLength() == 0) return null;
            var cur = arr[0];

            double temp = double.TryParse(cur.GetProperty("temp_C").GetString(), CultureInfo.InvariantCulture, out var t) ? t : 0;
            double feels = double.TryParse(cur.GetProperty("FeelsLikeC").GetString(), CultureInfo.InvariantCulture, out var f) ? f : temp;
            int humidity = int.TryParse(cur.GetProperty("humidity").GetString(), CultureInfo.InvariantCulture, out var h) ? h : 0;
            double wind = double.TryParse(cur.GetProperty("windspeedKmph").GetString(), CultureInfo.InvariantCulture, out var w) ? w : 0;
            int wwoCode = int.TryParse(cur.GetProperty("weatherCode").GetString(), CultureInfo.InvariantCulture, out var wc) ? wc : 113;
            bool isDay = DateTime.Now.Hour is >= 6 and < 19;

            var (text, icon) = MapWttrCode(wwoCode, isDay);
            return new WeatherSnapshot(loc.City, loc.CountryCode, temp, feels, humidity, wind, text, icon, "wttr.in", DateTime.Now);
        }
        catch { return null; }
    }

    public static (string Text, WeatherIconKind Icon) MapWmoCode(int code, bool isDay) => code switch
    {
        0 => ("晴", isDay ? WeatherIconKind.ClearDay : WeatherIconKind.ClearNight),
        1 or 2 => ("多云", WeatherIconKind.PartlyCloudy),
        3 => ("阴", WeatherIconKind.Cloudy),
        45 or 48 => ("雾", WeatherIconKind.Fog),
        51 or 53 or 55 or 56 or 57 => ("毛毛雨", WeatherIconKind.Rain),
        61 or 63 or 80 or 81 => ("小雨", WeatherIconKind.Rain),
        65 or 66 or 67 or 82 => ("大雨", WeatherIconKind.HeavyRain),
        71 or 73 or 75 or 77 or 85 or 86 => ("雪", WeatherIconKind.Snow),
        95 or 96 or 99 => ("雷阵雨", WeatherIconKind.Thunderstorm),
        _ => ("多云", WeatherIconKind.PartlyCloudy)
    };

    public static (string Text, WeatherIconKind Icon) MapMetNorwaySymbol(string symbol)
    {
        string s = symbol.ToLowerInvariant();
        if (s.Contains("thunder")) return ("雷阵雨", WeatherIconKind.Thunderstorm);
        if (s.Contains("snow") || s.Contains("sleet")) return ("雪", WeatherIconKind.Snow);
        if (s.Contains("heavyrain")) return ("大雨", WeatherIconKind.HeavyRain);
        if (s.Contains("rain") || s.Contains("drizzle")) return ("小雨", WeatherIconKind.Rain);
        if (s.Contains("fog")) return ("雾", WeatherIconKind.Fog);
        if (s.Contains("clearsky") || s.Contains("fair"))
            return s.Contains("night") ? ("晴", WeatherIconKind.ClearNight) : ("晴", WeatherIconKind.ClearDay);
        if (s.Contains("partlycloudy")) return ("多云", WeatherIconKind.PartlyCloudy);
        if (s.Contains("cloudy")) return ("阴", WeatherIconKind.Cloudy);
        return ("多云", WeatherIconKind.PartlyCloudy);
    }

    private static (string Text, WeatherIconKind Icon) MapWttrCode(int code, bool isDay) => code switch
    {
        113 => ("晴", isDay ? WeatherIconKind.ClearDay : WeatherIconKind.ClearNight),
        116 => ("多云", WeatherIconKind.PartlyCloudy),
        119 or 122 => ("阴", WeatherIconKind.Cloudy),
        143 or 248 or 260 => ("雾", WeatherIconKind.Fog),
        200 or 386 or 389 or 392 or 395 => ("雷阵雨", WeatherIconKind.Thunderstorm),
        179 or 227 or 230 or 323 or 326 or 329 or 332 or 335 or 338 or 368 or 371 => ("雪", WeatherIconKind.Snow),
        302 or 308 or 356 or 359 => ("大雨", WeatherIconKind.HeavyRain),
        _ when code >= 176 => ("小雨", WeatherIconKind.Rain),
        _ => ("多云", WeatherIconKind.PartlyCloudy)
    };

    private static async Task<DetectedLocation?> GeocodeCityAsync(string cityName, CancellationToken ct)
    {
        try
        {
            string url = $"https://geocoding-api.open-meteo.com/v1/search?name={Uri.EscapeDataString(cityName)}&count=1&language=zh&format=json";
            using var resp = await Client.GetAsync(url, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;
            await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
            if (!doc.RootElement.TryGetProperty("results", out var results) || results.GetArrayLength() == 0)
                return null;
            var first = results[0];
            string name = first.TryGetProperty("name", out var n) ? n.GetString() ?? cityName : cityName;
            string cc = first.TryGetProperty("country_code", out var c) ? c.GetString() ?? "CN" : "CN";
            double lat = first.GetProperty("latitude").GetDouble();
            double lon = first.GetProperty("longitude").GetDouble();
            return new DetectedLocation(cc.ToUpperInvariant(), name, lat, lon);
        }
        catch { return null; }
    }
}
