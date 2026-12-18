// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
//
// Licensed under GNU GPL v3. See LICENSE.md.

using System;
using System.Threading.Tasks;
using Android.App;
using Android.Content;
using Android.Net.Wifi;
using Android.OS;
using AgOpenWeb.Android.Services;
using AgOpenWeb.Services.Interfaces;
using Microsoft.Extensions.DependencyInjection;

namespace AgOpenWeb.Android;

/// <summary>
/// Foreground service that owns the in-process guidance backend (<see cref="AndroidBackendHost"/>)
/// for the all-in-one launcher. A foreground service with a persistent notification is what keeps
/// Android from killing the process — so the 100 Hz control loop, UDP to the AiO hardware, and the
/// LAN web feed keep running while the WebView Activity is backgrounded (or the screen is off).
///
/// Type = specialUse: this is a long-running guidance host, not a fit for dataSync (Android 15 caps
/// it at a few hours/day) or a companion-device association. specialUse has no daily limit and needs
/// no prerequisite, which suits a sideloaded in-cab app. Location is added at runtime only
/// after a visible Activity has obtained precise-location permission.
/// </summary>
[Service(
    Name = "com.agopenweb.android.BackendService",
    Exported = false,
    ForegroundServiceType = global::Android.Content.PM.ForegroundService.TypeSpecialUse | global::Android.Content.PM.ForegroundService.TypeLocation)]
internal sealed class BackendService : Service
{
    // _v2: channel settings are immutable once created, so bumping the id is the only way to
    // turn OFF the launcher-icon badge that the original "agopenweb_host" channel showed.
    private const string ChannelId = "agopenweb_host_v2";
    private const string OldChannelId = "agopenweb_host";
    private const int NotificationId = 1;

    private static AndroidBackendHost? _host;
    private static readonly object Gate = new();
    private static WifiManager.WifiLock? _wifiLock;
    private static WifiManager.MulticastLock? _multicastLock;

    /// <summary>Completes with the bound server port once the backend is serving, so the WebView
    /// Activity can wait for the host before it navigates to localhost (avoids a blank "connection
    /// refused" first paint). Recreated per service start.</summary>
    public static TaskCompletionSource<int> HostReady { get; private set; } =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static TaskCompletionSource<bool> HostStopped { get; set; } = CompletedStopSignal();

    private static TaskCompletionSource<bool> CompletedStopSignal()
    {
        var signal = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        signal.SetResult(true);
        return signal;
    }

    private const string EnableLocationExtra = "enableLocation";
    private readonly Handler _mainHandler = new(Looper.MainLooper!);
    private AndroidLocationSource? _locationSource;
    private bool _locationForeground;
    private bool _destroyed;

    public static void Start(Context context, bool enableLocation = false)
    {
        var intent = new Intent(context, typeof(BackendService));
        intent.PutExtra(EnableLocationExtra, enableLocation);
        if (OperatingSystem.IsAndroidVersionAtLeast(26))
            context.StartForegroundService(intent);
        else
            context.StartService(intent);
    }

    /// <summary>Start a fresh host and return the readiness task for that exact start.</summary>
    public static Task<int> StartAndWaitAsync(Context context, bool enableLocation = false)
    {
        Task<int> ready;
        lock (Gate)
        {
            if (_host == null && HostReady.Task.IsCompleted)
                HostReady = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            ready = HostReady.Task;
        }
        Start(context, enableLocation);
        return ready;
    }

    /// <summary>Stop the host (the user chose Exit). <see cref="OnDestroy"/> saves state.</summary>
    public static void Stop(Context context) => context.StopService(new Intent(context, typeof(BackendService)));

    /// <summary>Stop the host and wait until its final settings/state save has completed.</summary>
    public static async Task StopAndWaitAsync(Context context, TimeSpan timeout)
    {
        Task stopped;
        lock (Gate) stopped = HostStopped.Task;
        if (stopped.IsCompleted && _host == null) return;
        Stop(context);
        await stopped.WaitAsync(timeout).ConfigureAwait(false);
    }

    public override IBinder? OnBind(Intent? intent) => null;

    public override void OnCreate()
    {
        base.OnCreate();
        CreateNotificationChannel();
    }

    public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId)
    {
        // Enter the foreground immediately (must happen within ~5 s of StartForegroundService).
        var notification = BuildNotification();
        bool useLocation = AndroidLocationSource.HasPermission(this)
            && (_locationForeground || intent?.GetBooleanExtra(EnableLocationExtra, false) == true);
        var type = OperatingSystem.IsAndroidVersionAtLeast(34)
            ? global::Android.Content.PM.ForegroundService.TypeSpecialUse
            : (global::Android.Content.PM.ForegroundService)0;
        try
        {
            if (OperatingSystem.IsAndroidVersionAtLeast(29))
                StartForeground(NotificationId, notification, type | (useLocation
                    ? global::Android.Content.PM.ForegroundService.TypeLocation : 0));
            else
                StartForeground(NotificationId, notification);
        }
        catch (Java.Lang.SecurityException ex)
        {
            // Permission/activity visibility may have changed since the request. Keep the
            // network guidance host available and retry location when the Activity resumes.
            Console.WriteLine($"[BackendService] Location not available: {ex.Message}");
            useLocation = false;
            if (OperatingSystem.IsAndroidVersionAtLeast(29)) StartForeground(NotificationId, notification, type);
            else StartForeground(NotificationId, notification);
        }
        _locationForeground = useLocation;
        if (!useLocation) StopLocation();
        else TryStartLocation();

        AcquireNetworkLocks();

        // Build + start the backend once, off the main thread (DI graph + VM + server bind).
        lock (Gate)
        {
            if (_host == null)
            {
                if (HostReady.Task.IsCompleted)
                    HostReady = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
                HostStopped = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                var host = new AndroidBackendHost();
                _host = host;
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await host.StartAsync().ConfigureAwait(false);
                        HostReady.TrySetResult(host.Port);
                        _mainHandler.Post(TryStartLocation);
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"[BackendService] host start FAILED: {ex}");
                        HostReady.TrySetException(ex);
                    }
                });
            }
        }

        // Sticky: if Android kills us under memory pressure, restart the service (no intent).
        return StartCommandResult.Sticky;
    }

    // NOTE: we deliberately do NOT stop the host on OnTaskRemoved (swipe-away from Recents).
    // This is an in-cab guidance host that LAN clients connect to, so it must keep serving even
    // when the local WebView Activity is dismissed — like a navigation or music app. Tying
    // shutdown to task-removal also raced badly: the Activity/WebView can outlive the removed
    // task and then retry forever against a host that was stopped but not restarted. The host
    // runs until the user answers Exit to the Back prompt (MainActivity), or force-stops the app
    // (state is saved on every Activity OnPause).

    private void TryStartLocation()
    {
        if (_destroyed || !_locationForeground || _locationSource != null || _host?.IsRunning != true) return;
        var gps = AndroidApp.Services?.GetService<IGpsService>();
        if (gps == null) return;
        try
        {
            _locationSource = new AndroidLocationSource(this, gps);
            _locationSource.Start();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[BackendService] Location listener failed: {ex.Message}");
            StopLocation();
        }
    }

    private void StopLocation()
    {
        _locationSource?.Stop();
        _locationSource?.Dispose();
        _locationSource = null;
    }

    public override void OnDestroy()
    {
        _destroyed = true;
        StopLocation();
        AndroidBackendHost? host;
        lock (Gate) { host = _host; _host = null; }
        if (host != null)
        {
            // Block briefly so the config + field-state save completes before the process exits.
            try { host.StopAsync().GetAwaiter().GetResult(); }
            catch (Exception ex) { Console.WriteLine($"[BackendService] host stop failed: {ex.Message}"); }
        }
        ReleaseNetworkLocks();
        HostStopped.TrySetResult(true);
        base.OnDestroy();
    }

    private void AcquireNetworkLocks()
    {
        try
        {
            var wifiManager = (WifiManager?)GetSystemService(WifiService);
            if (wifiManager != null)
            {
                if (_wifiLock == null)
                {
                    // The one-argument overload is WIFI_MODE_FULL, which Android documents as
                    // non-functional. FullLowLatency (API 29+) keeps the radio out of power save
                    // while the app is in the foreground with the screen on, which the launcher
                    // guarantees; FullHighPerf is the pre-29 equivalent (and maps to it since 34).
                    var mode = OperatingSystem.IsAndroidVersionAtLeast(29) ? global::Android.Net.WifiMode.FullLowLatency : global::Android.Net.WifiMode.FullHighPerf;
                    _wifiLock = wifiManager.CreateWifiLock(mode, "AgOpenWeb:WifiLock");
                    _wifiLock?.SetReferenceCounted(false);
                    _wifiLock?.Acquire();
                }

                if (_multicastLock == null)
                {
                    _multicastLock = wifiManager.CreateMulticastLock("AgOpenWeb:MulticastLock");
                    _multicastLock?.SetReferenceCounted(false);
                    _multicastLock?.Acquire();
                }
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[BackendService] failed to acquire Wi-Fi/multicast locks: {ex.Message}");
        }
    }

    private static void ReleaseNetworkLocks()
    {
        try
        {
            if (_wifiLock != null && _wifiLock.IsHeld)
            {
                _wifiLock.Release();
                _wifiLock = null;
            }
            if (_multicastLock != null && _multicastLock.IsHeld)
            {
                _multicastLock.Release();
                _multicastLock = null;
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[BackendService] failed to release Wi-Fi/multicast locks: {ex.Message}");
        }
    }

    private Notification BuildNotification()
    {
        var builder = OperatingSystem.IsAndroidVersionAtLeast(26)
            ? new Notification.Builder(this, ChannelId)
            : new Notification.Builder(this);
        builder.SetContentTitle("AgOpenWeb")
            .SetContentText("Guidance host running — open the app or browse to this device on :5174")
            .SetSmallIcon(Resource.Drawable.ic_start_agopenweb)
            .SetCategory(Notification.CategoryService)
            .SetOngoing(true);
        return builder.Build();
    }

    private void CreateNotificationChannel()
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(26)) return;
        var manager = (NotificationManager?)GetSystemService(NotificationService);
        if (manager == null) return;
        // Drop the old badged channel so it doesn't linger in the app's notification settings.
        manager.DeleteNotificationChannel(OldChannelId);
        var channel = new NotificationChannel(ChannelId, "AgOpenWeb host", NotificationImportance.Low)
        {
            Description = "Keeps the guidance host running in the background.",
        };
        // An ongoing foreground-service notification shouldn't put a count/dot on the launcher icon.
        channel.SetShowBadge(false);
        manager.CreateNotificationChannel(channel);
    }
}
