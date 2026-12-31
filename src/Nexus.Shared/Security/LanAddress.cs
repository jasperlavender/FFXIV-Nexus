using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace Nexus.Shared.Security;

public sealed record LanInfo(string Adapter, IPAddress Address, int Prefix);

/// <summary>
/// Picks the one address to listen on. VPN and virtual adapters are never picked automatically: Windows
/// treats Tailscale as a private network, so listening everywhere would expose the app there.
/// </summary>
public static class LanAddress
{
    private static readonly string[] Virtual = ["tailscale", "vmware", "virtualbox", "hyper-v", "wsl", "vethernet", "wireguard", "openvpn", "tap-", "wintun", "mullvad", "zerotier", "loopback", "bluetooth"];

    public static LanInfo? Pick(string? preferred)
    {
        var all = All();
        if (preferred is not null) return all.FirstOrDefault(a => a.Info.Adapter == preferred).Info;
        return all.Where(a => a.Gateway && !a.IsVirtual).Select(a => a.Info).FirstOrDefault();
    }

    public static List<(LanInfo Info, bool Gateway, bool IsVirtual)> All()
    {
        var list = new List<(LanInfo, bool, bool)>();
        foreach (var n in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (n.OperationalStatus != OperationalStatus.Up || n.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
            var p = n.GetIPProperties();
            var ip = p.UnicastAddresses.FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetwork && IsPrivate(a.Address));
            if (ip is null) continue;
            var gateway = p.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any));
            list.Add((new LanInfo(n.Name, ip.Address, ip.PrefixLength), gateway, IsVirtual(n)));
        }
        return list;
    }

    private static bool IsVirtual(NetworkInterface n) =>
        n.NetworkInterfaceType is not (NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.Wireless80211)
        || Virtual.Any(v => $"{n.Name} {n.Description}".Contains(v, StringComparison.OrdinalIgnoreCase));

    /// <summary>Home-network ranges only, so the app never listens on a public or Tailscale (100.64/10) address.</summary>
    internal static bool IsPrivate(IPAddress a)
    {
        var b = a.GetAddressBytes();
        return b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168);
    }

    public static bool SameSubnet(IPAddress a, IPAddress b, int prefix)
    {
        var x = a.MapToIPv4().GetAddressBytes(); var y = b.MapToIPv4().GetAddressBytes();
        for (var i = 0; i < 4; i++)
        {
            var bits = Math.Clamp(prefix - i * 8, 0, 8);
            var mask = (byte)(0xFF << (8 - bits));
            if ((x[i] & mask) != (y[i] & mask)) return false;
        }
        return true;
    }
}
