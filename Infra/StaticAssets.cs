using System.Globalization;

namespace ExamOps.Infra;

public static class StaticAssets
{
    public static string Version { get; } = ResolveVersion(
        typeof(StaticAssets).Assembly.Location,
        Environment.ProcessPath,
        typeof(StaticAssets).Assembly.GetName().Version);

    // 三层回落：单文件发布时 Assembly.Location 为空，改用 Environment.ProcessPath（指向主可执行文件）；两者皆空才回落程序集版本号。
    internal static string ResolveVersion(string? assemblyLocation, string? processPath, Version? assemblyVersion)
    {
        if (!string.IsNullOrEmpty(assemblyLocation) && File.Exists(assemblyLocation))
            return File.GetLastWriteTimeUtc(assemblyLocation).ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
        if (!string.IsNullOrEmpty(processPath) && File.Exists(processPath))
            return File.GetLastWriteTimeUtc(processPath).ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
        return assemblyVersion?.ToString() ?? "0";
    }
}
