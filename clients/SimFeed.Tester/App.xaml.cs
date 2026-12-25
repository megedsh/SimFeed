using System.Threading.Channels;
using System.Windows;

namespace SimFeed.Tester;

public partial class App : Application
{
    /// <summary>Writes one info-level line to the console, with the time. The window's log gets the same lines.</summary>
    public static void Log(string text) => Lines.Writer.TryWrite($"{DateTime.Now:HH:mm:ss} info  {text}");

    /// <summary>While text is selected in a console, Windows stops everyone who writes to it. That must not be the window.</summary>
    static readonly Channel<string> Lines = Channel.CreateBounded<string>(new BoundedChannelOptions(1000) { FullMode = BoundedChannelFullMode.DropOldest });

    static async Task WriteLinesAsync()
    {
        await foreach (var line in Lines.Reader.ReadAllAsync()) Console.WriteLine(line);
    }

    protected override void OnStartup(System.Windows.StartupEventArgs e)
    {
        _ = Task.Run(WriteLinesAsync);
        Log("SimFeed Tester starting.");
        base.OnStartup(e);
    }

    /// <summary>The value after an option on the command line, or null.</summary>
    public static string? Option(string name)
    {
        var args = Environment.GetCommandLineArgs();
        var at = Array.IndexOf(args, name);
        return at > 0 && at + 1 < args.Length ? args[at + 1] : null;
    }
}
