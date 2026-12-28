using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace LanVoiceInput;

public sealed record NetworkEndpointOption(string Ip, string AdapterName, int Priority)
{
    public override string ToString() => $"{Ip} ({AdapterName})";
}

public static class NetworkHelper
{
    private static readonly string[] VirtualKeywords =
    [
        "virtual", "vmware", "vbox", "virtualbox", "hyper-v", "wsl",
        "docker", "loopback", "tailscale", "zerotier", "clash", "mihomo",
        "tun", "tap", "vpn", "wireguard", "meta", "bluetooth", "npcap", "teredo"
    ];

    public static List<NetworkEndpointOption> GetLocalIpv4Options()
    {
        var results = new List<NetworkEndpointOption>();

        foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (ni.OperationalStatus != OperationalStatus.Up)
                continue;
            if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                continue;

            var props = ni.GetIPProperties();
            var hasGateway = props.GatewayAddresses.Any(g =>
                g.Address.AddressFamily == AddressFamily.InterNetwork &&
                !g.Address.Equals(IPAddress.Any));

            var lowerName = $"{ni.Name} {ni.Description}".ToLowerInvariant();
            var isVirtual = VirtualKeywords.Any(k => lowerName.Contains(k));

            foreach (var ua in props.UnicastAddresses)
            {
                if (ua.Address.AddressFamily != AddressFamily.InterNetwork)
                    continue;

                var ip = ua.Address.ToString();
                if (ip.StartsWith("127.") || ip.StartsWith("169.254."))
                    continue;

                int priority = 0;
                if (hasGateway) priority += 50;
                if (!isVirtual) priority += 40;
                if (ni.NetworkInterfaceType == NetworkInterfaceType.Wireless80211) priority += 20;
                else if (ni.NetworkInterfaceType == NetworkInterfaceType.Ethernet) priority += 18;
                if (ip.StartsWith("192.168.")) priority += 15;
                else if (ip.StartsWith("10.")) priority += 10;
                else if (ip.StartsWith("172.")) priority += 8;

                results.Add(new NetworkEndpointOption(ip, ni.Name, priority));
            }
        }

        if (results.Count == 0)
        {
            results.Add(new NetworkEndpointOption("127.0.0.1", "Localhost", 0));
        }

        return results
            .GroupBy(x => x.Ip)
            .Select(g => g.OrderByDescending(x => x.Priority).First())
            .OrderByDescending(x => x.Priority)
            .ToList();
    }
}
