using System.IO.Compression;
using System.Globalization;
using AgOpenWeb.Services.Storage;

namespace AgOpenWeb.Services.Tests;

[TestFixture]
public sealed class OperatorDataArchiveTests
{
    private string _root = null!;
    private string _source = null!;
    private string _target = null!;

    [SetUp]
    public void SetUp()
    {
        _root = Path.Combine(Path.GetTempPath(), $"AgOpenWeb_Archive_{Guid.NewGuid():N}");
        _source = Path.Combine(_root, "source", "AgOpenWeb");
        _target = Path.Combine(_root, "target", "AgOpenWeb");
        Directory.CreateDirectory(_source);
        Directory.CreateDirectory(_target);
    }

    [TearDown]
    public void TearDown()
    {
        try { Directory.Delete(_root, true); } catch { }
    }

    [Test]
    public void CreateAndRestore_RoundTripsAllOperatorData_AndReplacesOldData()
    {
        Write(_source, "appsettings.json", "{\"units\":\"metric\"}");
        Write(_source, "appstate.json", "{\"lastField\":\"North\"}");
        Write(_source, "Fields/North/field.json", "{\"name\":\"North\"}");
        Write(_source, "Fields/North/coverage.bin", "coverage");
        Write(_source, "Vehicles/7400.json", "{\"wheelbase\":2.6}");
        Write(_source, "Tools/Vibro.json", "{\"width\":6.0}");
        Write(_source, "NtripProfiles/DUBM.json", "{\"mountpoint\":\"DUBM\"}");

        Write(_target, "Fields/Old/field.json", "{\"name\":\"Old\"}");
        Write(_target, "Vehicles/Old.json", "{\"wheelbase\":1}");
        Write(_target, "unrelated.txt", "keep me");

        using var zip = new MemoryStream();
        var created = OperatorDataArchive.Create(zip, _source, DateTimeOffset.Parse("2026-10-12T12:00:00Z", CultureInfo.InvariantCulture));
        zip.Position = 0;
        var restored = OperatorDataArchive.Restore(zip, _target, DateTimeOffset.Parse("2026-10-12T13:00:00Z", CultureInfo.InvariantCulture));

        Assert.Multiple(() =>
        {
            Assert.That(created.FileCount, Is.EqualTo(7));
            Assert.That(restored.FileCount, Is.EqualTo(7));
            Assert.That(File.ReadAllText(Path.Combine(_target, "Fields/North/field.json")), Does.Contain("North"));
            Assert.That(File.Exists(Path.Combine(_target, "Fields/Old/field.json")), Is.False);
            Assert.That(File.Exists(Path.Combine(_target, "Vehicles/7400.json")), Is.True);
            Assert.That(File.Exists(Path.Combine(_target, "Tools/Vibro.json")), Is.True);
            Assert.That(File.Exists(Path.Combine(_target, "NtripProfiles/DUBM.json")), Is.True);
            Assert.That(File.ReadAllText(Path.Combine(_target, "unrelated.txt")), Is.EqualTo("keep me"));
            Assert.That(File.Exists(restored.SafetyBackupPath), Is.True);
        });
    }

    [Test]
    public void Restore_RejectsPathTraversal_WithoutTouchingCurrentData()
    {
        Write(_target, "Fields/Current/field.json", "{\"name\":\"Current\"}");
        using var zip = MakeArchive(("AgOpenWebBackup/manifest.json", Manifest),
            ("AgOpenWebBackup/data/Fields/../../outside.txt", "owned"));

        Assert.Throws<InvalidDataException>(() => OperatorDataArchive.Restore(zip, _target));
        Assert.That(File.Exists(Path.Combine(_target, "Fields/Current/field.json")), Is.True);
        Assert.That(File.Exists(Path.Combine(_root, "outside.txt")), Is.False);
    }

    [Test]
    public void Restore_RejectsInvalidJson_BeforeTouchingCurrentData()
    {
        Write(_target, "Vehicles/Current.json", "{\"wheelbase\":2.5}");
        using var zip = MakeArchive(("AgOpenWebBackup/manifest.json", Manifest),
            ("AgOpenWebBackup/data/Vehicles/Broken.json", "{broken"));

        Assert.Throws<InvalidDataException>(() => OperatorDataArchive.Restore(zip, _target));
        Assert.That(File.Exists(Path.Combine(_target, "Vehicles/Current.json")), Is.True);
    }

    [Test]
    public void Restore_RejectsArchiveWithoutAgOpenWebManifest()
    {
        using var zip = MakeArchive(("AgOpenWebBackup/data/Fields/Test/field.json", "{}"));
        var ex = Assert.Throws<InvalidDataException>(() => OperatorDataArchive.Restore(zip, _target));
        Assert.That(ex!.Message, Does.Contain("manifest"));
    }

    private const string Manifest = """
        {
          "Format": "AgOpenWeb operator data",
          "SchemaVersion": 1,
          "CreatedUtc": "2026-10-12T12:00:00+00:00",
          "Directories": ["Fields", "Vehicles", "Tools", "NtripProfiles"],
          "Files": ["appsettings.json", "appstate.json"]
        }
        """;

    private static MemoryStream MakeArchive(params (string Name, string Contents)[] files)
    {
        var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, contents) in files)
            {
                var entry = archive.CreateEntry(name);
                using var writer = new StreamWriter(entry.Open());
                writer.Write(contents);
            }
        }
        stream.Position = 0;
        return stream;
    }

    private static void Write(string root, string relative, string contents)
    {
        var path = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, contents);
    }
}
