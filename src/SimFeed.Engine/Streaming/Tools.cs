namespace SimFeed.Engine.Streaming;

static class Tools
{
    /// <summary>Finds a bundled program, looking upwards from the program and the working folder. Otherwise uses PATH.</summary>
    public static string Resolve(string path)
    {
        var name = OperatingSystem.IsWindows() && !path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? path + ".exe" : path;
        if (Path.IsPathRooted(name)) return name;
        foreach (var start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
            for (var dir = new DirectoryInfo(start); dir is not null; dir = dir.Parent)
                if (File.Exists(Path.Combine(dir.FullName, name))) return Path.Combine(dir.FullName, name);
        return Path.GetFileName(name);
    }
}
