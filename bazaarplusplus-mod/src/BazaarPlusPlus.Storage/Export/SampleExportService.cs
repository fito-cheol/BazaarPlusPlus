#nullable enable
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using BazaarPlusPlus.Storage.Paths;
using Microsoft.Data.Sqlite;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace BazaarPlusPlus.Storage.Export;

public sealed class SampleExportFile
{
    public SampleExportFile(string path, long bytes, string sha256)
    {
        Path = path;
        Bytes = bytes;
        Sha256 = sha256;
    }

    public string Path { get; }

    public long Bytes { get; }

    public string Sha256 { get; }
}

public sealed class SampleExportResult
{
    public SampleExportResult(string exportPath, IReadOnlyList<SampleExportFile> files)
    {
        ExportPath = exportPath;
        Files = files;
    }

    public string ExportPath { get; }

    public IReadOnlyList<SampleExportFile> Files { get; }
}

/// <summary>
/// Creates a manual, local sample snapshot for personal research. The database is copied with
/// SQLite VACUUM INTO so the snapshot is consistent even while the game has the database open.
/// Only the database snapshot and pending Bundle files are included; screenshots, combat
/// replays/videos, and favorites are deliberately excluded.
/// </summary>
public sealed class SampleExportService
{
    private readonly string _dataRoot;
    private readonly Func<DateTimeOffset> _utcNow;

    public SampleExportService(string dataRoot, Func<DateTimeOffset>? utcNow = null)
    {
        if (string.IsNullOrWhiteSpace(dataRoot))
            throw new ArgumentException("Data root is required.", nameof(dataRoot));

        _dataRoot = dataRoot;
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
    }

    public bool CanExport => File.Exists(PathConstants.RunLogDatabase(_dataRoot));

    public SampleExportResult Export()
    {
        var databasePath = PathConstants.RunLogDatabase(_dataRoot);
        if (!File.Exists(databasePath))
            throw new FileNotFoundException("BazaarPlusPlus database was not found.", databasePath);

        var createdAt = _utcNow().ToUniversalTime();
        var exportsDirectory = PathConstants.Exports(_dataRoot);
        Directory.CreateDirectory(exportsDirectory);

        var stagingDirectory = Path.Combine(
            exportsDirectory,
            ".bpp-export-" + Guid.NewGuid().ToString("N")
        );
        var stagedDataDirectory = Path.Combine(
            stagingDirectory,
            PathConstants.DataRootDirectoryName
        );
        Directory.CreateDirectory(stagedDataDirectory);

        string? temporaryZipPath = null;
        try
        {
            var stagedDatabasePath = Path.Combine(
                stagedDataDirectory,
                PathConstants.RunLogDatabaseFileName
            );
            CreateDatabaseSnapshot(databasePath, stagedDatabasePath);

            var files = new List<SampleExportFile>
            {
                DescribeFile(
                    stagedDatabasePath,
                    PathConstants.DataRootDirectoryName + "/" + PathConstants.RunLogDatabaseFileName
                ),
            };

            var bundleOutbox = PathConstants.BundleOutbox(_dataRoot);
            if (Directory.Exists(bundleOutbox))
            {
                var bundlePaths = Directory
                    .GetFiles(bundleOutbox, "*.bundle")
                    .OrderBy(path => Path.GetFileName(path), StringComparer.Ordinal)
                    .ToArray();
                if (bundlePaths.Length > 0)
                {
                    var stagedBundleDirectory = Path.Combine(stagedDataDirectory, "BundleOutbox");
                    Directory.CreateDirectory(stagedBundleDirectory);
                    foreach (var bundlePath in bundlePaths)
                    {
                        var fileName = Path.GetFileName(bundlePath);
                        var stagedBundlePath = Path.Combine(stagedBundleDirectory, fileName);
                        File.Copy(bundlePath, stagedBundlePath, overwrite: false);
                        files.Add(
                            DescribeFile(
                                stagedBundlePath,
                                PathConstants.DataRootDirectoryName + "/BundleOutbox/" + fileName
                            )
                        );
                    }
                }
            }

            var manifestPath = Path.Combine(stagingDirectory, "manifest.json");
            File.WriteAllText(
                manifestPath,
                BuildManifest(createdAt, files),
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)
            );

            temporaryZipPath = Path.Combine(
                exportsDirectory,
                ".bpp-export-" + Guid.NewGuid().ToString("N") + ".zip"
            );
            CreateZip(stagingDirectory, temporaryZipPath);

            var exportPath = ReserveExportPath(exportsDirectory, createdAt);
            File.Move(temporaryZipPath, exportPath);
            temporaryZipPath = null;

            return new SampleExportResult(exportPath, files);
        }
        finally
        {
            if (temporaryZipPath != null && File.Exists(temporaryZipPath))
                File.Delete(temporaryZipPath);
            if (Directory.Exists(stagingDirectory))
                Directory.Delete(stagingDirectory, recursive: true);
        }
    }

    private static void CreateDatabaseSnapshot(string databasePath, string snapshotPath)
    {
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadOnly,
            Cache = SqliteCacheMode.Shared,
        }.ConnectionString;

        using var connection = new SqliteConnection(connectionString);
        connection.Open();

        using (var busyTimeout = connection.CreateCommand())
        {
            busyTimeout.CommandTimeout = 30;
            busyTimeout.CommandText = "PRAGMA busy_timeout = 30000;";
            busyTimeout.ExecuteNonQuery();
        }

        using var vacuum = connection.CreateCommand();
        vacuum.CommandTimeout = 300;
        vacuum.CommandText = "VACUUM INTO '" + snapshotPath.Replace("'", "''") + "';";
        vacuum.ExecuteNonQuery();
    }

    private static SampleExportFile DescribeFile(string path, string archivePath)
    {
        using var stream = File.OpenRead(path);
        using var sha256 = SHA256.Create();
        var hash = sha256.ComputeHash(stream);
        return new SampleExportFile(archivePath, new FileInfo(path).Length, ToLowerHex(hash));
    }

    private static string BuildManifest(
        DateTimeOffset createdAt,
        IReadOnlyList<SampleExportFile> files
    )
    {
        var manifest = new JObject
        {
            ["schema"] = 1,
            ["created_at"] = createdAt.ToString(
                "yyyy-MM-dd'T'HH:mm:ss.fff'Z'",
                CultureInfo.InvariantCulture
            ),
            ["purpose"] = "Private BazaarPlusPlus own-run sample snapshot",
            ["files"] = new JArray(
                files.Select(file => new JObject
                {
                    ["path"] = file.Path,
                    ["bytes"] = file.Bytes,
                    ["sha256"] = file.Sha256,
                })
            ),
            ["excluded"] = new JArray(
                "Screenshots",
                "CombatReplays",
                "CombatReplayVideos",
                "FavoriteBattles"
            ),
        };
        return manifest.ToString(Formatting.Indented) + "\n";
    }

    private static void CreateZip(string stagingDirectory, string zipPath)
    {
        using var stream = new FileStream(zipPath, FileMode.CreateNew, FileAccess.Write);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Create);
        var files = Directory
            .GetFiles(stagingDirectory, "*", SearchOption.AllDirectories)
            .OrderBy(path => path, StringComparer.Ordinal);
        foreach (var file in files)
        {
            var relativePath = file.Substring(stagingDirectory.Length)
                .TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                .Replace('\\', '/');
            var entry = archive.CreateEntry(relativePath, CompressionLevel.Optimal);
            using var input = File.OpenRead(file);
            using var output = entry.Open();
            input.CopyTo(output);
        }
    }

    private static string ReserveExportPath(string exportsDirectory, DateTimeOffset createdAt)
    {
        var stamp = createdAt.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        var candidate = Path.Combine(exportsDirectory, "bpp-export-" + stamp + ".zip");
        for (var suffix = 1; File.Exists(candidate); suffix++)
        {
            candidate = Path.Combine(
                exportsDirectory,
                "bpp-export-" + stamp + "-" + suffix.ToString(CultureInfo.InvariantCulture) + ".zip"
            );
        }
        return candidate;
    }

    private static string ToLowerHex(byte[] bytes)
    {
        var builder = new StringBuilder(bytes.Length * 2);
        foreach (var value in bytes)
            builder.Append(value.ToString("x2", CultureInfo.InvariantCulture));
        return builder.ToString();
    }
}
