using System.Collections.Concurrent;
using System.Text.Json.Serialization;

namespace Dee47.Benchmark;

[JsonConverter(typeof(JsonStringEnumConverter<Method>))]
public enum Method { Icmp, Tcp, HttpGet, HttpHead, Dns, Tls, UdpEcho }

[JsonConverter(typeof(JsonStringEnumConverter<AddressMode>))]
public enum AddressMode { System, IPv4, IPv6 }

public sealed record Target(string Id, string Category, string Name, string Endpoint,
    Method Method, int Port = 0, string? Location = null, string? Source = null, bool Anycast = false,
    string? NameRu = null, bool Quick = false, bool Disabled = false, string? MeasurementMode = null);

public sealed record ProbeOptions(int Count = 10, int TimeoutMs = 2500, int IntervalMs = 500,
    int Parallelism = 4, AddressMode Family = AddressMode.System)
{
    public void Validate()
    {
        if (Count is < 1 or > 100 || TimeoutMs is < 100 or > 15000 ||
            IntervalMs is < 250 or > 60000 || Parallelism is < 1 or > 8 || !Enum.IsDefined(Family))
            throw new ArgumentOutOfRangeException(nameof(ProbeOptions));
    }
}

public sealed record Sample(DateTimeOffset Time, double? Ms, string Detail, bool EchoMiss = false);
public sealed record Series(Target Target, Sample[] Samples);
public sealed record Run(Guid Id, DateTimeOffset Time, string Connection, ProbeOptions Options, Series[] Series,
    string Origin = "desktop-v1");
public sealed record Metrics(int Attempts, double? Min, double? Mean, double? Median, double? Max,
    double? P95, double? P99, double? Jitter, double FailurePercent, double? EchoMissPercent)
{
    public static Metrics From(Series series)
    {
        Sample[] samples = series.Samples;
        var valid = samples.Where(s => s.Ms.HasValue).Select(s => s.Ms!.Value).Order().ToArray();
        var deltas = samples.Zip(samples.Skip(1))
            .Where(x => x.First.Ms.HasValue && x.Second.Ms.HasValue)
            .Select(x => Math.Abs(x.First.Ms!.Value - x.Second.Ms!.Value)).ToArray();
        int measuredEcho = valid.Length + samples.Count(s => s.EchoMiss);
        double? echoMiss = (series.Target.Method is Method.Icmp or Method.UdpEcho) && measuredEcho != 0
            ? 100.0 * samples.Count(s => s.EchoMiss) / measuredEcho : null;
        return new(samples.Length, valid.Length == 0 ? null : valid[0],
            valid.Length == 0 ? null : valid.Average(), Percentile(valid, 0.5),
            valid.Length == 0 ? null : valid[^1], Percentile(valid, 0.95), Percentile(valid, 0.99),
            deltas.Length == 0 ? null : deltas.Average(),
            samples.Length == 0 ? 0 : 100.0 * (samples.Length - valid.Length) / samples.Length, echoMiss);
    }

    public static double? Percentile(double[] sorted, double fraction)
    {
        if (sorted.Length == 0) return null;
        double index = (sorted.Length - 1) * fraction;
        int left = (int)index;
        return sorted[left] + (sorted[(int)Math.Ceiling(index)] - sorted[left]) * (index - left);
    }
}

public sealed class Runner(Probes probes)
{
    public async Task<Run> RunAsync(IEnumerable<Target> targets, ProbeOptions options, string connection,
        Action<Target, Sample>? progress, CancellationToken token)
    {
        options.Validate();
        Target[] selected = targets.Take(501).ToArray();
        if (selected.Length is < 1 or > 500) throw new ArgumentException("Select 1–500 targets.");
        var start = DateTimeOffset.UtcNow;
        var results = new ConcurrentDictionary<int, Series>();
        using var pacing = new SemaphoreSlim(1);
        long lastLaunch = 0;
        try
        {
            await Parallel.ForEachAsync(Enumerable.Range(0, selected.Length),
                new ParallelOptions { MaxDegreeOfParallelism = options.Parallelism, CancellationToken = token },
                async (index, stop) =>
                {
                    Target target = selected[index];
                    var samples = new List<Sample>();
                    try
                    {
                        for (int i = 0; i < options.Count; i++)
                        {
                            if (i != 0) await Task.Delay(options.IntervalMs, stop);
                            await pacing.WaitAsync(stop);
                            try
                            {
                                if (lastLaunch != 0)
                                {
                                    var delay = TimeSpan.FromMilliseconds(125) - System.Diagnostics.Stopwatch.GetElapsedTime(lastLaunch);
                                    if (delay > TimeSpan.Zero) await Task.Delay(delay, stop);
                                }
                                lastLaunch = System.Diagnostics.Stopwatch.GetTimestamp();
                            }
                            finally { pacing.Release(); }
                            Sample sample = await probes.MeasureAsync(target, options, stop);
                            samples.Add(sample);
                            progress?.Invoke(target, sample);
                        }
                    }
                    finally
                    {
                        if (samples.Count != 0) results[index] = new(target, samples.ToArray());
                    }
                });
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        return new(Guid.NewGuid(), start, connection.Trim(), options, results.OrderBy(x => x.Key).Select(x => x.Value).ToArray());
    }
}
