using AgOpenWeb.Models;
using AgOpenWeb.Models.Timing;

namespace AgOpenWeb.Services.Tests.Gps;

[TestFixture, NonParallelizable]
public class LocationSourceArbitrationTests
{
    private TestClock _clock = null!;
    private GpsService _gps = null!;
    private readonly List<GpsData> _published = new();

    [SetUp]
    public void SetUp()
    {
        _clock = new TestClock();
        Clock.Set(_clock);
        _gps = new GpsService();
        _published.Clear();
        _gps.GpsDataUpdated += (_, fix) => _published.Add(fix);
    }

    [TearDown]
    public void TearDown() => Clock.Reset();

    private static GpsData Fix(GpsSentenceType source) => new() { SentenceType = source, IsValid = true };

    [Test]
    public void SelectedTcp_BlocksUdpMockAndSimulator_EvenDuringOutage()
    {
        _gps.SelectTcpInput(true);
        _gps.MarkRealGpsParsed();
        _gps.UpdateGpsData(Fix(GpsSentenceType.Paogi));
        _gps.UpdateGpsData(Fix(GpsSentenceType.DeviceLocation));
        _gps.UpdateGpsData(Fix(GpsSentenceType.Simulator));
        Assert.That(_published, Is.Empty);
        _gps.UpdateGpsData(Fix(GpsSentenceType.TcpNmea));
        Assert.That(_published, Has.Count.EqualTo(1));
        Assert.That(_gps.IsGpsLive, Is.True);
        _gps.InvalidateTcpInput();
        _clock.AdvanceSeconds(10);
        _gps.UpdateGpsData(Fix(GpsSentenceType.DeviceLocation));
        _gps.UpdateGpsData(Fix(GpsSentenceType.Paogi));
        _gps.MarkGpsReceived(); // a late previous pipeline result cannot extend freshness
        Assert.That(_gps.IsGpsDataOk(), Is.False);
        Assert.That(_gps.IsTcpInputSelected, Is.True);
        Assert.That(_published, Has.Count.EqualTo(1));
        _gps.SelectTcpInput(false);
        _gps.UpdateGpsData(Fix(GpsSentenceType.Paogi));
        _gps.UpdateGpsData(Fix(GpsSentenceType.TcpNmea)); // late socket callback
        Assert.That(_gps.CurrentData.SentenceType, Is.EqualTo(GpsSentenceType.Paogi));
        Assert.That(_published, Has.Count.EqualTo(2));
    }

    [Test]
    public void ExternalLocation_StopsSimulatorIncludingItsLastStationaryFrame()
    {
        _gps.UpdateGpsData(Fix(GpsSentenceType.DeviceLocation));
        Assert.That(_gps.IsGpsLive, Is.True);
        _gps.UpdateGpsData(Fix(GpsSentenceType.Simulator));
        Assert.That(_published, Has.Count.EqualTo(1));
        Assert.That(_gps.CurrentData.SentenceType, Is.EqualTo(GpsSentenceType.DeviceLocation));
    }

    [Test]
    public void LiveNmea_TakesPriorityOverExternalLocation()
    {
        _gps.MarkRealGpsParsed();
        _gps.UpdateGpsData(Fix(GpsSentenceType.Paogi));
        _gps.UpdateGpsData(Fix(GpsSentenceType.DeviceLocation));
        Assert.That(_published, Has.Count.EqualTo(1));
        Assert.That(_gps.CurrentData.SentenceType, Is.EqualTo(GpsSentenceType.Paogi));
        _clock.AdvanceSeconds(2.1);
        _gps.UpdateGpsData(Fix(GpsSentenceType.DeviceLocation));
        Assert.That(_gps.CurrentData.SentenceType, Is.EqualTo(GpsSentenceType.DeviceLocation));
    }

    [Test]
    public void OneHertzLocations_RemainConnectedButSilenceExpires()
    {
        _gps.UpdateGpsData(Fix(GpsSentenceType.DeviceLocation));
        _clock.AdvanceMs(1000);
        Assert.That(_gps.IsGpsDataOk(), Is.True);
        _clock.AdvanceMs(501);
        Assert.That(_gps.IsGpsDataOk(), Is.False);
        Assert.That(_gps.IsConnected, Is.False);
        _clock.AdvanceMs(500);
        Assert.That(_gps.IsGpsLive, Is.False);
        _gps.UpdateGpsData(Fix(GpsSentenceType.Simulator));
        Assert.That(_gps.CurrentData.SentenceType, Is.EqualTo(GpsSentenceType.Simulator));
    }

    [Test]
    public void Nmea_RetainsItsOriginalTimeout()
    {
        _gps.UpdateGpsData(Fix(GpsSentenceType.Panda));
        _clock.AdvanceMs(301);
        Assert.That(_gps.IsGpsDataOk(), Is.False);
    }
}
