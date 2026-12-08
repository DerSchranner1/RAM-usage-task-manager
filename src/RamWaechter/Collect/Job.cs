namespace RamWaechter.Collect;

/// <summary>Arbeit, die im Hintergrund in einem festen Abstand läuft, ohne die Messung aufzuhalten.</summary>
internal sealed class Job<T> where T : class
{
    private readonly TimeSpan _interval;
    private readonly Func<T> _work;
    private DateTime _last = DateTime.MinValue;
    private int _running;
    private volatile T? _value;
    private volatile string? _error;
    private volatile bool _done;

    public Job(TimeSpan interval, Func<T> work)
    {
        _interval = interval;
        _work = work;
    }

    public T? Value => _value;
    public string? Error => _error;
    /// <summary>Mindestens einmal fertig (mit Ergebnis oder Fehler).</summary>
    public bool Done => _done;
    public TimeSpan LastDuration { get; private set; }

    public void Poll(bool force = false)
    {
        var now = DateTime.Now;
        if (!force && now - _last < _interval) return;
        if (Interlocked.Exchange(ref _running, 1) == 1) return;
        _last = now;
        Task.Run(() =>
        {
            var start = DateTime.Now;
            try
            {
                _value = _work();
                _error = null;
            }
            catch (Exception ex)
            {
                _error = ex is AggregateException { InnerException: { } inner } ? inner.Message : ex.Message;
            }
            finally
            {
                LastDuration = DateTime.Now - start;
                _done = true;
                Volatile.Write(ref _running, 0);
            }
        });
    }
}
