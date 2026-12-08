using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace ExamOps.Infra.Ui;

public static class LanAddressProbe
{
    private static readonly string[] VirtualKeywords =
    [
        "vethernet", "hyper-v", "wsl", "docker", "vbox", "virtualbox", "vmware",
        "virtual", "vpn", "tap", "tun", "zerotier", "tailscale", "bluetooth", "npcap"
    ];

    internal readonly record struct LanCandidate(IPAddress Address, string Identity, bool HasIPv4Gateway)
    {
        public int Score
        {
            get
            {
                var score = 0;
                if (HasIPv4Gateway) score += 1000;
                var octets = Address.GetAddressBytes();
                if (octets[0] == 192 && octets[1] == 168) score += 300;
                else if (octets[0] == 10) score += 200;
                else if (octets[0] == 172 && octets[1] >= 16 && octets[1] <= 31) score += 100;
                var identity = Identity;
                if (VirtualKeywords.Any(k => identity.Contains(k, StringComparison.OrdinalIgnoreCase))) score -= 500;
                return score;
            }
        }
    }

    internal static IEnumerable<LanCandidate> Rank(IEnumerable<LanCandidate> candidates)
        => candidates.OrderByDescending(c => c.Score);

    public static string? TryGetPrimaryLanIPv4()
    {
        var candidates = new List<LanCandidate>();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up) continue;
            if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
            var properties = nic.GetIPProperties();
            var hasGateway = properties.GatewayAddresses.Any(gateway =>
                gateway.Address.AddressFamily == AddressFamily.InterNetwork
                && !IPAddress.IsLoopback(gateway.Address)
                && !gateway.Address.Equals(IPAddress.Any));
            foreach (var address in properties.UnicastAddresses)
            {
                if (address.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                if (IPAddress.IsLoopback(address.Address)) continue;
                candidates.Add(new LanCandidate(address.Address, $"{nic.Name} {nic.Description}", hasGateway));
            }
        }
        return Rank(candidates).Select(c => c.Address.ToString()).FirstOrDefault();
    }
}
