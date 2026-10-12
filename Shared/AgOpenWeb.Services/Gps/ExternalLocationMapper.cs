// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// Licensed under GNU GPL v3. See LICENSE.md.

using AgOpenWeb.Models;

namespace AgOpenWeb.Services.Gps;

/// <summary>Converts an external OS location without inventing receiver metadata.</summary>
public static class ExternalLocationMapper
{
    public static GpsData? Map(double latitude, double longitude, double? altitude,
        double? speed, double? bearing, double? accuracyMeters, bool isMock,
        TimeSpan age, DateTime timestamp)
    {
        // Only the external mock-location source (e.g. GNSS Master), never the tablet's
        // internal GPS. In particular, losing the receiver must not move the tractor
        // to the tablet's less accurate position. Do not replay cached/invalid fixes.
        if (!isMock || age < TimeSpan.Zero || age > TimeSpan.FromSeconds(2)
            || !double.IsFinite(latitude) || latitude is < -90 or > 90
            || !double.IsFinite(longitude) || longitude is < -180 or > 180
            || accuracyMeters is not { } accuracy || !double.IsFinite(accuracy) || accuracy <= 0)
            return null;

        return new GpsData
        {
            CurrentPosition = new Position
            {
                Latitude = latitude,
                Longitude = longitude,
                // Android's ordinary altitude is ellipsoidal. The platform adapter supplies
                // MSL when available; otherwise altitude is unknown, not sea-level zero.
                Altitude = altitude is { } a && double.IsFinite(a) ? a : double.NaN,
                Speed = speed is { } s && double.IsFinite(s) && s >= 0 ? s : 0,
                Heading = bearing is { } b && double.IsFinite(b) ? (b % 360 + 360) % 360 : 0,
            },
            FixQuality = 1, // Location does not expose RTK fixed/float.
            IsValid = true, // Satellite count is unavailable through this API.
            HorizontalAccuracyMeters = accuracy,
            SentenceType = GpsSentenceType.DeviceLocation,
            Timestamp = timestamp,
            // No HDOP, correction age, satellites, dual heading or IMU are fabricated.
        };
    }
}
