using System.Globalization;

namespace ExamOps.Infra;

public static class StaticAssets
{
    public static string Version { get; } = GetVersion();

    private static string GetVersion()
    {
        // shortcut: 单文件发布时无程序集文件可读，回落到程序集版本号。
        var location = typeof(StaticAssets).Assembly.Location;
        return File.Exists(location)
            ? File.GetLastWriteTimeUtc(location).ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture)
            : typeof(StaticAssets).Assembly.GetName().Version?.ToString() ?? "0";
    }
}
