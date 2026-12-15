#nullable enable
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using BazaarPlusPlus.Storage.Export;
using BazaarPlusPlus.Storage.Paths;
using Microsoft.Data.Sqlite;
using Xunit;

public sealed class SampleExportServiceTests
{
    private static readonly DateTimeOffset FixedNow = new(2026, 12, 15, 5, 6, 7, TimeSpan.Zero);

    [Fact]
    public void Export_creates_consistent_snapshot_zip_without_excluded_directories()
    {
        var root = NewRoot();
        try
        {
            var dataRoot = Path.Combine(root, PathConstants.DataRootDirectoryName);
            Directory.CreateDirectory(dataRoot);
            CreateDatabase(PathConstants.RunLogDatabase(dataRoot));

            var bundleDirectory = PathConstants.BundleOutbox(dataRoot);
            Directory.CreateDirectory(bundleDirectory);
            File.WriteAllBytes(Path.Combine(bundleDirectory, "run-1.bundle"), [1, 2, 3, 4]);
            File.WriteAllText(Path.Combine(bundleDirectory, "ignored.txt"), "not a bundle");

            WriteExcludedFile(PathConstants.Screenshots(dataRoot), "shot.png");
            WriteExcludedFile(PathConstants.CombatReplays(dataRoot), "replay.bin");
            WriteExcludedFile(PathConstants.CombatReplayVideos(dataRoot), "video.mp4");
            WriteExcludedFile(PathConstants.FavoriteBattles(dataRoot), "favorite.bin");

            var service = new SampleExportService(dataRoot, () => FixedNow);
            Assert.True(service.CanExport);

            var result = service.Export();

            Assert.Equal(
                Path.Combine(PathConstants.Exports(dataRoot), "bpp-export-20261215-050607.zip"),
                result.ExportPath
            );
            Assert.True(File.Exists(result.ExportPath));
            Assert.Equal(2, result.Files.Count);

            using var archive = ZipFile.OpenRead(result.ExportPath);
            var entryNames = archive.Entries.Select(entry => entry.FullName).Order().ToArray();
            Assert.Equal(
                new[]
                {
                    "BazaarPlusPlusV6/BundleOutbox/run-1.bundle",
                    "BazaarPlusPlusV6/bazaarplusplus.db",
                    "manifest.json",
                },
                entryNames
            );

            var manifest = ReadEntryText(archive, "manifest.json");
            Assert.DoesNotContain("secret-account", manifest, StringComparison.Ordinal);
            Assert.DoesNotContain("Secret Player", manifest, StringComparison.Ordinal);

            using var manifestDocument = JsonDocument.Parse(manifest);
            var manifestRoot = manifestDocument.RootElement;
            Assert.Equal(
                "2026-12-15T05:06:07.000Z",
                manifestRoot.GetProperty("created_at").GetString()
            );
            var manifestFiles = manifestRoot.GetProperty("files").EnumerateArray().ToArray();
            Assert.Equal(2, manifestFiles.Length);
            foreach (var manifestFile in manifestFiles)
            {
                var path = manifestFile.GetProperty("path").GetString()!;
                var bytes = ReadEntryBytes(archive, path);
                Assert.Equal(bytes.LongLength, manifestFile.GetProperty("bytes").GetInt64());
                Assert.Equal(
                    Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(),
                    manifestFile.GetProperty("sha256").GetString()
                );
            }

            var snapshotPath = Path.Combine(root, "snapshot.db");
            File.WriteAllBytes(
                snapshotPath,
                ReadEntryBytes(archive, "BazaarPlusPlusV6/bazaarplusplus.db")
            );
            using var snapshot = new SqliteConnection(
                new SqliteConnectionStringBuilder
                {
                    DataSource = snapshotPath,
                    Mode = SqliteOpenMode.ReadOnly,
                }.ConnectionString
            );
            snapshot.Open();
            using var command = snapshot.CreateCommand();
            command.CommandText = "SELECT hero FROM runs WHERE run_id = 'run-1';";
            Assert.Equal("Karnok", command.ExecuteScalar());
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public void Export_uses_suffix_when_timestamped_file_already_exists()
    {
        var root = NewRoot();
        try
        {
            var dataRoot = Path.Combine(root, PathConstants.DataRootDirectoryName);
            Directory.CreateDirectory(dataRoot);
            CreateDatabase(PathConstants.RunLogDatabase(dataRoot));

            var service = new SampleExportService(dataRoot, () => FixedNow);
            var first = service.Export();
            var second = service.Export();

            Assert.EndsWith("bpp-export-20261215-050607.zip", first.ExportPath);
            Assert.EndsWith("bpp-export-20261215-050607-1.zip", second.ExportPath);
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public void Export_throws_when_database_is_missing()
    {
        var root = NewRoot();
        try
        {
            var dataRoot = Path.Combine(root, PathConstants.DataRootDirectoryName);
            Directory.CreateDirectory(dataRoot);
            var service = new SampleExportService(dataRoot, () => FixedNow);

            Assert.False(service.CanExport);
            Assert.Throws<FileNotFoundException>(() => service.Export());
            Assert.False(Directory.Exists(PathConstants.Exports(dataRoot)));
        }
        finally
        {
            Cleanup(root);
        }
    }

    private static string NewRoot() =>
        Path.Combine(Path.GetTempPath(), $"bpp-sample-export-{Guid.NewGuid():N}");

    private static void CreateDatabase(string databasePath)
    {
        using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder { DataSource = databasePath }.ConnectionString
        );
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            PRAGMA journal_mode = WAL;
            CREATE TABLE runs (
                run_id TEXT PRIMARY KEY,
                hero TEXT NOT NULL,
                player_account_id TEXT NULL,
                player_name TEXT NULL
            );
            INSERT INTO runs (run_id, hero, player_account_id, player_name)
            VALUES ('run-1', 'Karnok', 'secret-account', 'Secret Player');
            """;
        command.ExecuteNonQuery();
    }

    private static void WriteExcludedFile(string directory, string fileName)
    {
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, fileName), "excluded");
    }

    private static string ReadEntryText(ZipArchive archive, string entryName)
    {
        var entry = archive.GetEntry(entryName) ?? throw new InvalidOperationException(entryName);
        using var reader = new StreamReader(entry.Open());
        return reader.ReadToEnd();
    }

    private static byte[] ReadEntryBytes(ZipArchive archive, string entryName)
    {
        var entry = archive.GetEntry(entryName) ?? throw new InvalidOperationException(entryName);
        using var input = entry.Open();
        using var output = new MemoryStream();
        input.CopyTo(output);
        return output.ToArray();
    }

    private static void Cleanup(string root)
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(root))
            Directory.Delete(root, recursive: true);
    }
}
