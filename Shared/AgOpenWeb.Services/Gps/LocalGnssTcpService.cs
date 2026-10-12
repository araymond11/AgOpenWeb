// AgOpenWeb — Licensed under GNU GPL v3. See LICENSE.md.
using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.GPS;
using AgOpenWeb.Models.Timing;
using AgOpenWeb.Services.Interfaces;

namespace AgOpenWeb.Services.Gps;

/// <summary>
/// Receive-only, loopback-only GNSS input. No DNS, remote host, listen socket,
/// receiver commands or correction writes. Opt-in settings select it exclusively.
/// Owned/disposed by each platform's DI container; starts in the shared WebBackend.
/// </summary>
public sealed class LocalGnssTcpService(ConfigurationStore config, IGpsService gps) : IDisposable
{
    private readonly object _gate = new();
    private readonly HashSet<Task> _workers = new();
    private LocalGnssTcpSettings _settings = new();
    private CancellationTokenSource? _session;
    private bool _started, _disposed;
    private LocalGnssTcpState _state = LocalGnssTcpState.Disabled;
    private long _bytes, _fixes, _rejected, _lastFixTick;
    private readonly Queue<long> _arrivals = new();
    private double _receiverAge = double.NaN;
    private DateTime _lastReceiverUtc = DateTime.MinValue;

    public void Start()
    {
        lock (_gate)
        {
            if (_started || _disposed) return;
            _started = true;
            config.Connections.PropertyChanged += ConfigurationChanged;
            Reconfigure();
        }
    }

    private void ConfigurationChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ConnectionConfig.LocalGnssTcp)) Reconfigure();
    }

    private void Reconfigure()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _session?.Cancel();
            _settings = config.Connections.LocalGnssTcp;
            // A bad persisted port still reserves TCP: do not silently use another GPS.
            gps.SelectTcpInput(_settings.Enabled);
            _bytes = _fixes = _rejected = _lastFixTick = 0;
            _arrivals.Clear();
            _receiverAge = double.NaN;
            _lastReceiverUtc = DateTime.MinValue;
            _state = !_settings.Enabled ? LocalGnssTcpState.Disabled
                : !LocalGnssTcpSettings.IsAllowedPort(_settings.Port) ? LocalGnssTcpState.InvalidSettings
                : LocalGnssTcpState.Connecting;
            _session = null;
            if (_state != LocalGnssTcpState.Connecting) return;
            var session = _session = new CancellationTokenSource();
            int port = _settings.Port;
            Task worker = Task.Run(() => RunAsync(port, session));
            _workers.Add(worker);
            _ = worker.ContinueWith(completed =>
            {
                lock (_gate)
                {
                    _workers.Remove(completed);
                    if (ReferenceEquals(_session, session)) _session = null;
                    session.Dispose();
                }
            }, TaskScheduler.Default);
        }
    }

    public LocalGnssTcpStatus Snapshot()
    {
        lock (_gate)
        {
            double age = _lastFixTick == 0 ? double.NaN : Stopwatch.GetElapsedTime(_lastFixTick).TotalSeconds;
            var state = _state == LocalGnssTcpState.Streaming && age > 0.3 ? LocalGnssTcpState.Stale : _state;
            double rate = _arrivals.Count < 2 || age > 1 ? 0
                : (_arrivals.Count - 1) / Stopwatch.GetElapsedTime(_arrivals.Peek(), _arrivals.Last()).TotalSeconds;
            return new(_settings.Enabled, _settings.Port, state, _bytes, _fixes, _rejected,
                double.IsFinite(rate) ? rate : 0, age, _receiverAge);
        }
    }

    private async Task RunAsync(int port, CancellationTokenSource session)
    {
        CancellationToken ct = session.Token;
        byte[] buffer = new byte[4096];
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var reader = new NmeaEpochReader(); // discard half-epochs on every reconnect
                try
                {
                    SetState(session, LocalGnssTcpState.Connecting);
                    using var client = new TcpClient(AddressFamily.InterNetwork) { NoDelay = true };
                    using (var connect = CancellationTokenSource.CreateLinkedTokenSource(ct))
                    {
                        connect.CancelAfter(TimeSpan.FromSeconds(3));
                        await client.ConnectAsync(IPAddress.Loopback, port, connect.Token).ConfigureAwait(false);
                    }
                    SetState(session, LocalGnssTcpState.WaitingForFix);
                    using var stream = client.GetStream();
                    long window = Stopwatch.GetTimestamp(), windowBytes = 0;
                    while (!ct.IsCancellationRequested)
                    {
                        using var read = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        read.CancelAfter(TimeSpan.FromSeconds(3));
                        int count = await stream.ReadAsync(buffer.AsMemory(), read.Token).ConfigureAwait(false);
                        if (count == 0) break;
                        // Bound hostile/local misconfiguration traffic; no unbounded work queue.
                        if (Stopwatch.GetElapsedTime(window).TotalSeconds >= 1)
                        { window = Stopwatch.GetTimestamp(); windowBytes = 0; }
                        windowBytes += count;
                        if (windowBytes > 262144) throw new IOException("GNSS input rate limit exceeded.");
                        var nowUtc = Clock.Current.UtcNow;
                        long rejectedBefore = reader.Rejected;
                        var fixes = reader.Feed(buffer.AsSpan(0, count), nowUtc);
                        lock (_gate)
                        {
                            if (ct.IsCancellationRequested || !ReferenceEquals(_session, session)) return;
                            _bytes += count;
                            _rejected += reader.Rejected - rejectedBefore;
                            // If TCP coalesced multiple epochs, publish only the newest, never
                            // replay a burst of old positions through the guidance pipeline.
                            if (fixes.Count == 0) continue;
                            var fix = fixes[^1];
                            // Retain the watermark across reconnects, even though each
                            // connection gets a fresh sentence/half-epoch assembler.
                            if (fix.Timestamp <= _lastReceiverUtc) { _rejected++; continue; }
                            _lastReceiverUtc = fix.Timestamp;
                            _fixes += fixes.Count;
                            _lastFixTick = Stopwatch.GetTimestamp();
                            _arrivals.Enqueue(_lastFixTick);
                            if (_arrivals.Count > 16) _arrivals.Dequeue();
                            _receiverAge = (nowUtc - fix.Timestamp).TotalMilliseconds;
                            if (!fix.IsValid)
                            {
                                _state = LocalGnssTcpState.NoFix;
                                gps.InvalidateTcpInput();
                                continue;
                            }
                            _state = LocalGnssTcpState.Streaming;
                            gps.UpdateGpsData(fix); // event only; shared worker computes guidance
                        }
                    }
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested) { /* timeout */ }
                catch (SocketException) { /* retry, without leaking exception/server text to UI */ }
                catch (IOException) { /* closed or invalid stream */ }
                SetState(session, LocalGnssTcpState.Reconnecting);
                await Task.Delay(TimeSpan.FromSeconds(2), ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }

    private void SetState(CancellationTokenSource session, LocalGnssTcpState state)
    {
        lock (_gate)
        {
            if (!ReferenceEquals(_session, session) || session.IsCancellationRequested) return;
            _state = state;
            if (state == LocalGnssTcpState.Reconnecting)
            {
                _arrivals.Clear();
                gps.InvalidateTcpInput();
            }
        }
    }

    public void Dispose()
    {
        Task[] workers;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            config.Connections.PropertyChanged -= ConfigurationChanged;
            _session?.Cancel();
            workers = _workers.ToArray();
        }
        // Never wait while holding _gate: canceled readers must be able to leave it.
        Task.WhenAll(workers).GetAwaiter().GetResult();
        // Keep selection reserved until the host is gone. Disposal cannot enable UDP/SIM.
        gps.InvalidateTcpInput();
    }
}
