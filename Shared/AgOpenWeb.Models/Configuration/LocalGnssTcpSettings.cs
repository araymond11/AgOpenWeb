// AgOpenWeb — Licensed under GNU GPL v3. See LICENSE.md.
namespace AgOpenWeb.Models.Configuration;

/// <summary>Opt-in, receive-only GNSS stream on this device. No configurable remote host.</summary>
public sealed record LocalGnssTcpSettings(bool Enabled = false, int Port = 10110)
{
    public static bool IsAllowedPort(int port) => port is >= 1024 and <= 65535 && port != 5174;
}
