// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
//
// Licensed under GNU GPL v3. See LICENSE.md.

using System.IO.Compression;
using System.Globalization;
using System.Text.Json;

namespace AgOpenWeb.Services.Storage;

/// <summary>
/// Creates and restores the portable operator-data archive used by the Android launcher.
/// The format deliberately contains only data that an operator expects to keep: fields,
/// vehicle/tool profiles, NTRIP profiles, application settings and persistent state.
/// </summary>
public static class OperatorDataArchive
{
    public const string FormatName = "AgOpenWeb operator data";
    public const int SchemaVersion = 1;

    private const string ArchiveRoot = "AgOpenWebBackup/";
    private const string DataPrefix = ArchiveRoot + "data/";
    private const string ManifestPath = ArchiveRoot + "manifest.json";
    private const int MaxEntries = 100_000;
    private const long MaxEntryBytes = 1L * 1024 * 1024 * 1024;
    private const long MaxTotalBytes = 4L * 1024 * 1024 * 1024;

    private static readonly string[] DataDirectories = ["Fields", "Vehicles", "Tools", "NtripProfiles"];
    private static readonly string[] DataFiles = ["appsettings.json", "appstate.json"];

    public sealed record ArchiveResult(int FileCount, long UncompressedBytes);
    public sealed record RestoreResult(int FileCount, long UncompressedBytes, string SafetyBackupPath);

    private sealed record ArchiveManifest(
        string Format,
        int SchemaVersion,
        DateTimeOffset CreatedUtc,
        string[] Directories,
        string[] Files);

    /// <summary>Create a ZIP without closing <paramref name="destination"/>.</summary>
    public static ArchiveResult Create(Stream destination, string dataRoot, DateTimeOffset? createdUtc = null)
    {
        ArgumentNullException.ThrowIfNull(destination);
        if (!destination.CanWrite) throw new ArgumentException("Destination stream is not writable.", nameof(destination));

        dataRoot = Path.GetFullPath(dataRoot ?? throw new ArgumentNullException(nameof(dataRoot)));
        int count = 0;
        long bytes = 0;

        using var archive = new ZipArchive(destination, ZipArchiveMode.Create, leaveOpen: true);
        var manifest = new ArchiveManifest(FormatName, SchemaVersion,
            createdUtc ?? DateTimeOffset.UtcNow, DataDirectories, DataFiles);
        var manifestEntry = archive.CreateEntry(ManifestPath, CompressionLevel.Optimal);
        using (var output = manifestEntry.Open())
            JsonSerializer.Serialize(output, manifest, new JsonSerializerOptions { WriteIndented = true });

        foreach (var directoryName in DataDirectories)
        {
            var directory = Path.Combine(dataRoot, directoryName);
            if (!Directory.Exists(directory)) continue;
            foreach (var file in EnumerateRegularFiles(directory).OrderBy(x => x, StringComparer.Ordinal))
            {
                var relative = Path.GetRelativePath(dataRoot, file).Replace(Path.DirectorySeparatorChar, '/');
                AddFile(archive, file, DataPrefix + relative);
                count++;
                bytes = checked(bytes + new FileInfo(file).Length);
            }
        }

        foreach (var fileName in DataFiles)
        {
            var file = Path.Combine(dataRoot, fileName);
            if (!File.Exists(file) || IsReparsePoint(file)) continue;
            AddFile(archive, file, DataPrefix + fileName);
            count++;
            bytes = checked(bytes + new FileInfo(file).Length);
        }

        return new ArchiveResult(count, bytes);
    }

    /// <summary>
    /// Validate and restore an archive without closing <paramref name="source"/>. Validation and
    /// extraction finish before live data is touched. A complete safety ZIP of the current data
    /// is written beside the data root before replacement, and a failed replacement is rolled back.
    /// </summary>
    public static RestoreResult Restore(Stream source, string dataRoot, DateTimeOffset? restoredUtc = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (!source.CanRead) throw new ArgumentException("Source stream is not readable.", nameof(source));

        dataRoot = Path.GetFullPath(dataRoot ?? throw new ArgumentNullException(nameof(dataRoot)));
        var parent = Directory.GetParent(dataRoot)?.FullName
            ?? throw new InvalidOperationException("The data directory has no parent directory.");
        var token = Guid.NewGuid().ToString("N");
        var stagingRoot = Path.Combine(parent, $".AgOpenWeb-restore-{token}");
        var rollbackRoot = Path.Combine(parent, $".AgOpenWeb-rollback-{token}");
        var stagedData = Path.Combine(stagingRoot, "data");

        try
        {
            Directory.CreateDirectory(stagedData);
            foreach (var directory in DataDirectories)
                Directory.CreateDirectory(Path.Combine(stagedData, directory));

            int fileCount;
            long totalBytes;
            using (var archive = new ZipArchive(source, ZipArchiveMode.Read, leaveOpen: true))
            {
                (fileCount, totalBytes) = ValidateAndExtract(archive, stagedData);
            }

            ValidateJsonFiles(stagedData);

            // Keep this outside dataRoot so replacing the data cannot replace its own rollback ZIP.
            var safetyDirectory = Path.Combine(parent, "AgOpenWebRestoreSafety");
            Directory.CreateDirectory(safetyDirectory);
            var stamp = (restoredUtc ?? DateTimeOffset.UtcNow).UtcDateTime.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            var safetyPath = UniquePath(safetyDirectory, $"before-restore-{stamp}.zip");
            using (var safety = new FileStream(safetyPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                Create(safety, dataRoot, restoredUtc);

            ReplaceData(stagedData, dataRoot, rollbackRoot);
            return new RestoreResult(fileCount, totalBytes, safetyPath);
        }
        finally
        {
            TryDeleteDirectory(stagingRoot);
            // ReplaceData deletes this after success. If a rare I/O fault also prevents a
            // complete rollback, leave the remaining directory in place for manual recovery.
        }
    }

    private static (int Count, long Bytes) ValidateAndExtract(ZipArchive archive, string stagedData)
    {
        if (archive.Entries.Count > MaxEntries)
            throw new InvalidDataException($"The backup contains too many entries ({archive.Entries.Count:N0}).");

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        ZipArchiveEntry? manifestEntry = null;
        long totalBytes = 0;
        int count = 0;

        foreach (var entry in archive.Entries)
        {
            var name = entry.FullName;
            ValidateEntryName(name);
            if (!names.Add(name)) throw new InvalidDataException($"Duplicate ZIP entry: {name}");
            if (IsZipSymlink(entry)) throw new InvalidDataException($"Symbolic links are not allowed: {name}");

            if (name == ManifestPath)
            {
                if (entry.Length > 64 * 1024)
                    throw new InvalidDataException("The backup manifest is unexpectedly large.");
                manifestEntry = entry;
                continue;
            }

            if (!name.StartsWith(DataPrefix, StringComparison.Ordinal))
                throw new InvalidDataException($"Unexpected ZIP entry: {name}");

            var relative = name[DataPrefix.Length..];
            if (!IsAllowedDataPath(relative))
                throw new InvalidDataException($"The backup contains an unsupported data path: {relative}");

            if (name.EndsWith("/", StringComparison.Ordinal)) continue;
            if (entry.Length > MaxEntryBytes)
                throw new InvalidDataException($"Backup entry is too large: {relative}");
            totalBytes = checked(totalBytes + entry.Length);
            if (totalBytes > MaxTotalBytes)
                throw new InvalidDataException("The expanded backup exceeds the 4 GiB safety limit.");

            var destination = SafeDestination(stagedData, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            using var input = entry.Open();
            using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            input.CopyTo(output);
            count++;
        }

        if (manifestEntry is null) throw new InvalidDataException("This is not an AgOpenWeb backup (manifest missing).");
        ArchiveManifest? manifest;
        using (var input = manifestEntry.Open())
            manifest = JsonSerializer.Deserialize<ArchiveManifest>(input);
        if (manifest is null || manifest.Format != FormatName)
            throw new InvalidDataException("This is not an AgOpenWeb operator-data backup.");
        if (manifest.SchemaVersion != SchemaVersion)
            throw new InvalidDataException($"Backup version {manifest.SchemaVersion} is not supported by this app.");
        if (!manifest.Directories.SequenceEqual(DataDirectories, StringComparer.Ordinal)
            || !manifest.Files.SequenceEqual(DataFiles, StringComparer.Ordinal))
            throw new InvalidDataException("The backup manifest has an unexpected data scope.");

        return (count, totalBytes);
    }

    private static void ReplaceData(string stagedData, string dataRoot, string rollbackRoot)
    {
        Directory.CreateDirectory(dataRoot);
        Directory.CreateDirectory(rollbackRoot);
        var installed = new List<string>();
        try
        {
            foreach (var name in DataDirectories)
            {
                var current = Path.Combine(dataRoot, name);
                if (Directory.Exists(current)) Directory.Move(current, Path.Combine(rollbackRoot, name));
            }
            foreach (var name in DataFiles)
            {
                var current = Path.Combine(dataRoot, name);
                if (File.Exists(current)) File.Move(current, Path.Combine(rollbackRoot, name));
            }

            foreach (var name in DataDirectories)
            {
                var target = Path.Combine(dataRoot, name);
                Directory.Move(Path.Combine(stagedData, name), target);
                installed.Add(target);
            }
            foreach (var name in DataFiles)
            {
                var staged = Path.Combine(stagedData, name);
                if (!File.Exists(staged)) continue;
                var target = Path.Combine(dataRoot, name);
                File.Move(staged, target);
                installed.Add(target);
            }

            TryDeleteDirectory(rollbackRoot);
        }
        catch
        {
            foreach (var path in installed.AsEnumerable().Reverse())
            {
                try { if (Directory.Exists(path)) Directory.Delete(path, true); else if (File.Exists(path)) File.Delete(path); }
                catch { }
            }
            foreach (var name in DataDirectories)
            {
                var saved = Path.Combine(rollbackRoot, name);
                if (Directory.Exists(saved) && !Directory.Exists(Path.Combine(dataRoot, name)))
                    Directory.Move(saved, Path.Combine(dataRoot, name));
            }
            foreach (var name in DataFiles)
            {
                var saved = Path.Combine(rollbackRoot, name);
                if (File.Exists(saved) && !File.Exists(Path.Combine(dataRoot, name)))
                    File.Move(saved, Path.Combine(dataRoot, name));
            }
            throw;
        }
    }

    private static void ValidateJsonFiles(string stagedData)
    {
        foreach (var file in Directory.EnumerateFiles(stagedData, "*.json", SearchOption.AllDirectories))
        {
            try
            {
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
                using var _ = JsonDocument.Parse(stream);
            }
            catch (JsonException ex)
            {
                var relative = Path.GetRelativePath(stagedData, file);
                throw new InvalidDataException($"Invalid JSON in backup: {relative}", ex);
            }
        }
    }

    private static IEnumerable<string> EnumerateRegularFiles(string root)
    {
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            var directory = pending.Pop();
            foreach (var child in Directory.EnumerateDirectories(directory))
                if (!IsReparsePoint(child)) pending.Push(child);
            foreach (var file in Directory.EnumerateFiles(directory))
                if (!IsReparsePoint(file)) yield return file;
        }
    }

    private static void AddFile(ZipArchive archive, string source, string entryName)
    {
        var entry = archive.CreateEntry(entryName, CompressionLevel.Optimal);
        var modified = File.GetLastWriteTimeUtc(source);
        // ZIP timestamps cannot represent dates before 1980.
        entry.LastWriteTime = modified.Year >= 1980 ? modified : new DateTime(1980, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        using var input = new FileStream(source, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete, 64 * 1024, FileOptions.SequentialScan);
        using var output = entry.Open();
        input.CopyTo(output);
    }

    private static bool IsAllowedDataPath(string relative)
    {
        if (string.IsNullOrEmpty(relative)) return false;
        if (DataFiles.Contains(relative, StringComparer.Ordinal)) return true;
        foreach (var directory in DataDirectories)
            if (relative.Equals(directory + "/", StringComparison.Ordinal)
                || relative.StartsWith(directory + "/", StringComparison.Ordinal)) return true;
        return false;
    }

    private static void ValidateEntryName(string name)
    {
        if (string.IsNullOrEmpty(name) || name[0] == '/' || name.Contains('\\') || name.Contains('\0'))
            throw new InvalidDataException($"Unsafe ZIP entry name: {name}");
        foreach (var part in name.Split('/', StringSplitOptions.RemoveEmptyEntries))
            if (part is "." or ".." || part.Contains(':'))
                throw new InvalidDataException($"Unsafe ZIP entry name: {name}");
    }

    private static string SafeDestination(string root, string relative)
    {
        var destination = Path.GetFullPath(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
        var prefix = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
        if (!destination.StartsWith(prefix, StringComparison.Ordinal))
            throw new InvalidDataException($"ZIP entry escapes the restore directory: {relative}");
        return destination;
    }

    private static bool IsReparsePoint(string path)
        => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;

    private static bool IsZipSymlink(ZipArchiveEntry entry)
        => ((entry.ExternalAttributes >> 16) & 0xF000) == 0xA000;

    private static string UniquePath(string directory, string fileName)
    {
        var stem = Path.GetFileNameWithoutExtension(fileName);
        var extension = Path.GetExtension(fileName);
        var path = Path.Combine(directory, fileName);
        for (int i = 2; File.Exists(path); i++) path = Path.Combine(directory, $"{stem}-{i}{extension}");
        return path;
    }

    private static void TryDeleteDirectory(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); }
        catch { }
    }
}
