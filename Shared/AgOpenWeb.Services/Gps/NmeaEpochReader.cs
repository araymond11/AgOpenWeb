// AgOpenWeb — Licensed under GNU GPL v3. See LICENSE.md.
using System.Globalization;
using System.Text;
using AgOpenWeb.Models;

namespace AgOpenWeb.Services.Gps;

/// <summary>
/// Bounded stream framer and GGA/RMC epoch assembler. One instance per connection,
/// single receive-thread ownership. Never combines motion with another fix's UTC time.
/// Requires checksums; accepts high-precision NMEA sentences longer than 82 characters.
/// UBX/RTCM frames are skipped by length, not searched for embedded '$' characters.
/// </summary>
public sealed class NmeaEpochReader
{
    public const int MaxSentenceBytes = 256;
    private const int MaxPendingEpochs = 4;
    private readonly byte[] _line = new byte[MaxSentenceBytes];
    private readonly byte[] _binaryHeader = new byte[6];
    private readonly Dictionary<int, Epoch> _pending = new();
    private int _lineLength, _headerLength, _skipBytes;
    private bool _discardLine;
    private DateTime _lastPublishedUtc = DateTime.MinValue;
    public long Rejected { get; private set; }

    private sealed class Epoch(DateTime received)
    {
        public DateTime Received { get; } = received;
        public Gga? Position;
        public Rmc? Motion;
    }
    private sealed record Gga(double Latitude, double Longitude, double Altitude,
        int Quality, int Satellites, double Hdop, double DifferentialAge);
    private sealed record Rmc(DateTime Utc, bool Active, double Speed, double Course, string Mode);

    /// <summary>Returns only completed, fresh epochs, bounded by the input chunk size.</summary>
    public IReadOnlyList<GpsData> Feed(ReadOnlySpan<byte> bytes, DateTime nowUtc)
    {
        var fixes = new List<GpsData>();
        foreach (byte b in bytes)
        {
            if (_skipBytes > 0) { _skipBytes--; continue; }
            if (_headerLength > 0)
            {
                _binaryHeader[_headerLength++] = b;
                if (_binaryHeader[0] == 0xB5)
                {
                    if (_headerLength == 2 && b != 0x62) { _headerLength = 0; continue; }
                    if (_headerLength == 6)
                    {
                        _skipBytes = _binaryHeader[4] | (_binaryHeader[5] << 8);
                        _skipBytes += 2; // checksum; never allocate a payload-sized buffer
                        _headerLength = 0;
                    }
                }
                else if (_headerLength == 3)
                {
                    _skipBytes = ((_binaryHeader[1] & 3) << 8) + b + 3; // RTCM CRC
                    _headerLength = 0;
                }
                continue;
            }
            if ((b is 0xB5 or 0xD3) && _lineLength == 0)
            {
                _binaryHeader[0] = b;
                _headerLength = 1;
                _discardLine = false;
                continue;
            }
            if (b == '$') { _lineLength = 0; _discardLine = false; }
            if (b == '\n')
            {
                if (_lineLength > 0 && !_discardLine)
                {
                    var fix = ReadSentence(Encoding.ASCII.GetString(_line, 0, _lineLength), nowUtc);
                    if (fix != null) fixes.Add(fix);
                }
                _lineLength = 0;
                _discardLine = false;
                continue;
            }
            if (b == '\r') continue;
            if (_discardLine || (_lineLength == 0 && b != '$')) continue;
            if (b is < 32 or > 126 || _lineLength == MaxSentenceBytes)
            {
                Rejected++;
                _lineLength = 0;
                _discardLine = true;
                continue;
            }
            _line[_lineLength++] = b;
        }
        return fixes;
    }

    private GpsData? ReadSentence(string sentence, DateTime nowUtc)
    {
        int star = sentence.IndexOf('*');
        if (star < 7 || star != sentence.Length - 3
            || !byte.TryParse(sentence.AsSpan(star + 1), NumberStyles.HexNumber,
                CultureInfo.InvariantCulture, out byte checksum)) return Reject();
        byte actual = 0;
        for (int i = 1; i < star; i++) actual ^= (byte)sentence[i];
        if (actual != checksum) return Reject();
        string[] f = sentence[1..star].Split(',');
        if (f[0].Length != 5 || f[0][0] != 'G'
            || f[0][1] is not ('P' or 'N' or 'L' or 'A' or 'B')) return null;
        string kind = f[0][2..];
        if (kind is not ("GGA" or "RMC")) return null;
        if (f.Length < 2 || !TryTime(f[1], out int millis)) return Reject();

        // Expire half-epochs as well as completed fixes, including across midnight.
        foreach (int key in _pending.Where(p => nowUtc - p.Value.Received > TimeSpan.FromSeconds(1)
                     || nowUtc < p.Value.Received).Select(p => p.Key).ToArray()) _pending.Remove(key);
        if (!_pending.TryGetValue(millis, out var epoch))
        {
            if (_pending.Count >= MaxPendingEpochs)
                _pending.Remove(_pending.MinBy(p => p.Value.Received).Key);
            _pending[millis] = epoch = new Epoch(nowUtc);
        }
        if (kind == "GGA")
        {
            if (!TryGga(f, out var gga)) return Reject();
            epoch.Position = gga;
        }
        else
        {
            if (!TryRmc(f, millis, out var rmc)) return Reject();
            epoch.Motion = rmc;
        }
        if (epoch.Position is not { } pos || epoch.Motion is not { } motion) return null;
        _pending.Remove(millis);
        var age = nowUtc - motion.Utc;
        if (motion.Utc <= _lastPublishedUtc || age > TimeSpan.FromSeconds(1)
            || age < TimeSpan.FromMilliseconds(-250)) return Reject();
        _lastPublishedUtc = motion.Utc;

        // NMEA quality numbers are categories, not an ordered accuracy scale.
        // Older NMEA versions report RTK as D; only the explicit R/F indicators
        // can contradict GGA's RTK category. Invalidate immediately in that case.
        bool consistent = (motion.Mode != "R" || pos.Quality == 4)
            && (motion.Mode != "F" || pos.Quality == 5);
        bool valid = motion.Active && consistent && (pos.Quality is 1 or 2 or 4 or 5) && pos.Satellites >= 4;
        return new GpsData
        {
            CurrentPosition = new Position
            {
                Latitude = pos.Latitude, Longitude = pos.Longitude, Altitude = pos.Altitude,
                Speed = valid ? motion.Speed : 0, Heading = motion.Course,
            },
            FixQuality = valid ? pos.Quality : 0,
            SatellitesInUse = pos.Satellites, Hdop = pos.Hdop,
            DifferentialAge = pos.DifferentialAge, IsValid = valid,
            SentenceType = GpsSentenceType.TcpNmea, Timestamp = motion.Utc,
            // RMC course is direction of travel, not a dual-antenna or IMU heading.
        };
    }

    private GpsData? Reject() { Rejected++; return null; }

    private static bool TryGga(string[] f, out Gga? gga)
    {
        gga = null;
        if (f.Length < 15 || !Integer(f[6], 0, 8, out int quality)
            || !Integer(f[7], 0, 99, out int satellites)) return false;
        // A no-fix report is allowed to omit coordinates. It is used only to invalidate
        // the source, never passed to the position pipeline by LocalGnssTcpService.
        if (quality == 0)
        {
            gga = new Gga(0, 0, double.NaN, 0, satellites, double.NaN, double.NaN);
            return true;
        }
        if (!Coordinate(f[2], f[3], true, out double lat)
            || !Coordinate(f[4], f[5], false, out double lon)
            || !Number(f[8], 0, 99.99, out double hdop)
            || !Number(f[9], -12000, 100000, out double altitude) || f[10] != "M") return false;
        double diffAge = double.NaN; // Unknown must not be reported as fresh corrections.
        if (f[13].Length > 0 && !Number(f[13], 0, 9999, out diffAge)) return false;
        gga = new Gga(lat, lon, altitude, quality, satellites, hdop, diffAge);
        return true;
    }

    private static bool TryRmc(string[] f, int millis, out Rmc? rmc)
    {
        rmc = null;
        if (f.Length < 10 || f[2] is not ("A" or "V") || f[9].Length != 6
            || !Digits(f[9]) || !Integer(f[9][..2], 1, 31, out int day)
            || !Integer(f[9][2..4], 1, 12, out int month)
            || !Integer(f[9][4..6], 0, 99, out int year)) return false;
        year += 2000; // Supported receiver dates: 2000–2099; never a culture-dependent pivot.
        if (day > DateTime.DaysInMonth(year, month)) return false;
        bool active = f[2] == "A";
        string mode = f.Length > 12 ? f[12] : "";
        // Reject estimated/manual/simulator fixes even when their status letter is A.
        if (mode.Length > 0 && mode is not ("A" or "D" or "F" or "R")) active = false;
        double knots = 0, course = 0;
        if (active && (!Number(f[7], 0, 200, out knots)
            || (f[8].Length == 0 ? knots > 0.1 : !Number(f[8], 0, 360, out course)))) return false;
        rmc = new Rmc(new DateTime(year, month, day, 0, 0, 0, DateTimeKind.Utc).AddMilliseconds(millis),
            active, knots * (1852.0 / 3600.0), course == 360 ? 0 : course, mode);
        return true;
    }

    private static bool TryTime(string s, out int millis)
    {
        millis = 0;
        if (s.Length < 6 || !Digits(s[..6])
            || !Integer(s[..2], 0, 23, out int hour)
            || !Integer(s[2..4], 0, 59, out int minute)
            || !Integer(s[4..6], 0, 59, out int second)) return false;
        int fraction = 0;
        if (s.Length > 6)
        {
            // F9P NMEA UTC uses up to millisecond resolution. Do not silently collapse
            // distinct higher-resolution epochs by rounding/truncating their timestamp.
            if (s[6] != '.' || s.Length is < 8 or > 10 || !Digits(s[7..])) return false;
            fraction = int.Parse(s[7..], CultureInfo.InvariantCulture);
            for (int i = s.Length; i < 10; i++) fraction *= 10;
        }
        millis = ((hour * 60 + minute) * 60 + second) * 1000 + fraction;
        return true;
    }

    private static bool Coordinate(string s, string hemisphere, bool latitude, out double degrees)
    {
        degrees = 0;
        int digits = latitude ? 2 : 3;
        if (s.Length < digits + 2 || !Digits(s[..(digits + 2)])
            || (s.Length > digits + 2 && (s[digits + 2] != '.' || !Digits(s[(digits + 3)..])))
            || !Integer(s[..digits], 0, latitude ? 90 : 180, out int whole)
            || !Number(s[digits..], 0, 60, out double minutes) || minutes >= 60
            || (whole == (latitude ? 90 : 180) && minutes != 0)) return false;
        if (latitude ? hemisphere is not ("N" or "S") : hemisphere is not ("E" or "W")) return false;
        degrees = whole + minutes / 60;
        if (hemisphere is "S" or "W") degrees = -degrees;
        return true;
    }

    private static bool Digits(string s) => s.Length > 0 && s.All(c => c is >= '0' and <= '9');
    private static bool Integer(string s, int min, int max, out int value) =>
        int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out value) && value >= min && value <= max;
    private static bool Number(string s, double min, double max, out double value) =>
        double.TryParse(s, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign,
            CultureInfo.InvariantCulture, out value) && double.IsFinite(value) && value >= min && value <= max;
}
