using System.Net;
using System.Net.Sockets;

namespace Fleetcfg.Hub;

internal static class EdgeFence
{
    internal static IPAddress? Parse(string? value)
    {
        if (string.IsNullOrEmpty(value)) return null;
        if (!IPAddress.TryParse(value, out var address) ||
            (address.AddressFamily == AddressFamily.InterNetwork && address.ToString() != value))
            throw new ArgumentException("FCFG_EDGE_ADDR must be a literal IP address");
        return address;
    }

    internal static bool Allows(IPAddress? peer, IPAddress? edge) =>
        edge is null || peer is not null && peer.MapToIPv6().Equals(edge.MapToIPv6());
}
