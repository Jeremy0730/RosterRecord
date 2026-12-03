using System.IO.Compression;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using RosterRecord.Data;
using RosterRecord.Models;

namespace RosterRecord.Services;

public class RosterBackupService
{
    public const int CurrentFormatVersion = 1;
    public const string ManifestEntry = "manifest.json";
    public const string SettingsEntry = "settings.json";
    public const string DatabaseEntry = "database.db3";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    private readonly SettingsRepository _settingsRepository;
    private readonly EmployeeRepository _employeeRepository;
    private readonly ShiftRepository _shiftRepository;

    public RosterBackupService(
        SettingsRepository settingsRepository,
        EmployeeRepository employeeRepository,
        ShiftRepository shiftRepository)
    {
        _settingsRepository = settingsRepository;
        _employeeRepository = employeeRepository;
        _shiftRepository = shiftRepository;
    }

    public const int MaxAutoBackups = 10;
    public const string AutoBackupFolderName = "AutoBackups";
    public const string AutoBackupFilePrefix = "AutoBackup_";

    public static string AutoBackupDirectory =>
        Path.Combine(FileSystem.AppDataDirectory, AutoBackupFolderName);

    public async Task ExportAsync(Stream output, CancellationToken cancellationToken = default)
    {
        await _employeeRepository.ListAsync();

        var settings = await _settingsRepository.GetAsync();
        var manifest = new RosterBackupManifest
        {
            FormatVersion = CurrentFormatVersion,
            ExportedAt = DateTime.UtcNow.ToString("O"),
            AppVersion = AppInfo.Current.VersionString
        };

        using var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);

        await WriteJsonEntryAsync(archive, ManifestEntry, manifest, cancellationToken);
        await WriteJsonEntryAsync(archive, SettingsEntry, settings, cancellationToken);

        var dbEntry = archive.CreateEntry(DatabaseEntry, CompressionLevel.Optimal);
        await using (var entryStream = dbEntry.Open())
        await using (var dbStream = File.OpenRead(Constants.DatabaseFilePath))
        {
            await dbStream.CopyToAsync(entryStream, cancellationToken);
        }
    }

    /// <summary>
    /// Same package as manual export, written under AppData/AutoBackups.
    /// Keeps only the newest <see cref="MaxAutoBackups"/> files.
    /// </summary>
    public async Task<string> CreateAutoBackupAsync(CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(AutoBackupDirectory);
        var path = Path.Combine(AutoBackupDirectory, CreateAutoBackupFileName());

        await using (var stream = File.Create(path))
        {
            await ExportAsync(stream, cancellationToken);
        }

        PruneAutoBackups(MaxAutoBackups);
        return path;
    }

    public static string CreateAutoBackupFileName() =>
        $"{AutoBackupFilePrefix}{DateTime.Now:yyyyMMdd_HHmmss}.roster";

    public static void PruneAutoBackups(int keepNewest)
    {
        if (keepNewest < 1 || !Directory.Exists(AutoBackupDirectory))
            return;

        var files = Directory.GetFiles(AutoBackupDirectory, $"{AutoBackupFilePrefix}*.roster")
            .Select(f => new FileInfo(f))
            .OrderByDescending(f => f.LastWriteTimeUtc)
            .ThenByDescending(f => f.Name, StringComparer.Ordinal)
            .ToList();

        foreach (var stale in files.Skip(keepNewest))
        {
            try
            {
                stale.Delete();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Auto-backup prune failed ({stale.FullName}): {ex}");
            }
        }
    }

    public async Task ImportAsync(Stream input, CancellationToken cancellationToken = default)
    {
        using var archive = new ZipArchive(input, ZipArchiveMode.Read, leaveOpen: false);

        var manifest = await ReadJsonEntryAsync<RosterBackupManifest>(archive, ManifestEntry, cancellationToken)
                       ?? throw new InvalidDataException("Missing manifest.json");

        if (manifest.FormatVersion != CurrentFormatVersion)
            throw new InvalidDataException($"Unsupported backup format version: {manifest.FormatVersion}");

        var settings = await ReadJsonEntryAsync<AppSettings>(archive, SettingsEntry, cancellationToken)
                       ?? throw new InvalidDataException("Missing settings.json");

        var dbEntry = FindEntry(archive, DatabaseEntry)
                      ?? throw new InvalidDataException("Missing database.db3");

        var tempDbPath = Path.Combine(FileSystem.CacheDirectory, $"roster-import-{Guid.NewGuid():N}.db3");
        try
        {
            await using (var entryStream = dbEntry.Open())
            await using (var tempDb = File.Create(tempDbPath))
            {
                await entryStream.CopyToAsync(tempDb, cancellationToken);
            }

            SqliteConnection.ClearAllPools();

            if (File.Exists(Constants.DatabaseFilePath))
                File.Delete(Constants.DatabaseFilePath);

            File.Move(tempDbPath, Constants.DatabaseFilePath);

            _employeeRepository.ResetInitialization();
            _shiftRepository.ResetInitialization();

            await _settingsRepository.SaveAsync(settings);
        }
        finally
        {
            if (File.Exists(tempDbPath))
                File.Delete(tempDbPath);
        }
    }

    public static string CreateExportFileName() =>
        $"RosterRecord_{DateTime.Now:yyyyMMdd_HHmm}.roster";

    private static async Task WriteJsonEntryAsync<T>(
        ZipArchive archive,
        string entryName,
        T value,
        CancellationToken cancellationToken)
    {
        var entry = archive.CreateEntry(entryName, CompressionLevel.Optimal);
        await using var stream = entry.Open();
        await JsonSerializer.SerializeAsync(stream, value, JsonOptions, cancellationToken);
    }

    private static async Task<T?> ReadJsonEntryAsync<T>(
        ZipArchive archive,
        string entryName,
        CancellationToken cancellationToken)
    {
        var entry = FindEntry(archive, entryName);
        if (entry is null)
            return default;

        await using var stream = entry.Open();
        return await JsonSerializer.DeserializeAsync<T>(stream, JsonOptions, cancellationToken);
    }

    private static ZipArchiveEntry? FindEntry(ZipArchive archive, string entryName) =>
        archive.GetEntry(entryName)
        ?? archive.Entries.FirstOrDefault(e =>
            e.FullName.Equals(entryName, StringComparison.OrdinalIgnoreCase)
            || e.FullName.EndsWith('/' + entryName, StringComparison.OrdinalIgnoreCase));
}
