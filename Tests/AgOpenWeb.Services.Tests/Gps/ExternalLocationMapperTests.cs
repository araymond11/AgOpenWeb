using AgOpenWeb.Models;
using AgOpenWeb.Services.Gps;

namespace AgOpenWeb.Services.Tests.Gps;

[TestFixture]
public class ExternalLocationMapperTests
{
    private static GpsData? Fix(bool mock = true, double lat = 46.8, double lon = -71.2,
        double? accuracy = 0.02, double ageSeconds = 0.1) =>
        ExternalLocationMapper.Map(lat, lon, 102, 2.5, 270, accuracy, mock,
            TimeSpan.FromSeconds(ageSeconds), new DateTime(2026, 10, 8, 12, 0, 0, DateTimeKind.Utc));

    [Test]
    public void ExternalFix_PreservesPositionUnitsAndAccuracyWithoutClaimingRtk()
    {
        var fix = Fix()!;
        Assert.Multiple(() =>
        {
            Assert.That(fix.CurrentPosition.Latitude, Is.EqualTo(46.8));
            Assert.That(fix.CurrentPosition.Longitude, Is.EqualTo(-71.2));
            Assert.That(fix.CurrentPosition.Altitude, Is.EqualTo(102));
            Assert.That(fix.CurrentPosition.Speed, Is.EqualTo(2.5));
            Assert.That(fix.CurrentPosition.Heading, Is.EqualTo(270));
            Assert.That(fix.HorizontalAccuracyMeters, Is.EqualTo(0.02));
            Assert.That(fix.FixQuality, Is.EqualTo(1));
            Assert.That(fix.SatellitesInUse, Is.Zero);
            Assert.That(fix.HasDualHeading, Is.False);
            Assert.That(fix.ImuValid, Is.False);
            Assert.That(fix.IsValid, Is.True);
            Assert.That(fix.SentenceType, Is.EqualTo(GpsSentenceType.DeviceLocation));
        });
    }

    [Test]
    public void InternalTabletGps_IsIgnored() => Assert.That(Fix(mock: false), Is.Null);

    [TestCase(-0.1)]
    [TestCase(2.01)]
    public void CachedOrFutureFix_IsIgnored(double age) => Assert.That(Fix(ageSeconds: age), Is.Null);

    [TestCase(double.NaN, 0)]
    [TestCase(91, 0)]
    [TestCase(0, 181)]
    [TestCase(0, double.PositiveInfinity)]
    public void InvalidCoordinates_AreIgnored(double lat, double lon) => Assert.That(Fix(lat: lat, lon: lon), Is.Null);

    [TestCase(null)]
    [TestCase(0.0)]
    [TestCase(-1.0)]
    [TestCase(double.NaN)]
    public void MissingOrInvalidAccuracy_IsIgnored(double? accuracy) => Assert.That(Fix(accuracy: accuracy), Is.Null);

    [Test]
    public void MissingOptionalFields_DoNotInventAltitudeOrMovement()
    {
        var fix = ExternalLocationMapper.Map(0, 0, null, null, null, 1, true,
            TimeSpan.Zero, DateTime.UtcNow)!;
        Assert.Multiple(() =>
        {
            Assert.That(fix.CurrentPosition.Altitude, Is.NaN);
            Assert.That(fix.CurrentPosition.Speed, Is.Zero);
            Assert.That(fix.CurrentPosition.Heading, Is.Zero);
            Assert.That(fix.IsValid, Is.True); // Equator/prime meridian are valid coordinates.
        });
    }
}
