using System.Globalization;
using System.Net;
using System.Net.Http.Headers;

namespace TerrainTool.Core.Campaign;

/// <summary>One GFS 0.25° file: a model run (cycle, 00/06/12/18 UTC) and a forecast hour (0 = analysis).</summary>
public sealed record GfsFile(DateTime CycleUtc, int Hour)
{
    public string Url =>
        $"{GfsSource.BaseUrl}gfs.{CycleUtc:yyyyMMdd}/{CycleUtc:HH}/atmos/gfs.t{CycleUtc:HH}z.pgrb2.0p25.f{Hour:000}";

    /// <summary>"analysis 2026-12-17 06z" or "forecast +18 h from 2026-12-16 12z".</summary>
    public string Describe() => Hour == 0
        ? $"analysis {CycleUtc.ToString("yyyy-MM-dd HH", CultureInfo.InvariantCulture)}z"
        : $"forecast +{Hour} h from {CycleUtc.ToString("yyyy-MM-dd HH", CultureInfo.InvariantCulture)}z";

    /// <summary>The time this file is valid for.</summary>
    public DateTime ValidUtc => CycleUtc.AddHours(Hour);
}

/// <summary>One line of a GFS .idx file: field number, byte offset, end (null for the last), variable, level, kind.</summary>
public sealed record IdxEntry(int Number, long Offset, long? End, string Var, string Level, string Kind);

/// <summary>What a fetch returned: the file actually used (FellBack when the wanted cycle was not published yet).</summary>
public sealed record GfsResult(GfsFile File, bool FellBack, Dictionary<string, GribField> Fields);

/// <summary>
/// NOAA GFS 0.25° from the public archive on AWS (no account): picks the file for a time, reads its .idx, downloads only
/// the wanted fields with HTTP byte ranges and keeps them in a cache, so the same time is never downloaded twice.
/// Only instantaneous fields are used: "anl" in the analysis, "N hour fcst" in a forecast, never the "0-N hour ave" ones.
/// </summary>
public sealed class GfsSource
{
    public const string BaseUrl = "https://noaa-gfs-bdp-pds.s3.amazonaws.com/";
    /// <summary>The first GFS v16 run: older runs sit elsewhere in the archive and lack the low/middle cloud fields.</summary>
    public static readonly DateTime FirstCycle = new(2021, 3, 22, 12, 0, 0, DateTimeKind.Utc);
    public const int MaxHour = 120;
    /// <summary>A cycle is assumed published this many hours after its start time.</summary>
    public const int PublishDelayHours = 5;

    readonly string _cache;
    readonly HttpClient _http;

    public GfsSource(string cacheDir, HttpMessageHandler? handler = null)
    {
        _cache = cacheDir;
        _http = handler == null ? new HttpClient() : new HttpClient(handler);
        _http.Timeout = TimeSpan.FromSeconds(60);
    }

    /// <summary>Default cache: %LOCALAPPDATA%\BMS Suite\gfs.</summary>
    public static string DefaultCacheDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BMS Suite", "gfs");

    static DateTime Floor6(DateTime t) => new(t.Year, t.Month, t.Day, t.Hour / 6 * 6, 0, 0, DateTimeKind.Utc);

    /// <summary>
    /// The file for a wanted time (rounded to the hour): a past time uses the cycle at or before it and a forecast hour of
    /// 0-5; a time past the latest published cycle uses that cycle with a longer forecast hour (at most 120).
    /// </summary>
    public static GfsFile Choose(DateTime wantedUtc, DateTime nowUtc)
    {
        wantedUtc = DateTime.SpecifyKind(wantedUtc, DateTimeKind.Utc);
        var w = new DateTime(wantedUtc.Year, wantedUtc.Month, wantedUtc.Day, wantedUtc.Hour, 0, 0, DateTimeKind.Utc);
        if (wantedUtc.Minute >= 30) w = w.AddHours(1);
        if (w < FirstCycle) throw new ArgumentOutOfRangeException(nameof(wantedUtc), "The GFS archive used here starts on 22 March 2021 at 12:00 UTC.");
        var latest = Floor6(DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc).AddHours(-PublishDelayHours));
        var cycle = Floor6(w);
        if (cycle > latest) cycle = latest;
        int hour = (int)Math.Round((w - cycle).TotalHours);
        if (hour > MaxHour) throw new ArgumentOutOfRangeException(nameof(wantedUtc), $"GFS forecasts reach {MaxHour} hours ahead: pick a time before {latest.AddHours(MaxHour):yyyy-MM-dd HH}:00 UTC.");
        return new GfsFile(cycle, hour);
    }

    public static List<IdxEntry> ParseIdx(string text)
    {
        var raw = new List<(int N, long Off, string Var, string Level, string Kind)>();
        foreach (var line in text.Split('\n'))
        {
            var p = line.Trim().Split(':');
            if (p.Length < 6 || !int.TryParse(p[0], out int n) || !long.TryParse(p[1], out long off)) continue;
            raw.Add((n, off, p[3], p[4], p[5]));
        }
        var r = new List<IdxEntry>(raw.Count);
        for (int i = 0; i < raw.Count; i++)
            r.Add(new IdxEntry(raw[i].N, raw[i].Off, i + 1 < raw.Count ? raw[i + 1].Off - 1 : null, raw[i].Var, raw[i].Level, raw[i].Kind));
        return r;
    }

    /// <summary>
    /// Downloads (or takes from the cache) the wanted fields, key "VAR:level". When the file's cycle is not published
    /// (the .idx is missing), the previous cycle with a 6 h longer forecast is used instead, if that stays within 120 h.
    /// Each field is written to a .tmp file first, so a cancelled or failed download leaves nothing half-written.
    /// </summary>
    public async Task<GfsResult> FetchAsync(GfsFile file, IReadOnlyList<(string Var, string Level)> fields, IProgress<string>? progress, CancellationToken ct)
    {
        try { return await FetchCoreAsync(file, fields, progress, ct); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // HttpClient's own timeout, not the user's Cancel
            throw new HttpRequestException("NOAA did not answer in time. The fields already downloaded are kept: try again.");
        }
    }

    async Task<GfsResult> FetchCoreAsync(GfsFile file, IReadOnlyList<(string Var, string Level)> fields, IProgress<string>? progress, CancellationToken ct)
    {
        bool fellBack = false;
        string? idx = await ReadIdxAsync(file, ct);
        if (idx == null && file.Hour + 6 <= MaxHour)
        {
            var prev = new GfsFile(file.CycleUtc.AddHours(-6), file.Hour + 6);
            progress?.Report($"{file.Describe()} is not published yet: using {prev.Describe()}");
            idx = await ReadIdxAsync(prev, ct);
            if (idx != null) { file = prev; fellBack = true; }
        }
        if (idx == null) throw new InvalidDataException($"GFS {file.Describe()} is not in the NOAA archive ({file.Url}.idx).");
        var entries = ParseIdx(idx);
        string kind = file.Hour == 0 ? "anl" : $"{file.Hour} hour fcst";
        var result = new Dictionary<string, GribField>();
        for (int i = 0; i < fields.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var (v, lev) = fields[i];
            string key = $"{v}:{lev}";
            string path = Path.Combine(FileDir(file), Safe(key) + ".grb2");
            if (!File.Exists(path))
            {
                var e = entries.FirstOrDefault(x => x.Var == v && x.Level == lev && x.Kind == kind)
                    ?? throw new InvalidDataException($"GFS {file.Describe()} has no field {key} ({kind}).");
                progress?.Report($"Downloading {key} ({i + 1}/{fields.Count})");
                using var req = new HttpRequestMessage(HttpMethod.Get, file.Url);
                req.Headers.Range = new RangeHeaderValue(e.Offset, e.End);
                // the whole body is read inside SendAsync, so the client's timeout also covers a stalled transfer
                using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseContentRead, ct);
                if (resp.StatusCode is not (HttpStatusCode.PartialContent or HttpStatusCode.OK))
                    throw new HttpRequestException($"GFS download of {key} failed: HTTP {(int)resp.StatusCode} ({file.Url}).");
                var bytes = await resp.Content.ReadAsByteArrayAsync(ct);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                string tmp = path + ".tmp";
                try
                {
                    await File.WriteAllBytesAsync(tmp, bytes, ct);
                    File.Move(tmp, path, true);
                }
                finally { if (File.Exists(tmp)) File.Delete(tmp); }
            }
            else progress?.Report($"{key} from the cache ({i + 1}/{fields.Count})");
            result[key] = Grib2.Read(File.ReadAllBytes(path), key);
        }
        return new GfsResult(file, fellBack, result);
    }

    string FileDir(GfsFile f) => Path.Combine(_cache, f.CycleUtc.ToString("yyyyMMddHH", CultureInfo.InvariantCulture), $"f{f.Hour:000}");

    static string Safe(string key) => string.Concat(key.Select(c => char.IsLetterOrDigit(c) || c == '-' ? c : '_'));

    /// <summary>The .idx text (cached), or null when the archive does not have this file.</summary>
    async Task<string?> ReadIdxAsync(GfsFile f, CancellationToken ct)
    {
        string path = Path.Combine(FileDir(f), "index.idx");
        if (File.Exists(path)) return await File.ReadAllTextAsync(path, ct);
        using var resp = await _http.GetAsync(f.Url + ".idx", ct);
        if (resp.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden) return null;
        if (!resp.IsSuccessStatusCode) throw new HttpRequestException($"GFS index download failed: HTTP {(int)resp.StatusCode} ({f.Url}.idx).");
        string text = await resp.Content.ReadAsStringAsync(ct);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string tmp = path + ".tmp";
        try { await File.WriteAllTextAsync(tmp, text, ct); File.Move(tmp, path, true); }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
        return text;
    }
}
