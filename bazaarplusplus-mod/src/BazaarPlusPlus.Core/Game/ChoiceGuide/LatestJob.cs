#nullable enable

namespace BazaarPlusPlus.Game.ChoiceGuide;

/// <summary>
/// One background calculation per key, latest key only. Starting a new key forgets the old one,
/// so a result that finishes after the shop changed is never shown. A failure gives no result
/// (reported once through <c>onError</c>) and is not retried for the same key.
/// </summary>
public sealed class LatestJob<T>
    where T : class
{
    private readonly Func<Func<T?>, Task<T?>> _run;
    private string? _key;
    private Task<T?>? _task;

    /// <param name="run">How to run the work (default: the thread pool; tests can run it inline).</param>
    public LatestJob(Func<Func<T?>, Task<T?>>? run = null) => _run = run ?? (work => Task.Run(work));

    public string? Key => _key;

    /// <summary>A finished calculation exists for this key (its result may be null).</summary>
    public bool Done(string key) => _key == key && _task is { IsCompleted: true };

    public T? Result(string key) => Done(key) && _task!.Status == TaskStatus.RanToCompletion ? _task.Result : null;

    /// <summary>Starts the work for this key unless it already started.</summary>
    public void Start(string key, Func<T?> work, Action<Exception> onError)
    {
        if (_key == key)
            return;
        _key = key;
        _task = _run(() =>
        {
            try
            {
                return work();
            }
            catch (Exception error)
            {
                onError(error);
                return null;
            }
        });
    }

    /// <summary>Forget the key, so the next Start for it runs again (e.g. data was not ready).</summary>
    public void Reset()
    {
        _key = null;
        _task = null;
    }
}
