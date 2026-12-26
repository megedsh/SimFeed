using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace SimFeed.Engine.Scene;

/// <summary>
/// Runs the work on tiles on a few threads of its own with a low priority. On the shared threads, a new place would
/// hold up video, network and web requests until it is loaded.
/// </summary>
sealed partial class BackgroundScheduler : TaskScheduler, IDisposable
{
    readonly BlockingCollection<Task> _tasks = [];

    public BackgroundScheduler(string name, int threads, bool yields = false)
    {
        MaximumConcurrencyLevel = threads;
        for (var i = 1; i <= threads; i++)
            new Thread(() =>
            {
                if (yields && OperatingSystem.IsLinux()) Yield();
                foreach (var task in _tasks.GetConsumingEnumerable()) TryExecuteTask(task);
            }) { Name = $"{name} {i}", IsBackground = true, Priority = ThreadPriority.BelowNormal }.Start();
    }

    /// <summary>
    /// .NET ignores the priority of a thread on Linux, so it is asked for there itself: 0 is the calling thread. A shared
    /// thread that .NET starts from this one gets the low priority too, and keeps it. So this is only for a computer that
    /// draws on the processor, where the video needs it more.
    /// </summary>
    static void Yield()
    {
        try { _ = setpriority(0, 0, 15); }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { }   // it works without, too
    }

    [LibraryImport("libc")] private static partial int setpriority(int which, uint who, int niceness);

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
