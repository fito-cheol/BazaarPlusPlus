#nullable enable
using BazaarPlusPlus.Core.Config;
using BazaarPlusPlus.Game.Settings;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Logging;
using BazaarPlusPlus.Localization;

namespace BazaarPlusPlus.Game.ChoiceGuide;

/// <summary>
/// Settings-dock action that reads BPP's internal live state at click time and exports a
/// replay/training choice-guide estimate. No screenshot, image recognition, or panel-render
/// capture is involved. Live ranked advice is not enabled by this entry; it only writes the
/// estimate JSON for review.
/// </summary>
public sealed class ChoiceGuideSettingsDockEntry : ISettingsDockEntry
{
    private static readonly LocalizedTextSet ReadyLabel = new(
        "Export choice guide (training)",
        "导出选择指南（训练）",
        "Auswahlhilfe exportieren (Training)",
        "Exportar guia de escolhas (treino)",
        "선택 가이드 내보내기 (연습)",
        "Esporta guida scelte (allenamento)"
    );
    private static readonly LocalizedTextSet ExportingLabel = new(
        "Exporting choice guide...",
        "正在导出选择指南...",
        "Auswahlhilfe wird exportiert...",
        "Exportando guia de escolhas...",
        "선택 가이드 내보내는 중...",
        "Esportazione guida scelte..."
    );
    private static readonly LocalizedTextSet FailedLabel = new(
        "Choice guide export failed",
        "选择指南导出失败",
        "Export der Auswahlhilfe fehlgeschlagen",
        "Falha ao exportar guia de escolhas",
        "선택 가이드 내보내기 실패",
        "Esportazione guida scelte non riuscita"
    );

    private readonly IChoiceGuideInputProvider _inputProvider;
    private readonly Func<ChoiceGuideInput, ChoiceGuideExportResult> _export;
    private readonly object _gate = new();
    private bool _exporting;
    private string? _lastExportFileName;
    private bool _failed;

    public ChoiceGuideSettingsDockEntry(string dataRoot, IChoiceGuideInputProvider inputProvider)
        : this(inputProvider, CreateService(dataRoot).Export) { }

    internal ChoiceGuideSettingsDockEntry(
        IChoiceGuideInputProvider inputProvider,
        Func<ChoiceGuideInput, ChoiceGuideExportResult> export
    )
    {
        _inputProvider = inputProvider ?? throw new ArgumentNullException(nameof(inputProvider));
        _export = export ?? throw new ArgumentNullException(nameof(export));
    }

    public int Order => BppSettingsDockOrder.ChoiceGuideExport;

    public BppSettingsDockDefinition Build(BppSettings config) =>
        new(
            "ChoiceGuideExport",
            ResolveLabel,
            IsActionable,
            StartExport,
            collapseAfterActivate: false
        );

    private bool IsActionable()
    {
        // Rendering must not read live game state; the provider runs only on click.
        lock (_gate)
            return !_exporting;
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
        ChoiceGuideInput? input;
        try
        {
            input = _inputProvider.TryGetInput();
        }
        catch (Exception exception)
        {
            lock (_gate)
                _failed = true;
            BppLog.ErrorEvent(
                new BppLogEvent(BppLogFeatureScope.Settings, "settings.choice_guide_export.failed"),
                exception,
                ("reason_code", exception.GetType().Name)
            );
            return;
        }
        if (input == null)
        {
            lock (_gate)
                _failed = true;
            return;
        }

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
                var result = _export(input);
                lock (_gate)
                {
                    _lastExportFileName = Path.GetFileName(result.ExportPath);
                    _failed = false;
                }
                BppLog.InfoEvent(
                    new BppLogEvent(
                        BppLogFeatureScope.Settings,
                        "settings.choice_guide_export.succeeded"
                    ),
                    ("export_file", _lastExportFileName),
                    ("action_count", result.Result.Actions.Count)
                );
            }
            catch (Exception exception)
            {
                lock (_gate)
                    _failed = true;
                BppLog.ErrorEvent(
                    new BppLogEvent(
                        BppLogFeatureScope.Settings,
                        "settings.choice_guide_export.failed"
                    ),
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

    private static ChoiceGuideExportService CreateService(string dataRoot)
    {
        if (string.IsNullOrWhiteSpace(dataRoot))
            throw new ArgumentException("Data root is required.", nameof(dataRoot));
        return new ChoiceGuideExportService(dataRoot);
    }
}
