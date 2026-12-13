using System.Net;
using System.Net.Sockets;
using Microsoft.AspNetCore.Http;

namespace ExamOps.Infra.Logging;

/// <summary>
/// 终端 HTTP 访问日志的降噪与客户端地址归一化；纯静态工具，不引用业务层。
/// </summary>
public static class RequestLogging
{
    private static readonly string[] SuppressedPrefixes =
    [
        "/_blazor", "/_framework", "/_content", "/Components", "/css", "/js", "/img", "/fonts", "/health"
    ];

    private static readonly string[] SuppressedExactPaths =
    [
        "/favicon.svg", "/favicon.ico", "/app.css", "/examops.styles.css"
    ];

    private static readonly string[] WildcardHosts = ["0.0.0.0", "::", "*", "+"];

    public static bool ShouldLogAccessPath(PathString path)
    {
        foreach (var prefix in SuppressedPrefixes)
            if (path.StartsWithSegments(prefix))
                return false;
        var value = path.Value ?? "/";
        foreach (var exact in SuppressedExactPaths)
            if (string.Equals(value, exact, StringComparison.OrdinalIgnoreCase))
                return false;
        return true;
    }

    public static string FormatClientAddress(IPAddress? address, int port)
    {
        if (address is null) return "unknown";
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (IPAddress.IsLoopback(address) && address.AddressFamily == AddressFamily.InterNetworkV6)
            address = IPAddress.Loopback;
        if (port > 0)
            return address.AddressFamily == AddressFamily.InterNetworkV6
                ? $"[{address}]:{port}"
                : $"{address}:{port}";
        return address.ToString();
    }

    public sealed record AccessEndpoints(string LocalUrl, string? LanUrl, string? PublicUrl, string HealthUrl);

    public static AccessEndpoints BuildAccessEndpoints(
        IEnumerable<string> boundAddresses, string? lanIpv4, string? publicBaseUrl)
    {
        string? raw = null;
        foreach (var candidate in boundAddresses)
        {
            var trimmed = candidate?.Trim();
            if (string.IsNullOrEmpty(trimmed)) continue;
            if (trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                || trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                raw = trimmed;
                break;
            }
        }

        var scheme = "http";
        var port = 5080;
        var host = "localhost";
        var isWildcard = true;

        if (raw is not null)
        {
            var schemeEnd = raw.IndexOf("://", StringComparison.Ordinal);
            if (schemeEnd > 0)
            {
                var parsedScheme = raw[..schemeEnd].ToLowerInvariant();
                if (parsedScheme is "http" or "https") scheme = parsedScheme;
            }

            var rest = raw[(Math.Max(schemeEnd, 0) + 3)..];
            var pathIndex = rest.IndexOf('/');
            var authority = pathIndex >= 0 ? rest[..pathIndex] : rest;
            string hostPart;
            string portPart;
            if (authority.StartsWith('['))
            {
                var close = authority.IndexOf(']');
                hostPart = close >= 0 ? authority[..(close + 1)] : authority;
                var suffix = close >= 0 ? authority[(close + 1)..] : "";
                portPart = suffix.StartsWith(':') ? suffix[1..] : "";
            }
            else
            {
                var colon = authority.IndexOf(':');
                hostPart = colon >= 0 ? authority[..colon] : authority;
                portPart = colon >= 0 ? authority[(colon + 1)..] : "";
            }

            if (int.TryParse(portPart, out var parsedPort) && parsedPort is >= 1 and <= 65535)
                port = parsedPort;

            isWildcard = IsWildcardHost(hostPart);
            var parseHost = isWildcard ? "0.0.0.0" : hostPart;
            if (!isWildcard && hostPart.Length > 0
                && Uri.TryCreate($"{scheme}://{parseHost}:{port}", UriKind.Absolute, out _))
                host = hostPart;
        }

        var localUrl = isWildcard
            ? $"{scheme}://localhost:{port}"
            : $"{scheme}://{host}:{port}";
        var lanUrl = isWildcard && !string.IsNullOrWhiteSpace(lanIpv4)
            ? $"{scheme}://{lanIpv4.Trim()}:{port}"
            : null;
        var publicUrl = string.IsNullOrWhiteSpace(publicBaseUrl) ? null : publicBaseUrl.Trim().TrimEnd('/');
        return new AccessEndpoints(localUrl, lanUrl, publicUrl, $"{localUrl}/health/ready");
    }

    private static bool IsWildcardHost(string host)
    {
        var normalized = host.Trim().Trim('[').Trim(']').ToLowerInvariant();
        return WildcardHosts.Contains(normalized);
    }
}
