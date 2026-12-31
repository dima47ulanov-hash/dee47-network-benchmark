using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.VisualBasic.FileIO;

namespace Dee47.Benchmark;

public static class Data
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    public static string Folder { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "dee47", "NetworkBenchmark");

    public static T? Read<T>(string path) => File.Exists(path)
        ? JsonSerializer.Deserialize<T>(File.ReadAllBytes(path), Json) : default;

    public static void Write<T>(string path, T value) => WriteBytes(path, JsonSerializer.SerializeToUtf8Bytes(value, Json));

    public static void WriteBytes(string path, ReadOnlySpan<byte> content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(content);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }

    public static Run[] LoadRuns() => Read<Run[]>(Path.Combine(Folder, "history.json")) ?? [];

    public static Run[] MergeRuns(IEnumerable<Run> current, IEnumerable<Run> incoming)
    {
        var seen = new HashSet<Guid>();
        var result = new List<Run>();
        foreach (var run in current.Concat(incoming))
        {
            Validate(run);
            if (seen.Add(run.Id)) result.Add(run);
        }
        return result.OrderByDescending(x => x.Time).ToArray();
    }

    public static void Validate(Run run)
    {
        if (run is null || run.Id == Guid.Empty || run.Connection is null || run.Connection.Length is < 1 or > 100 ||
            run.Origin is not ("desktop-v1" or "web-v2") ||
            run.Options is null || run.Series is null || run.Series.Length is < 1 or > 500)
            throw new InvalidDataException("Invalid benchmark run.");
        run.Options.Validate();
        foreach (var series in run.Series)
        {
            if (series?.Target?.Id is not { Length: > 0 and <= 200 } || series.Target.Name is null ||
                series.Target.Endpoint is not { Length: > 0 and <= 2048 } ||
                !Enum.IsDefined(series.Target.Method) || series.Samples is null ||
                series.Samples.Length is < 1 or > 100 || series.Samples.Length > run.Options.Count ||
                series.Samples.Any(s => s is null || s.Detail is null || s.Ms is double ms && (!double.IsFinite(ms) || ms < 0)))
                throw new InvalidDataException("Invalid benchmark series.");
        }
    }

    public static string ExportCsv(IEnumerable<Run> runs)
    {
        var rows = new StringBuilder("run_id,time,connection,target,endpoint,method,min_ms,mean_ms,median_ms,max_ms,p95_ms,p99_ms,jitter_ms,failed_pct,echo_miss_pct,dee47_series_base64\r\n");
        foreach (var run in runs)
        foreach (var series in run.Series)
        {
            var m = Metrics.From(series);
            string[] identity = [run.Id.ToString(), run.Time.ToString("O"), run.Connection, series.Target.Name,
                series.Target.Endpoint, series.Target.Method.ToString()];
            double?[] values = [m.Min, m.Mean, m.Median, m.Max, m.P95, m.P99, m.Jitter, m.FailurePercent, m.EchoMissPercent];
            rows.AppendJoin(',', identity.Select(CsvText));
            rows.Append(',').AppendJoin(',', values.Select(x => x?.ToString("0.###", CultureInfo.InvariantCulture) ?? ""));
            var exchange = run with { Series = [series] };
            rows.Append(',').Append(Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(exchange, Json))).Append("\r\n");
        }
        return rows.ToString();
    }

    public static Run[] ImportCsv(string path)
    {
        using var parser = new TextFieldParser(path) { TextFieldType = FieldType.Delimited, HasFieldsEnclosedInQuotes = true };
        parser.SetDelimiters(",");
        string[] columns = parser.ReadFields() ?? [];
        int dataColumn = Array.IndexOf(columns, "dee47_series_base64");
        if (dataColumn < 0) throw new InvalidDataException("This CSV has no dee47 series column.");
        var pieces = new List<Run>();
        while (!parser.EndOfData)
        {
            string[] fields = parser.ReadFields() ?? [];
            if (fields.Length != columns.Length) throw new InvalidDataException("Invalid CSV row.");
            var piece = JsonSerializer.Deserialize<Run>(Convert.FromBase64String(fields[dataColumn]), Json)
                ?? throw new InvalidDataException("Missing series data.");
            Validate(piece);
            if (piece.Series.Length != 1) throw new InvalidDataException("Invalid series row.");
            pieces.Add(piece);
        }
        return pieces.GroupBy(r => r.Id).Select(group =>
        {
            Run first = group.First();
            if (group.Any(r => r.Connection != first.Connection || r.Time != first.Time || r.Options != first.Options || r.Origin != first.Origin))
                throw new InvalidDataException("Conflicting CSV run metadata.");
            return first with { Series = group.Select(r => r.Series[0]).ToArray() };
        }).ToArray();
    }

    private static string CsvText(string value)
    {
        if (value.Length != 0 && (char.IsControl(value[0]) ||
            value.TrimStart().FirstOrDefault() is '=' or '+' or '-' or '@')) value = "'" + value;
        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }
}

public sealed record Comparison(string Target, Method Method, string Connection, double? Median,
    double? DeltaMs, double? DeltaPercent, double? Jitter, double FailurePercent, double Score, double Weight);

public static class Compare
{
    public static Comparison[] Runs(IReadOnlyList<Run> runs, IReadOnlyDictionary<string, double> weights)
    {
        if (runs.Count < 2) throw new ArgumentException("Select at least two runs.");
        var sets = runs.Select(run => run.Series.Where(s => s.Samples.Length == run.Options.Count)
            .ToLookup(s => Key(run, s.Target))).ToArray();
        var rows = new List<Comparison>();
        foreach (var group in sets[0])
        {
            if (group.Count() != 1 || sets.Skip(1).Any(set => set[group.Key].Count() != 1)) continue;
            var reference = group.Single();
            double weight = weights.GetValueOrDefault(reference.Target.Id, 1);
            if (!double.IsFinite(weight) || weight is < 0 or > 100) throw new ArgumentException("Weight must be 0–100.");
            if (weight == 0) continue;
            var measurements = sets.Select(set => Metrics.From(set[group.Key].Single())).ToArray();
            double? baseline = measurements[0].Median;
            var best = measurements.Where(m => m.Median.HasValue).Select(m => m.Median!.Value).DefaultIfEmpty().Min();
            for (int i = 0; i < runs.Count; i++)
            {
                Metrics m = measurements[i];
                double? delta = m.Median - baseline;
                double? percent = baseline > 0 ? 100 * delta / baseline : null;
                double relative = m.Median is double value ? (best + 1) / (value + 1) : 0;
                double stability = m.Jitter is double jitter ? 1 / (1 + jitter / 20) : 0;
                double score = m.Median.HasValue ? (0.8 * relative + 0.2 * stability) * (1 - m.FailurePercent / 100) : 0;
                rows.Add(new(reference.Target.Name, reference.Target.Method, runs[i].Connection, m.Median,
                    delta, percent, m.Jitter, m.FailurePercent, 100 * score * weight, weight));
            }
        }
        return rows.ToArray();
    }

    private static (string, Method, string, int, string?, AddressMode, int, int, int, int) Key(Run run, Target target) =>
        (run.Origin, target.Method, target.Endpoint, target.Port, target.MeasurementMode, run.Options.Family, run.Options.TimeoutMs,
         run.Options.IntervalMs, run.Options.Count, run.Options.Parallelism);
}
