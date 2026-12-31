using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;

namespace Dee47.Benchmark;

public sealed record TransferEndpoints(string Download, string Upload, string Latency);
public sealed record TransferResult(double DownloadMbps, double UploadMbps,
    double? IdleMs, double? DownloadLoadedMs, double? UploadLoadedMs, int IdleSamples, int DownSamples, int UpSamples);

public static class Throughput
{
    private const int Bytes = 12 * 1024 * 1024;
    private const int Streams = 2;

    public static async Task<TransferResult> RunAsync(TransferEndpoints endpoints, bool loadedLatency,
        Action<string> status, CancellationToken token)
    {
        Uri down = Probes.ParseHttpUri(endpoints.Download);
        Uri up = Probes.ParseHttpUri(endpoints.Upload);
        Uri latency = Probes.ParseHttpUri(endpoints.Latency);
        if (down.Scheme != "https" || up.Scheme != "https" || latency.Scheme != "https")
            throw new ArgumentException("Throughput endpoints require HTTPS.");
        using var traffic = Client();
        using var timing = Client();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromMinutes(2));
        CancellationToken stop = deadline.Token;
        var idle = new List<double>();
        var download = new List<double>();
        var upload = new List<double>();

        async Task SampleAsync(List<double> result, int count, CancellationToken sampling)
        {
            for (int i = 0; i < count; i++)
            {
                using var attempt = CancellationTokenSource.CreateLinkedTokenSource(sampling);
                attempt.CancelAfter(TimeSpan.FromSeconds(2));
                try
                {
                    var watch = Stopwatch.StartNew();
                    using var response = await SendAsync(timing, HttpMethod.Get, latency, null, attempt.Token);
                    if (response.IsSuccessStatusCode)
                    {
                        await response.Content.CopyToAsync(Stream.Null, attempt.Token);
                        result.Add(watch.Elapsed.TotalMilliseconds);
                    }
                }
                catch (HttpRequestException) when (!sampling.IsCancellationRequested) { }
                catch (OperationCanceledException) when (!sampling.IsCancellationRequested) { }
                await Task.Delay(250, sampling);
            }
        }

        async Task<double> PhaseAsync(bool isUpload, List<double> samples)
        {
            status(isUpload ? "upload" : "download");
            var watch = Stopwatch.StartNew();
            using var sampling = CancellationTokenSource.CreateLinkedTokenSource(stop);
            async Task<long> TransferAsync()
            {
                using var content = isUpload ? new ByteArrayContent(new byte[Bytes]) : null;
                if (content is not null) content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
                using var response = await SendAsync(traffic, isUpload ? HttpMethod.Post : HttpMethod.Get,
                    isUpload ? up : down, content, stop);
                response.EnsureSuccessStatusCode();
                if (isUpload) return Bytes;
                await using var stream = await response.Content.ReadAsStreamAsync(stop);
                byte[] buffer = new byte[65536];
                long total = 0;
                int read;
                while ((read = await stream.ReadAsync(buffer, stop)) != 0)
                {
                    total += read;
                    if (total > Bytes) throw new InvalidDataException("Download exceeds configured size.");
                }
                if (total != Bytes) throw new InvalidDataException("Endpoint returned a different byte count.");
                return total;
            }
            var load = Task.WhenAll(Enumerable.Range(0, Streams).Select(_ => TransferAsync()));
            var samplingTask = loadedLatency && !load.IsCompleted ? SampleAsync(samples, 120, sampling.Token) : Task.CompletedTask;
            try
            {
                long[] bytes = await load;
                return bytes.Sum() * 8 / (watch.Elapsed.TotalSeconds * 1_000_000);
            }
            finally
            {
                await sampling.CancelAsync();
                try { await samplingTask; }
                catch (OperationCanceledException) when (sampling.IsCancellationRequested) { }
            }
        }

        if (loadedLatency)
        {
            status("idle");
            await SampleAsync(idle, 8, stop);
        }
        var downRate = await PhaseAsync(false, download);
        var upRate = await PhaseAsync(true, upload);
        return new(downRate, upRate, Median(idle), Median(download), Median(upload), idle.Count, download.Count, upload.Count);
    }

    private static double? Median(List<double> samples) => samples.Count >= 3
        ? Metrics.Percentile(samples.Order().ToArray(), 0.5) : null;

    private static HttpClient Client() => new(new SocketsHttpHandler
    {
        UseCookies = false, AllowAutoRedirect = false, AutomaticDecompression = DecompressionMethods.None
    }) { Timeout = Timeout.InfiniteTimeSpan };

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, HttpMethod method, Uri uri,
        HttpContent? content, CancellationToken token)
    {
        using var request = new HttpRequestMessage(method, uri) { Content = content };
        request.Headers.CacheControl = new() { NoCache = true, NoStore = true };
        return await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
    }
}
