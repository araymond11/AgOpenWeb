using System.Globalization;
using System.Text;
using AgOpenWeb.Models;
using AgOpenWeb.Services.Gps;

namespace AgOpenWeb.Services.Tests.Gps;

[TestFixture]
public class NmeaEpochReaderTests
{
    private static readonly DateTime Now = new(2026, 10, 8, 12, 0, 0, 100, DateTimeKind.Utc);

    internal static byte[] Sentence(string body)
    {
        byte checksum = 0;
        foreach (char c in body) checksum ^= (byte)c;
        return Encoding.ASCII.GetBytes("$" + body + "*" + checksum.ToString("X2", CultureInfo.InvariantCulture) + "\r\n");
    }

    internal static byte[] Gga(string time = "120000.000", int quality = 4, string age = "0.8",
        string latitude = "4648.123456789", string hemisphere = "N", string talker = "GN") =>
        Sentence(FormattableString.Invariant($"{talker}GGA,{time},{latitude},{hemisphere},07112.987654321,W,{quality},18,0.60,102.1234,M,-30.0,M,{age},0001"));

    internal static byte[] Rmc(string time = "120000.000", string date = "081026", string status = "A",
        string mode = "R", string talker = "GN") =>
        Sentence($"{talker}RMC,{time},{status},4648.123456789,N,07112.987654321,W,5.0,270.0,{date},,,{mode}");

    [TestCase(false)]
    [TestCase(true)]
    public void FragmentedHighPrecisionEpoch_EitherOrder_PreservesReceiverValues(bool rmcFirst)
    {
        var reader = new NmeaEpochReader();
        byte[] data = (rmcFirst ? Rmc().Concat(Gga()) : Gga().Concat(Rmc())).ToArray();
        var fixes = new List<GpsData>();
        // Every possible TCP sentence/header split is exercised by single-byte chunks.
        foreach (byte b in data) fixes.AddRange(reader.Feed(new[] { b }, Now));
        Assert.That(fixes, Has.Count.EqualTo(1));
        var fix = fixes[0];
        Assert.Multiple(() =>
        {
            Assert.That(fix.CurrentPosition.Latitude, Is.EqualTo(46 + 48.123456789 / 60).Within(1e-12));
            Assert.That(fix.CurrentPosition.Longitude, Is.EqualTo(-(71 + 12.987654321 / 60)).Within(1e-12));
            Assert.That(fix.CurrentPosition.Altitude, Is.EqualTo(102.1234));
            Assert.That(fix.CurrentPosition.Speed, Is.EqualTo(5 * 1852.0 / 3600).Within(1e-12));
            Assert.That(fix.CurrentPosition.Heading, Is.EqualTo(270));
            Assert.That(fix.FixQuality, Is.EqualTo(4));
            Assert.That(fix.SatellitesInUse, Is.EqualTo(18));
            Assert.That(fix.Hdop, Is.EqualTo(0.6));
            Assert.That(fix.DifferentialAge, Is.EqualTo(0.8));
            Assert.That(fix.HasDualHeading || fix.ImuValid, Is.False);
            Assert.That(fix.Timestamp, Is.EqualTo(Now.AddMilliseconds(-100)));
            Assert.That(fix.SentenceType, Is.EqualTo(GpsSentenceType.TcpNmea));
        });
    }

    [TestCase(1, "A")]
    [TestCase(2, "D")]
    [TestCase(4, "R")]
    [TestCase(5, "F")]
    [TestCase(4, "D")]
    [TestCase(5, "D")]
    public void RealFixQuality_IsNotReplacedByAFabricatedRtkFlag(int quality, string mode)
    {
        var reader = new NmeaEpochReader();
        var fixes = reader.Feed(Gga(quality: quality).Concat(Rmc(mode: mode)).ToArray(), Now);
        Assert.That(fixes.Single().FixQuality, Is.EqualTo(quality));
    }

    [TestCase("V", "R", 4)]
    [TestCase("A", "E", 4)]
    [TestCase("A", "S", 4)]
    [TestCase("A", "R", 6)]
    [TestCase("A", "F", 4)]
    [TestCase("A", "R", 5)]
    public void VoidEstimatedAndSimulatorReports_InvalidateFix(string status, string mode, int quality)
    {
        var reader = new NmeaEpochReader();
        var fixes = reader.Feed(Gga(quality: quality).Concat(Rmc(status: status, mode: mode)).ToArray(), Now);
        Assert.That(fixes.Single().IsValid, Is.False);
        Assert.That(fixes.Single().FixQuality, Is.Zero);
    }

    [Test]
    public void NoFix_WithEmptyPositionFields_IsAnInvalidationNotAnOriginPosition()
    {
        var reader = new NmeaEpochReader();
        var noFix = Sentence("GNGGA,120000.000,,,,,0,00,,,,,,,");
        var fixes = reader.Feed(noFix.Concat(Rmc(status: "V")).ToArray(), Now);
        Assert.That(fixes.Single().IsValid, Is.False);
    }

    [Test]
    public void DifferentEpochs_DoNotMixOldMotionAndNewPosition()
    {
        var reader = new NmeaEpochReader();
        Assert.That(reader.Feed(Gga().Concat(Rmc(time: "120000.100")).ToArray(), Now), Is.Empty);
        Assert.That(reader.Feed(Gga(time: "120000.100"), Now), Has.Count.EqualTo(1));
        // The older epoch completing late cannot move the vehicle backwards in time.
        Assert.That(reader.Feed(Rmc(), Now), Is.Empty);
    }

    [Test]
    public void DuplicateEpoch_IsPublishedOnlyOnce()
    {
        var reader = new NmeaEpochReader();
        byte[] pair = Gga().Concat(Rmc()).ToArray();
        Assert.That(reader.Feed(pair.Concat(pair).ToArray(), Now), Has.Count.EqualTo(1));
    }

    [TestCase(-2000)]
    [TestCase(1000)]
    public void ReceiverTime_RejectsStaleOrFutureData(int offsetMillis)
    {
        var reader = new NmeaEpochReader();
        DateTime epoch = Now.AddMilliseconds(offsetMillis);
        string time = epoch.ToString("HHmmss.fff", CultureInfo.InvariantCulture);
        Assert.That(reader.Feed(Gga(time).Concat(Rmc(time)).ToArray(), Now), Is.Empty);
    }

    [Test]
    public void Midnight_UsesRmcDateInsteadOfHostDayGuess()
    {
        var reader = new NmeaEpochReader();
        var now = new DateTime(2026, 10, 9, 0, 0, 0, 100, DateTimeKind.Utc);
        Assert.That(reader.Feed(Gga("235959.900").Concat(Rmc("235959.900")).ToArray(), now), Has.Count.EqualTo(1));
        Assert.That(reader.Feed(Gga("000000.000").Concat(Rmc("000000.000", "091026")).ToArray(), now), Has.Count.EqualTo(1));
    }

    [Test]
    public void BadChecksumAndOversizedLine_DoNotContaminateNextEpoch()
    {
        var reader = new NmeaEpochReader();
        byte[] corrupt = Gga();
        corrupt[10] ^= 1;
        Assert.That(reader.Feed(corrupt.Concat(Rmc()).ToArray(), Now), Is.Empty);
        Assert.That(reader.Feed(Encoding.ASCII.GetBytes("$" + new string('X', 10000) + "\r\n"), Now), Is.Empty);
        Assert.That(reader.Feed(Gga(), Now), Has.Count.EqualTo(1));
        Assert.That(reader.Rejected, Is.GreaterThanOrEqualTo(2));
    }

    [TestCase("4660.000", "N")]
    [TestCase("9000.001", "N")]
    [TestCase("NaN", "N")]
    [TestCase("4648.123", "X")]
    public void InvalidCoordinates_AreRejected(string coordinate, string hemisphere)
    {
        var reader = new NmeaEpochReader();
        Assert.That(reader.Feed(Gga(latitude: coordinate, hemisphere: hemisphere).Concat(Rmc()).ToArray(), Now), Is.Empty);
    }

    [Test]
    public void MissingCorrectionAge_RemainsUnknown()
    {
        var reader = new NmeaEpochReader();
        Assert.That(reader.Feed(Gga(age: "").Concat(Rmc()).ToArray(), Now).Single().DifferentialAge, Is.NaN);
    }

    [Test]
    public void BinaryPayloadContainingValidNmea_IsNeverPublished()
    {
        var reader = new NmeaEpochReader();
        byte[] embedded = Gga().Concat(Rmc()).ToArray();
        byte[] ubx = new byte[] { 0xB5, 0x62, 1, 7, (byte)embedded.Length, (byte)(embedded.Length >> 8) }
            .Concat(embedded).Concat(new byte[] { 0, 0 }).ToArray();
        foreach (byte b in ubx) Assert.That(reader.Feed(new[] { b }, Now), Is.Empty);
        Assert.That(reader.Feed(embedded, Now), Has.Count.EqualTo(1));
    }

    [Test]
    public void MalformedDatesAndNumbers_DoNotThrow()
    {
        var reader = new NmeaEpochReader();
        foreach (string date in new[] { "311126", "000026", "999999", "NaN", "0810269999" })
            Assert.That(reader.Feed(Gga().Concat(Rmc(date: date)).ToArray(), Now), Is.Empty);
        Assert.That(reader.Feed(Gga().Concat(Rmc()).ToArray(), Now), Has.Count.EqualTo(1));
    }
}
