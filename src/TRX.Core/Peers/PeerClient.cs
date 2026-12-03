using System.Text;

namespace TRX.Core.Peers;

/// <summary>Nome do programa do peer a partir do peer id (estilo Azureus: "-qB5120-").</summary>
public static class PeerClient
{
    private static readonly Dictionary<string, string> Names = new()
    {
        ["qB"] = "qBittorrent",
        ["TR"] = "Transmission",
        ["DE"] = "Deluge",
        ["LT"] = "libtorrent",
        ["lt"] = "rTorrent",
        ["UT"] = "µTorrent",
        ["UM"] = "µTorrent Mac",
        ["BI"] = "BiglyBT",
        ["AZ"] = "Vuze",
        ["BT"] = "BitTorrent",
        ["TX"] = "TRX",
        ["KT"] = "KTorrent",
        ["FD"] = "Free Download Manager",
        ["WW"] = "WebTorrent",
        ["WD"] = "WebTorrent Desktop",
        ["TL"] = "Tribler",
        ["PI"] = "PicoTorrent",
        ["FW"] = "FrostWire",
        ["XL"] = "Xunlei",
        ["SD"] = "Thunder",
        ["AG"] = "Ares",
        ["Tl"] = "Tixati",
        ["BC"] = "BitComet",
        ["LW"] = "LimeWire",
        ["HL"] = "Halite",
        ["BF"] = "Bitflu",
        ["A2"] = "aria2",
    };

    public static string Describe(ReadOnlySpan<byte> peerId)
    {
        if (peerId.Length >= 8 && peerId[0] == '-' && peerId[7] == '-')
        {
            var code = Encoding.ASCII.GetString(peerId[1..3]);
            var version = Encoding.ASCII.GetString(peerId[3..7]);
            var name = Names.GetValueOrDefault(code, code);
            return $"{name} {FormatVersion(code, version)}".TrimEnd();
        }
        if (peerId.Length >= 1 && peerId[0] == 'M')
            return "Mainline";
        if (peerId.Length >= 4 && peerId[..4].SequenceEqual("exbc"u8))
            return "BitComet";
        return "Desconhecido";
    }

    private static string FormatVersion(string code, string version)
    {
        // Transmission 3+: "4060" = 4.0.6. Versões antigas: "2940" = 2.94.
        if (code == "TR" && version.All(char.IsAsciiDigit))
            return version[0] >= '3'
                ? $"{version[0]}.{version[1]}.{version[2]}"
                : $"{version[0]}.{version[1..3]}";

        var parts = version.Select(c => char.IsAsciiDigit(c) ? (c - '0').ToString()
                : char.IsAsciiLetter(c) ? (char.ToUpperInvariant(c) - 'A' + 10).ToString()
                : "")
            .Where(p => p.Length > 0)
            .ToList();
        while (parts.Count > 2 && parts[^1] == "0")
            parts.RemoveAt(parts.Count - 1);
        return string.Join('.', parts);
    }
}
