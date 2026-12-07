namespace Pickles_Playlist_Editor.Utils;

/// <summary>Runs one task at a time: callers arriving while it is in flight get the same task.</summary>
internal sealed class SingleFlight
{
    private readonly object _gate = new();
    private Task? _current;

    public Task RunAsync(Func<Task> start)
    {
        lock (_gate)
        {
            if (_current is { IsCompleted: false } running) return running;
            var task = start();
            // An abandoned caller may never await it; observe a fault so it isn't logged as a crash.
            task.ContinueWith(static t => _ = t.Exception, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            _current = task;
            return task;
        }
    }
}
