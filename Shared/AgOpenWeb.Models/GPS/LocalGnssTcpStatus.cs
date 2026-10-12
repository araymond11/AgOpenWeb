// AgOpenWeb — Licensed under GNU GPL v3. See LICENSE.md.
namespace AgOpenWeb.Models.GPS;

public enum LocalGnssTcpState : byte
{
    Disabled, Connecting, WaitingForFix, Streaming, NoFix, Stale, Reconnecting, InvalidSettings
}

/// <summary>Receiver age assumes the tablet's UTC clock is correct; it is not an RTK accuracy.</summary>
public sealed record LocalGnssTcpStatus(bool Enabled, int Port, LocalGnssTcpState State,
    long Bytes, long Fixes, long Rejected, double RateHz, double LastFixAgeSeconds,
    double ReceiverAgeMilliseconds);
