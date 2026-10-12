// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// Licensed under GNU GPL v3. See LICENSE.md.

using Android.Content;
using Android.Content.PM;
using Android.Locations;
using Android.OS;
using AgOpenWeb.Services.Gps;
using AgOpenWeb.Services.Interfaces;

namespace AgOpenWeb.Android.Services;

/// <summary>
/// Listens to external mock locations (GNSS Master). Owned by BackendService, not the
/// WebView. Android callbacks only convert and publish; the shared pipeline owns guidance.
/// </summary>
internal sealed class AndroidLocationSource : Java.Lang.Object, ILocationListener
{
    private readonly LocationManager _manager;
    private readonly IGpsService _gps;
    private readonly HandlerThread _thread = new("AgOpenWeb location");
    private long _lastElapsedNanos;
    private volatile bool _stopped;

    public static bool HasPermission(Context context) =>
        context.CheckSelfPermission(global::Android.Manifest.Permission.AccessFineLocation) == Permission.Granted;

    public AndroidLocationSource(Context context, IGpsService gps)
    {
        _manager = (LocationManager)context.GetSystemService(Context.LocationService)!;
        _gps = gps;
    }

    public void Start()
    {
        _thread.Start();
        // GPS actively requests fixes; passive also hears mock fixes published through
        // another provider. Deduplicate by monotonic fix time, not callback arrival time.
        foreach (var provider in new[] { LocationManager.GpsProvider, LocationManager.PassiveProvider })
        {
            if (_manager.AllProviders.Contains(provider))
                _manager.RequestLocationUpdates(provider, 100L, 0f, this, _thread.Looper!);
        }
        Console.WriteLine("[AndroidLocation] Listening for external mock locations (GNSS Master).");
    }

    public void Stop()
    {
        if (_stopped) return;
        _stopped = true;
        try { _manager.RemoveUpdates(this); }
        catch (Java.Lang.SecurityException) { /* permission was revoked */ }
        _thread.QuitSafely();
        // Drain any publication before the backend's DI container is disposed.
        if (_thread.IsAlive) _thread.Join();
        _thread.Dispose();
    }

    public void OnLocationChanged(Location location)
    {
        // Treat provider fields as untrusted. Validate before subtraction/conversion:
        // an arbitrary mock timestamp must not overflow or throw on this callback thread.
        long elapsedNanos = location.ElapsedRealtimeNanos;
        long nowNanos = SystemClock.ElapsedRealtimeNanos();
        long unixMillis = location.Time;
        if (_stopped || elapsedNanos <= _lastElapsedNanos || elapsedNanos > nowNanos
            || nowNanos - elapsedNanos > 2_000_000_000L
            || unixMillis < -62_135_596_800_000L || unixMillis > 253_402_300_799_999L)
            return;
        var age = TimeSpan.FromTicks((nowNanos - elapsedNanos) / 100);
#pragma warning disable CS0618, CA1422 // IsFromMockProvider also works on API 23–30.
        bool isMock = location.IsFromMockProvider;
#pragma warning restore CS0618, CA1422
        double? altitude = OperatingSystem.IsAndroidVersionAtLeast(34) && location.HasMslAltitude
            ? location.MslAltitudeMeters : null;
        var fix = ExternalLocationMapper.Map(location.Latitude, location.Longitude, altitude,
            location.HasSpeed ? location.Speed : null,
            location.HasBearing ? location.Bearing : null,
            location.HasAccuracy ? location.Accuracy : null, isMock, age,
            DateTimeOffset.FromUnixTimeMilliseconds(unixMillis).UtcDateTime);
        if (fix == null) return;
        _lastElapsedNanos = elapsedNanos;
        _gps.UpdateGpsData(fix);
    }

    public void OnProviderDisabled(string provider) =>
        Console.WriteLine($"[AndroidLocation] Provider disabled: {provider}; waiting for fresh fixes.");

    public void OnProviderEnabled(string provider) =>
        Console.WriteLine($"[AndroidLocation] Provider enabled: {provider}.");

#pragma warning disable CS0672, CS0618, CA1422
    public void OnStatusChanged(string? provider, Availability status, Bundle? extras) { }
#pragma warning restore CS0672, CS0618, CA1422
}
