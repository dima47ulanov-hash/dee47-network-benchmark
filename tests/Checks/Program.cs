using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dee47.Benchmark;

using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(35));
CancellationToken token = limit.Token;
using var probes = new Probes();
var start = DateTimeOffset.UtcNow;
var options = new ProbeOptions(4, 800, 250, 1);
var target = new Target("fixture", "tests", "Loopback", "127.0.0.1", Method.Icmp);
var series = new Series(target, [new(start, 1, ""), new(start, 3, ""), new(start, null, "timeout", true), new(start, 8, "")]);
var metrics = Metrics.From(series);
Check(metrics.Median == 3 && Math.Abs(metrics.P95!.Value - 7.5) < 0.00001 && metrics.Jitter == 2 &&
    metrics.EchoMissPercent == 25 && metrics.FailurePercent == 25, "statistics preserve gaps and echo loss");
Check(Metrics.From(new(target with { Method = Method.HttpGet }, [new(start, null, "HTTP 403")])).EchoMissPercent is null,
    "HTTP failure does not become packet loss");

var first = new Run(Guid.NewGuid(), start, "=A1", options, [series]);
var second = first with { Id = Guid.NewGuid(), Connection = "VPN", Series = [series with
    { Samples = [new(start, 2, ""), new(start, 3, ""), new(start, 5, ""), new(start, 6, "")] }] };
var comparable = Compare.Runs([first, second], new Dictionary<string, double>());
Check(comparable.Length == 2 && comparable[1].DeltaMs == 1, "comparison calculates median delta");
Check(Compare.Runs([first, second with { Options = options with { TimeoutMs = 900 } }],
    new Dictionary<string, double>()).Length == 0, "comparison rejects different timeouts");

string folder = Path.Combine(Path.GetTempPath(), "dee47-checks-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(folder);
try
{
    var csv = Data.ExportCsv([first, second]);
    Check(csv.Contains("'=A1"), "CSV escapes spreadsheet formulas");
    string csvPath = Path.Combine(folder, "history.csv");
    File.WriteAllText(csvPath, csv);
    Run[] imported = Data.ImportCsv(csvPath);
    Check(imported.Length == 2 && imported[0].Connection == first.Connection && imported[0].Series[0].Samples.SequenceEqual(series.Samples),
        "CSV raw samples round trip");
    var jsonPath = Path.Combine(folder, "history.json");
    Data.Write(jsonPath, imported);
    Check(Data.Read<Run[]>(jsonPath)!.Length == 2, "atomic JSON writes");
    Check(Data.MergeRuns(imported, imported).Length == 2, "duplicate history identifiers are deduplicated");
    File.WriteAllText(jsonPath, """
        {"id":"d5bd7637-3453-40c3-9836-478f73df73cf","date":"2026-01-01T12:00:00Z","name":"Web",
         "tuning":{"version":2,"count":1,"timeout":2500},"ip":"omitted-by-import",
         "rows":[{"target":{"id":"dee47","name":{"en":"dee47","ru":"dee47"},"category":"own",
            "url":"/vpn-benchmark/probe.txt","method":"HEAD","mode":"same-origin","bust":true},
            "samples":[{"kind":"opaque","ms":55.5}]}]}
        """);
    var web = WebImport.ReadJson(jsonPath).Single();
    Check(web.Origin == "web-v2" && web.Series[0].Samples[0].Ms == 55.5 &&
        web.Series[0].Target.Endpoint == "https://dee47.ru/vpn-benchmark/probe.txt" &&
        !JsonSerializer.Serialize(web).Contains("omitted-by-import"), "web import preserves method and discards public IP");
    Check(Compare.Runs([web, web with { Origin = "desktop-v1" }], new Dictionary<string, double>()).Length == 0,
        "web and desktop observations are not ranked together");

    using var listener = new TcpListener(IPAddress.Loopback, 0);
    listener.Start();
    int port = ((IPEndPoint)listener.LocalEndpoint).Port;
    var request = target with { Port = port, Method = Method.Tcp };
    var result = await probes.MeasureAsync(request, options, token);
    Check(result.Ms.HasValue, "TCP handshake on loopback");
    using var connection = await listener.AcceptTcpClientAsync(token);

    async Task ReplyHttp()
    {
        using var accept = await listener.AcceptTcpClientAsync(token);
        using var input = new StreamReader(accept.GetStream(), Encoding.ASCII, leaveOpen: true);
        string? requestLine = await input.ReadLineAsync(token);
        Check(requestLine?.StartsWith("HEAD ", StringComparison.Ordinal) == true, "HEAD request method");
        while (await input.ReadLineAsync(token) is { Length: > 0 }) { }
        await accept.GetStream().WriteAsync("HTTP/1.1 204 No Content\r\nConnection: close\r\n\r\n"u8.ToArray(), token);
    }
    Task server = ReplyHttp();
    var http = await probes.MeasureAsync(target with { Method = Method.HttpHead, Endpoint = $"http://127.0.0.1:{port}/" }, options, token);
    await server;
    Check(http.Ms.HasValue && http.Detail == "HTTP 204", "HTTP headers measured against local server");
    var dns = await probes.MeasureAsync(target with { Method = Method.Dns, Endpoint = "localhost" }, options, token);
    Check(dns.Ms.HasValue, "system DNS resolver");

    using var udp = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
    int udpPort = ((IPEndPoint)udp.Client.LocalEndPoint!).Port;
    async Task ReplyUdp()
    {
        var datagram = await udp.ReceiveAsync(token);
        await udp.SendAsync(new byte[24], datagram.RemoteEndPoint, token);
        await Task.Delay(45, token);
        await udp.SendAsync(datagram.Buffer, datagram.RemoteEndPoint, token);
    }
    var echo = target with { Method = Method.UdpEcho, Category = "approved-echo", Port = udpPort };
    Task responder = ReplyUdp();
    var reply = await probes.MeasureAsync(echo, options, token);
    await responder;
    Check(reply.Ms >= 40, "UDP ignores incorrect echo and times matching response");
    var missing = await probes.MeasureAsync(echo, options, token);
    Check(missing.Ms is null && missing.EchoMiss, "successful send with no echo counts as echo miss");
    var refused = await probes.MeasureAsync(echo with { Category = "games" }, options, token);
    Check(refused.Detail == "udp_requires_approved_echo", "arbitrary game endpoint is refused for UDP echo");

    using var cancelled = new CancellationTokenSource();
    var partial = await new Runner(probes).RunAsync([target with { Method = Method.Dns, Endpoint = "localhost" }],
        options, "partial", (_, _) => cancelled.Cancel(), cancelled.Token);
    Check(partial.Series.Single().Samples.Length == 1, "cancellation keeps completed samples");

    using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    DateTimeOffset now = DateTimeOffset.UtcNow;
    byte[] package = [4, 6, 8];
    var full = new ReleaseFile("dee47-full.nupkg", package.Length, Convert.ToHexString(SHA256.HashData(package)), "full",
        Convert.ToHexString(SHA1.HashData(package)));
    var policy = new ReleasePolicy(1, ReleaseSecurity.AppId, "stable", 12, now.AddMinutes(-1), now.AddDays(1),
        "0.1.1", "Fixture", false, [full]);
    byte[] Sign(ReleasePolicy value)
    {
        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(value, Data.Json);
        byte[] sig = key.SignData(payload, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        return JsonSerializer.SerializeToUtf8Bytes(new SignedEnvelope(Convert.ToBase64String(payload), Convert.ToBase64String(sig)), Data.Json);
    }
    byte[] publicKey = key.ExportSubjectPublicKeyInfo();
    var verified = ReleaseSecurity.Verify(Sign(policy), publicKey, "stable", now, null);
    Check(verified.Policy.Version == "0.1.1", "signed update policy");
    var fake = JsonSerializer.Deserialize<SignedEnvelope>(Sign(policy), Data.Json)! with { Signature = Convert.ToBase64String(new byte[64]) };
    Reject(() => ReleaseSecurity.Verify(JsonSerializer.SerializeToUtf8Bytes(fake, Data.Json), publicKey, "stable", now, null), "unsigned manifest");
    Reject(() => ReleaseSecurity.Verify(Sign(policy with { Serial = 11 }), publicKey, "stable", now, verified.Accepted), "rollback");
    Reject(() => ReleaseSecurity.Verify(Sign(policy with { Expires = now }), publicKey, "stable", now, null), "expired manifest");
    Reject(() => ReleaseSecurity.Verify(Sign(policy with { Channel = "beta" }), publicKey, "stable", now, null), "stable rejects beta metadata");
    Reject(() => ReleaseSecurity.Verify(Sign(policy with { Notes = "conflicting" }), publicKey, "stable", now, verified.Accepted), "same-serial conflict");
    Reject(() => ReleaseSecurity.Verify(Sign(policy with { Files = [full with { Name = "../escape.nupkg" }] }),
        publicKey, "stable", now, null), "unsafe package filename");
    var file = Path.Combine(folder, full.Name);
    File.WriteAllBytes(file, package);
    await ReleaseSecurity.VerifyFileAsync(file, full, token);
    File.WriteAllBytes(file, [4, 0, 8]);
    try { await ReleaseSecurity.VerifyFileAsync(file, full, token); throw new Exception("Corrupt package accepted"); }
    catch (CryptographicException) { Console.WriteLine("PASS corrupt package rejected"); }
}
finally { Directory.Delete(folder, recursive: true); }

static void Check(bool success, string test)
{
    if (!success) throw new Exception("FAIL " + test);
    Console.WriteLine("PASS " + test);
}
static void Reject(Action run, string test)
{
    try { run(); }
    catch (Exception e) when (e is CryptographicException or InvalidDataException)
    {
        Console.WriteLine("PASS " + test + " rejected");
        return;
    }
    throw new Exception("FAIL " + test + " accepted");
}
