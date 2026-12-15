#nullable enable
using BazaarPlusPlus.Core.Config;
using BazaarPlusPlus.Game.Settings;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Logging;
using BazaarPlusPlus.Localization;
using BazaarPlusPlus.Storage.Export;

namespace BazaarPlusPlus.Game.SampleExport;

/// <summary>
/// Manual sample export action for the settings dock. Export runs in the background so the
/// settings UI does not block while SQLite snapshots and zips the local history database.
/// </summary>
public sealed class SampleExportSettingsDockEntry : ISettingsDockEntry
{
    private static readonly LocalizedTextSet ReadyLabel = new(
        "Export sample ZIP",
        "导出样本 ZIP",
        "Beispiel-ZIP exportieren",
        "Exportar ZIP de amostra",
        "샘플 ZIP 내보내기",
        "Esporta ZIP campione"
    );
    private static readonly LocalizedTextSet ExportingLabel = new(
        "Exporting sample ZIP...",
        "正在导出样本 ZIP...",
        "Beispiel-ZIP wird exportiert...",
        "Exportando ZIP de amostra...",
        "샘플 ZIP 내보내는 중...",
        "Esportazione ZIP campione..."
    );
    private static readonly LocalizedTextSet FailedLabel = new(
        "Sample export failed",
        "样本导出失败",
        "Beispiel-Export fehlgeschlagen",
        "Falha ao exportar amostra",
        "샘플 내보내기 실패",
        "Esportazione campione non riuscita"
    );

    private readonly Func<bool> _canExport;
    private readonly Func<SampleExportResult> _export;
    private readonly object _gate = new();
    private bool _exporting;
    private string? _lastExportFileName;
    private bool _failed;

    public SampleExportSettingsDockEntry(string dataRoot)
        : this(CreateService(dataRoot)) { }

    internal SampleExportSettingsDockEntry(Func<bool> canExport, Func<SampleExportResult> export)
    {
        _canExport = canExport ?? throw new ArgumentNullException(nameof(canExport));
        _export = export ?? throw new ArgumentNullException(nameof(export));
    }

    private SampleExportSettingsDockEntry(SampleExportService service)
        : this(() => service.CanExport, service.Export) { }

    public int Order => BppSettingsDockOrder.SampleExport;

    public BppSettingsDockDefinition Build(BppSettings config) =>
        new("SampleExport", ResolveLabel, IsActionable, StartExport, collapseAfterActivate: false);

    private bool IsActionable()
    {
        lock (_gate)
        {
            if (_exporting)
                return false;
        }
        return _canExport();
    }

    private string ResolveLabel(string languageCode)
    {
        lock (_gate)
        {
            if (_exporting)
                return ExportingLabel.Resolve(languageCode, L.CurrentMode);
            if (_failed)
                return FailedLabel.Resolve(languageCode, L.CurrentMode);
            if (_lastExportFileName != null)
                return ReadyLabel.Resolve(languageCode, L.CurrentMode)
                    + " ("
                    + _lastExportFileName
                    + ")";
        }
        return ReadyLabel.Resolve(languageCode, L.CurrentMode);
    }

    private void StartExport()
    {
        lock (_gate)
        {
            if (_exporting)
                return;
            _exporting = true;
            _failed = false;
        }

        Task.Run(() =>
        {
            try
            {
                var result = _export();
                lock (_gate)
                {
                    _lastExportFileName = Path.GetFileName(result.ExportPath);
                    _failed = false;
                }
                BppLog.InfoEvent(
                    new BppLogEvent(
                        BppLogFeatureScope.Settings,
                        "settings.sample_export.succeeded"
                    ),
                    ("export_file", _lastExportFileName),
                    ("file_count", result.Files.Count),
                    ("bytes", result.Files.Sum(file => file.Bytes))
                );
            }
            catch (Exception exception)
            {
                lock (_gate)
                    _failed = true;
                BppLog.ErrorEvent(
                    new BppLogEvent(BppLogFeatureScope.Settings, "settings.sample_export.failed"),
                    exception,
                    ("reason_code", exception.GetType().Name)
                );
            }
            finally
            {
                lock (_gate)
                    _exporting = false;
            }
        });
    }

    private static SampleExportService CreateService(string dataRoot)
    {
        if (string.IsNullOrWhiteSpace(dataRoot))
            throw new ArgumentException("Data root is required.", nameof(dataRoot));
        return new SampleExportService(dataRoot);
    }
}
