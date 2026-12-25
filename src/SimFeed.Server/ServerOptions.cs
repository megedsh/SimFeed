namespace SimFeed.Server;

public sealed class ServerOptions
{
    /// <summary>127.0.0.1 serves this computer only, 0.0.0.0 every network, and another address the network that it belongs to. An address of one network limits the API only: whoever has the address of a video can play it from the others.</summary>
    public string BindAddress { get; set; } = "127.0.0.1";
    public int Port { get; set; } = 8080;
    /// <summary>Web applications on other addresses that may use the API, such as https://app.example.com. "*" allows all.</summary>
    public string[] AllowedOrigins { get; set; } = [];
    public int FeedbackMilliseconds { get; set; } = 100;

    /// <summary>While only this computer is served, web applications under development on it are welcome too.</summary>
    public bool Allows(string origin, bool localOnly) =>
        AllowedOrigins.Contains("*") || AllowedOrigins.Contains(origin, StringComparer.OrdinalIgnoreCase) ||
        localOnly && Uri.TryCreate(origin, UriKind.Absolute, out var u) && u.IsLoopback;
}
