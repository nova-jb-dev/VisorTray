using System.Reflection;

namespace VisorTray.Services;

internal static class AppVersionInfo
{
    public static string DisplayTag { get; } = ResolveDisplayTag();
    public static string SemVer { get; } = ResolveSemVer();

    private static string ResolveDisplayTag()
    {
        var attr = Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>();
        string raw = attr?.InformationalVersion ?? ResolveSemVer();
        int plus = raw.IndexOf('+');
        if (plus >= 0)
        {
            raw = raw[..plus];
        }

        raw = raw.Trim();
        return raw.StartsWith('v') || raw.StartsWith('V') ? raw : $"v{raw}";
    }

    private static string ResolveSemVer()
    {
        Version? v = Assembly.GetExecutingAssembly().GetName().Version;
        return v is not null ? $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}" : "0.1.0";
    }
}
