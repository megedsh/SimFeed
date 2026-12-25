using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using Microsoft.Extensions.Logging;

namespace SimFeed.Engine.Terrain;

/// <summary>Reads DTED level 0, 1 and 2 files from a folder, using the most detailed cell for each place.</summary>
public sealed class DtedProvider : IElevationProvider
{
    const int HeaderLength = 80, DataStart = 3428, RecordOverhead = 12, MaxLoadedCells = 16;
    const short Void = -32767;

    readonly Dictionary<(int Latitude, int Longitude), List<CellFile>> _index = [];
    readonly ConcurrentDictionary<string, Loaded> _loaded = new();
    long _clock;

    sealed record CellFile(string Path, int Columns, int Rows);

    /// <summary>One degree by one degree. Columns run west to east, and each one runs south to north.</summary>
    sealed record Cell(int Columns, int Rows, short[] Posts);

    sealed class Loaded(Lazy<Cell?> cell)
    {
        public Lazy<Cell?> Cell => cell;
        public long Used;
    }

    public int CellCount => _index.Values.Sum(v => v.Count);

    public DtedProvider(string directory, ILogger log)
    {
        if (!Directory.Exists(directory))
        {
            log.LogWarning("The DTED folder {Directory} does not exist.", directory);
            return;
        }
        var files = Directory.EnumerateFiles(directory, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true })
            .Where(f => System.IO.Path.GetExtension(f).ToLowerInvariant() is ".dt0" or ".dt1" or ".dt2");
        foreach (var file in files)
        {
            try
            {
                var (origin, cell) = ReadHeader(file);
                if (!_index.TryGetValue(origin, out var list)) _index[origin] = list = [];
                list.Add(cell);
            }
            catch (Exception e) when (e is InvalidDataException or IOException or FormatException or UnauthorizedAccessException)
            {
                log.LogWarning("Skipped DTED file {File}: {Reason}", file, e.Message);
            }
        }
        foreach (var list in _index.Values) list.Sort((a, b) => ((long)b.Rows * b.Columns).CompareTo((long)a.Rows * a.Columns));
        log.LogInformation("DTED: {Count} cells in {Directory}", CellCount, directory);
    }

    static ((int, int), CellFile) ReadHeader(string path)
    {
        using var file = File.OpenRead(path);
        var bytes = new byte[HeaderLength];
        file.ReadExactly(bytes);
        var uhl = Encoding.ASCII.GetString(bytes);
        if (!uhl.StartsWith("UHL1")) throw new InvalidDataException("it does not start with a UHL record.");
        var longitude = Degrees(uhl.Substring(4, 8));
        var latitude = Degrees(uhl.Substring(12, 8));
        int columns = Number(uhl.Substring(47, 4)), rows = Number(uhl.Substring(51, 4));
        if (columns < 2 || rows < 2 || file.Length < DataStart + (long)columns * (rows * 2 + RecordOverhead))
            throw new InvalidDataException("it is shorter than its header says.");
        return ((latitude, longitude), new(path, columns, rows));
    }

    static int Number(string s) => int.Parse(s, NumberStyles.AllowLeadingWhite, CultureInfo.InvariantCulture);

    /// <summary>DDDMMSSH, always a whole degree for a cell's south-west corner.</summary>
    static int Degrees(string s) => Number(s[..3]) * (s[7] is 'S' or 'W' ? -1 : 1);

    public Task<ElevationSamples> SampleAsync(IReadOnlyList<(double Latitude, double Longitude)> points, int zoom, CancellationToken ct) =>
        Task.Run(() =>
        {
            var heights = new float[points.Count];
            var weights = new float[points.Count];
            for (var i = 0; i < points.Count; i++)
                (heights[i], weights[i]) = Sample(points[i].Latitude, points[i].Longitude);
            return new ElevationSamples(heights, weights);
        }, ct);

    (float Height, float Weight) Sample(double latitude, double longitude)
    {
        var height = Height(latitude, longitude);
        if (float.IsNaN(height)) return (float.NaN, 0);
        // Look around for gaps. The result depends only on the place, so neighbouring map tiles always agree.
        const double step = 1.0 / 1200;
        const int rings = 4;
        for (var ring = 1; ring <= rings; ring++)
            for (var dy = -1; dy <= 1; dy++)
                for (var dx = -1; dx <= 1; dx++)
                    if ((dx != 0 || dy != 0) && float.IsNaN(Height(latitude + dy * ring * step, longitude + dx * ring * step)))
                        return (height, (ring - 0.5f) / rings);
        return (height, 1);
    }

    float Height(double latitude, double longitude)
    {
        if (longitude >= 180) longitude -= 360;
        if (longitude < -180) longitude += 360;
        int south = (int)Math.Floor(latitude), west = (int)Math.Floor(longitude);
        if (!_index.TryGetValue((south, west), out var files)) return float.NaN;
        foreach (var file in files)
        {
            var cell = Load(file);
            if (cell is null) continue;
            double x = (longitude - west) * (cell.Columns - 1), y = (latitude - south) * (cell.Rows - 1);
            int x0 = Math.Min((int)x, cell.Columns - 2), y0 = Math.Min((int)y, cell.Rows - 2);
            float fx = (float)(x - x0), fy = (float)(y - y0);
            short a = cell.Posts[x0 * cell.Rows + y0], b = cell.Posts[(x0 + 1) * cell.Rows + y0];
            short c = cell.Posts[x0 * cell.Rows + y0 + 1], d = cell.Posts[(x0 + 1) * cell.Rows + y0 + 1];
            if (a == Void || b == Void || c == Void || d == Void) continue;   // a coarser level may have it
            return (a * (1 - fx) + b * fx) * (1 - fy) + (c * (1 - fx) + d * fx) * fy;
        }
        return float.NaN;
    }

    /// <summary>Everyone who needs the same cell waits for the same reading of it, and nobody for another cell.</summary>
    Cell? Load(CellFile file)
    {
        var entry = _loaded.GetOrAdd(file.Path, _ => new(new(() => Read(file))));
        Volatile.Write(ref entry.Used, Interlocked.Increment(ref _clock));
        var cell = entry.Cell.Value;
        // Reads for other places go on meanwhile, so for a moment there can be a few more than the limit.
        while (_loaded.Count > MaxLoadedCells) _loaded.TryRemove(_loaded.MinBy(p => Volatile.Read(ref p.Value.Used)));
        if (cell is null) _loaded.TryRemove(file.Path, out _);   // try again next time
        return cell;
    }

    static Cell? Read(CellFile file)
    {
        byte[] bytes;
        try { bytes = File.ReadAllBytes(file.Path); }
        catch (IOException) { return null; }
        var posts = new short[file.Columns * file.Rows];
        for (var c = 0; c < file.Columns; c++)
        {
            var record = bytes.AsSpan(DataStart + c * (file.Rows * 2 + RecordOverhead) + 8);
            for (var r = 0; r < file.Rows; r++)
            {
                // Signed magnitude, not two's complement.
                var raw = BinaryPrimitives.ReadUInt16BigEndian(record[(r * 2)..]);
                posts[c * file.Rows + r] = (short)((raw & 0x8000) != 0 ? -(raw & 0x7FFF) : raw);
            }
        }
        return new(file.Columns, file.Rows, posts);
    }
}
