using System;

namespace AuroraDesk.Core.Services;

public static class ReleaseVersion
{
    public static Version? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        text = text.Trim();
        if (text[0] is 'v' or 'V') text = text[1..];
        if (!Version.TryParse(text, out var version)) return null;
        return new Version(version.Major, version.Minor, Math.Max(0, version.Build), Math.Max(0, version.Revision));
    }

    public static bool ShouldOffer(Version candidate, Version installed, string? ignored) =>
        candidate > installed && (Parse(ignored) is not Version skipped || candidate > skipped);

    public static string Display(Version version) => version.ToString(version.Revision > 0 ? 4 : 3);

    public static string PackageName(Version version) => $"AuroraDesk_Portable_v{Display(version)}.zip";
}
