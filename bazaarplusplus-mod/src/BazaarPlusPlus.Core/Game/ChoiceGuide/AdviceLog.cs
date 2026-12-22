#nullable enable

using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace BazaarPlusPlus.Game.ChoiceGuide;

/// <summary>
/// Keeps every shop suggestion the screen showed, one JSON line per change, in
/// &lt;data root&gt;/AdviceLog/&lt;run id&gt;.jsonl on this PC only (not in BundleOutbox or exports), so a
/// pick that differs from the suggestion can be checked later. The same content in a row is
/// written once; writes run off the main thread in order; a failed write only loses that line and
/// is reported once. Nothing is deleted automatically.
/// </summary>
public sealed class AdviceLog
{
    private readonly string _directory;
    private readonly Action<string, string> _append;
    private readonly Action<Exception> _onError;
    private readonly Func<Func<Task>, Task> _run;
    private readonly object _gate = new();
    private Task _tail = Task.CompletedTask;
    private string? _last;
    private bool _reported;

    /// <param name="directory">The AdviceLog folder.</param>
    /// <param name="onError">Called for the first failed write only.</param>
    /// <param name="append">Appends text to a file (default: create the folder, then append).</param>
    /// <param name="run">Runs a write (default: the thread pool; tests run it inline).</param>
    public AdviceLog(string directory, Action<Exception> onError, Action<string, string>? append = null, Func<Func<Task>, Task>? run = null)
    {
        _directory = directory;
        _onError = onError;
        _append = append ?? ((path, text) =>
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.AppendAllText(path, text);
        });
        _run = run ?? (work => Task.Run(work));
    }

    public const string FolderName = "AdviceLog";

    /// <summary>The written lines so far (for tests); not the file.</summary>
    public int Written { get; private set; }

    /// <summary>
    /// Writes one line unless it repeats the last one. <paramref name="content"/> is what is
    /// compared (everything but the time); the line is the content plus the time.
    /// </summary>
    /// <param name="runId">The run the line belongs to.</param>
    /// <param name="content">What is compared with the last line.</param>
    /// <param name="timeMs">Unix time in ms.</param>
    /// <param name="measured">Values that change every read (main-thread ms): written, never compared.</param>
    public void Record(string runId, JObject content, long timeMs, JObject? measured = null)
    {
        var key = runId + "|" + content.ToString(Formatting.None);
        if (key == _last)
            return;
        _last = key;
        var line = new JObject { ["t"] = timeMs, ["run_id"] = runId };
        foreach (var property in content.Properties())
            line[property.Name] = property.Value.DeepClone();
        foreach (var property in measured?.Properties() ?? Enumerable.Empty<JProperty>())
            line[property.Name] = property.Value.DeepClone();
        var text = line.ToString(Formatting.None) + "\n";
        var path = Path.Combine(_directory, Safe(runId) + ".jsonl");
        lock (_gate)
        {
            var previous = _tail;
            _tail = _run(async () =>
            {
                await previous.ConfigureAwait(false);
                try
                {
                    _append(path, text);
                    Written++;
                }
                catch (Exception error)
                {
                    if (!_reported)
                    {
                        _reported = true;
                        _onError(error);
                    }
                }
            });
        }
    }

    /// <summary>Waits for queued writes (tests).</summary>
    public Task Flush()
    {
        lock (_gate)
            return _tail;
    }

    private static string Safe(string runId)
    {
        var name = new string(runId.Select(c => char.IsLetterOrDigit(c) || c == '-' || c == '_' ? c : '_').ToArray());
        return name.Length == 0 ? "unknown" : name;
    }
}
