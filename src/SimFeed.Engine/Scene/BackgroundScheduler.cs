using System.Collections.Concurrent;

namespace SimFeed.Engine.Scene;

/// <summary>
/// Runs the work on tiles on a few threads of its own with a low priority. On the shared threads, a new place would
/// hold up video, network and web requests until it is loaded.
/// </summary>
sealed class BackgroundScheduler : TaskScheduler, IDisposable
{
    readonly BlockingCollection<Task> _tasks = [];

    public BackgroundScheduler(string name, int threads)
    {
        MaximumConcurrencyLevel = threads;
        for (var i = 1; i <= threads; i++)
            new Thread(() =>
            {
                foreach (var task in _tasks.GetConsumingEnumerable()) TryExecuteTask(task);
            }) { Name = $"{name} {i}", IsBackground = true, Priority = ThreadPriority.BelowNormal }.Start();
    }

    public override int MaximumConcurrencyLevel { get; }

    /// <summary>Starts an async method here. What comes after each await in it runs here too.</summary>
    public Task Run(Func<Task> work) => Task.Factory.StartNew(work, CancellationToken.None, TaskCreationOptions.None, this).Unwrap();

    protected override void QueueTask(Task task)
    {
        try { _tasks.Add(task); }
        catch (InvalidOperationException) { }   // the server is stopping
    }

    protected override bool TryExecuteTaskInline(Task task, bool wasQueued) => false;
    protected override IEnumerable<Task> GetScheduledTasks() => _tasks.ToArray();
    public void Dispose() => _tasks.CompleteAdding();
}
