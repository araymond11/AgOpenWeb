using System.Globalization;
using System.Net;
using System.Net.Sockets;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.GPS;
using AgOpenWeb.Models.Timing;
using AgOpenWeb.Services.Gps;

namespace AgOpenWeb.Services.Tests.Gps;

// Written for later authorized execution. These tests connect only to an in-process
// loopback peer; they never contact GNSS Master, a receiver, caster or external host.
[TestFixture, NonParallelizable]
public class LocalGnssTcpServiceTests
{
    [Test]
    public void DefaultSettings_DoNotStartANetworkClient()
    {
        var config = new ConfigurationStore();
        var gps = new GpsService();
        using var service = new LocalGnssTcpService(config, gps);
        service.Start();
        Assert.That(service.Snapshot().State, Is.EqualTo(LocalGnssTcpState.Disabled));
        Assert.That(gps.IsTcpInputSelected, Is.False);
    }

    [TestCase(0)]
    [TestCase(80)]
    [TestCase(5174)]
    [TestCase(65536)]
    public void InvalidPersistedPort_ReservesSourceWithoutOpeningASocket(int port)
    {
        var config = new ConfigurationStore();
        config.Connections.LocalGnssTcp = new(true, port);
        var gps = new GpsService();
        using var service = new LocalGnssTcpService(config, gps);
        service.Start();
        Assert.That(service.Snapshot().State, Is.EqualTo(LocalGnssTcpState.InvalidSettings));
        Assert.That(gps.IsTcpInputSelected, Is.True);
        gps.UpdateGpsData(new GpsData { SentenceType = GpsSentenceType.DeviceLocation, IsValid = true });
        Assert.That(gps.IsConnected, Is.False);
    }

    [Test, Category("LoopbackIntegration")]
    public async Task LocalStream_PublishesQualityTransitions_ThenInvalidatesOnNoFix()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var config = new ConfigurationStore();
        config.Connections.LocalGnssTcp = new(true, ((IPEndPoint)listener.LocalEndpoint).Port);
        var gps = new GpsService();
        using var service = new LocalGnssTcpService(config, gps);
        var first = new TaskCompletionSource<GpsData>(TaskCreationOptions.RunContinuationsAsynchronously);
        var second = new TaskCompletionSource<GpsData>(TaskCreationOptions.RunContinuationsAsynchronously);
        gps.GpsDataUpdated += (_, fix) => { if (!first.TrySetResult(fix)) second.TrySetResult(fix); };
        service.Start();
        using var peer = await listener.AcceptTcpClientAsync(deadline.Token);
        using var stream = peer.GetStream();
        DateTime epoch = DateTime.UtcNow.AddMilliseconds(-100);
        await stream.WriteAsync(Epoch(epoch, 4, "A", "R"), deadline.Token);
        Assert.That((await first.Task.WaitAsync(deadline.Token)).FixQuality, Is.EqualTo(4));
        await stream.WriteAsync(Epoch(epoch.AddMilliseconds(100), 5, "A", "F"), deadline.Token);
        Assert.That((await second.Task.WaitAsync(deadline.Token)).FixQuality, Is.EqualTo(5));
        await stream.WriteAsync(Epoch(epoch.AddMilliseconds(200), 0, "V", "N"), deadline.Token);
        await Until(() => service.Snapshot().State == LocalGnssTcpState.NoFix, deadline.Token);
        Assert.That(gps.IsConnected, Is.False);
        Assert.That(gps.IsTcpInputSelected, Is.True);
        Assert.That(gps.CurrentData.CurrentPosition.Latitude, Is.Not.Zero, "No-fix must not relocate to 0,0");
        config.Connections.LocalGnssTcp = new(false, config.Connections.LocalGnssTcp.Port);
        Assert.That(service.Snapshot().State, Is.EqualTo(LocalGnssTcpState.Disabled));
        Assert.That(gps.IsTcpInputSelected, Is.False);
    }

    [Test, Category("LoopbackIntegration")]
    public async Task Reconnect_DiscardsPartialEpochsAndRetainsExclusiveSelection()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var config = new ConfigurationStore();
        config.Connections.LocalGnssTcp = new(true, ((IPEndPoint)listener.LocalEndpoint).Port);
        var gps = new GpsService();
        using var service = new LocalGnssTcpService(config, gps);
        service.Start();
        using (var firstPeer = await listener.AcceptTcpClientAsync(deadline.Token))
        {
            string time = DateTime.UtcNow.ToString("HHmmss.fff", CultureInfo.InvariantCulture);
            await firstPeer.GetStream().WriteAsync(NmeaEpochReaderTests.Gga(time), deadline.Token);
            await Until(() => service.Snapshot().Bytes > 0, deadline.Token);
        }
        await Until(() => service.Snapshot().State == LocalGnssTcpState.Reconnecting, deadline.Token);
        Assert.That(gps.IsTcpInputSelected, Is.True);
        Assert.That(gps.IsGpsDataOk(), Is.False);
        using var secondPeer = await listener.AcceptTcpClientAsync(deadline.Token);
        DateTime now = DateTime.UtcNow;
        var rmc = NmeaEpochReaderTests.Rmc(now.ToString("HHmmss.fff", CultureInfo.InvariantCulture),
            now.ToString("ddMMyy", CultureInfo.InvariantCulture));
        long bytesBefore = service.Snapshot().Bytes;
        await secondPeer.GetStream().WriteAsync(rmc, deadline.Token);
        await Until(() => service.Snapshot().Bytes > bytesBefore, deadline.Token);
        Assert.That(service.Snapshot().Fixes, Is.Zero, "An RMC on the new connection needs its own GGA");
    }

    [Test, Category("LoopbackIntegration")]
    public async Task Reconnect_CannotRepublishLastEpochEvenWhenHostClockHasNotAdvanced()
    {
        // Freeze receiver/host UTC while the reconnect delay uses real monotonic time.
        // This isolates the cross-connection watermark from the ordinary age rejection.
        var now = new DateTime(2026, 10, 8, 12, 0, 0, 100, DateTimeKind.Utc);
        Clock.Set(new TestClock(now));
        try
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var config = new ConfigurationStore();
            config.Connections.LocalGnssTcp = new(true, ((IPEndPoint)listener.LocalEndpoint).Port);
            var gps = new GpsService();
            using var service = new LocalGnssTcpService(config, gps);
            int publications = 0;
            gps.GpsDataUpdated += (_, _) => Interlocked.Increment(ref publications);
            service.Start();
            byte[] epoch = Epoch(now.AddMilliseconds(-100), 4, "A", "R");
            using (var firstPeer = await listener.AcceptTcpClientAsync(deadline.Token))
            {
                await firstPeer.GetStream().WriteAsync(epoch, deadline.Token);
                await Until(() => Volatile.Read(ref publications) == 1, deadline.Token);
            }
            await Until(() => service.Snapshot().State == LocalGnssTcpState.Reconnecting, deadline.Token);
            using var secondPeer = await listener.AcceptTcpClientAsync(deadline.Token);
            long bytesBefore = service.Snapshot().Bytes;
            await secondPeer.GetStream().WriteAsync(epoch, deadline.Token);
            await Until(() => service.Snapshot().Bytes > bytesBefore, deadline.Token);
            Assert.That(Volatile.Read(ref publications), Is.EqualTo(1));
            Assert.That(service.Snapshot().Rejected, Is.EqualTo(1));
            Assert.That(gps.IsConnected, Is.False);
            await secondPeer.GetStream().WriteAsync(Epoch(now, 4, "A", "R"), deadline.Token);
            await Until(() => Volatile.Read(ref publications) == 2, deadline.Token);
        }
        finally { Clock.Reset(); }
    }

    private static byte[] Epoch(DateTime utc, int quality, string status, string mode)
    {
        string time = utc.ToString("HHmmss.fff", CultureInfo.InvariantCulture);
        return NmeaEpochReaderTests.Gga(time, quality)
            .Concat(NmeaEpochReaderTests.Rmc(time, utc.ToString("ddMMyy", CultureInfo.InvariantCulture), status, mode)).ToArray();
    }

    private static async Task Until(Func<bool> condition, CancellationToken ct)
    {
        while (!condition()) await Task.Delay(10, ct);
    }
}
