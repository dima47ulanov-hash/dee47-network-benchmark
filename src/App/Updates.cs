using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Velopack;
using Velopack.Logging;
using Velopack.Sources;

namespace Dee47.Benchmark.Desktop;

internal sealed class UpdateService(string channel) : IDisposable
{
    private const string Origin = "https://dee47.ru/windows-benchmark/";
    private const string GitHub = "https://github.com/dima47ulanov-hash/dee47-network-benchmark/releases/download/";
    private readonly HttpClient http = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        ConnectTimeout = TimeSpan.FromSeconds(8)
    }) { Timeout = Timeout.InfiniteTimeSpan };

    private string StatePath => Path.Combine(Data.Folder, $"update-{channel}.json");
    public UpdateManager? Manager { get; private set; }
    public UpdateInfo? Available { get; private set; }
    public ReleasePolicy? Policy { get; private set; }
    public string? Source { get; private set; }

    public async Task CheckAsync(CancellationToken token)
    {
        Available = null;
        Policy = null;
        Source = null;
        byte[] key = ReadPublicKey();
        var previous = Data.Read<AcceptedRelease>(StatePath);
        var endpoints = new[] { new Uri($"{Origin}feed/{channel}.json"), new Uri($"{GitHub}update-feeds/{channel}.json") };
        var verified = new List<(ReleasePolicy Policy, AcceptedRelease Accepted, Uri From)>();
        foreach (Uri endpoint in endpoints)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(12));
            try
            {
                using var response = await OpenAsync(endpoint, timeout.Token);
                await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
                using var memory = new MemoryStream();
                await CopyLimitedAsync(stream, memory, 256 * 1024, null, timeout.Token);
                var (policy, accepted) = ReleaseSecurity.Verify(memory.ToArray(), key, channel, DateTimeOffset.UtcNow, previous);
                verified.Add((policy, accepted, endpoint));
            }
            catch (Exception e) when (!token.IsCancellationRequested && e is
                (HttpRequestException or IOException or InvalidDataException or OperationCanceledException or CryptographicException or JsonException or FormatException or ArgumentException))
            {
                // A failed or untrusted source cannot supply an update.
            }
        }
        token.ThrowIfCancellationRequested();
        if (verified.Count == 0) throw new InvalidDataException("No trusted current update metadata.");
        var latest = verified.OrderByDescending(x => x.Accepted.Serial).First();
        if (verified.Any(x => x.Accepted.Serial == latest.Accepted.Serial && x.Accepted.Digest != latest.Accepted.Digest))
            throw new CryptographicException("Update sources disagree on the current signed release.");
        Data.Write(StatePath, latest.Accepted);
        Policy = latest.Policy;
        Source = latest.From.Host;
        if (Policy.Withdrawn) return;
        var source = new VerifiedSource(this, Policy, latest.From.Host == "github.com");
        Manager = new UpdateManager(source, new UpdateOptions { ExplicitChannel = channel, AllowVersionDowngrade = false });
        if (Manager.IsInstalled) Available = await Manager.CheckForUpdatesAsync();
    }

    public async Task DownloadAsync(Action<int> progress, CancellationToken token)
    {
        if (Manager is not { } manager || Available is not { } update || Policy is not { } policy)
            throw new InvalidOperationException("No verified update available.");
        var full = policy.Files.Single(x => x.Kind == "full");
        string path = Path.Combine(Velopack.Locators.VelopackLocator.Current.PackagesDir!, full.Name);
        if (File.Exists(path))
        {
            try { await ReleaseSecurity.VerifyFileAsync(path, full, token); }
            catch (CryptographicException) { File.Delete(path); }
        }
        await manager.DownloadUpdatesAsync(update, progress, token);
        try { await ReleaseSecurity.VerifyFileAsync(path, full, token); }
        catch (CryptographicException) when (update.DeltasToTarget.Length != 0)
        {
            // Delta reconstruction must result in the exact signed full package.
            File.Delete(path);
            await manager.DownloadUpdatesAsync(new UpdateInfo(update.TargetFullRelease, false, null, []), progress, token);
            await ReleaseSecurity.VerifyFileAsync(path, full, token);
        }
    }

    public async Task<string?> ReadyPackageAsync(CancellationToken token)
    {
        if (Available is null || Policy is not { } policy) return null;
        var full = policy.Files.Single(x => x.Kind == "full");
        string path = Path.Combine(Velopack.Locators.VelopackLocator.Current.PackagesDir!, full.Name);
        if (!File.Exists(path)) return null;
        try { await ReleaseSecurity.VerifyFileAsync(path, full, token); }
        catch (Exception e) when (e is IOException or CryptographicException) { return null; }
        return full.Name;
    }

    public async Task ApplyAsync(string downloadedName, CancellationToken token)
    {
        // Recheck authorisation in case the update was withdrawn after downloading.
        await CheckAsync(token);
        if (Manager is not { } manager || Available is not { } update || Policy is not { } policy ||
            !string.Equals(update.TargetFullRelease.FileName, downloadedName, StringComparison.Ordinal))
            throw new InvalidOperationException("The downloaded update is no longer offered.");
        var file = policy.Files.Single(x => x.Kind == "full");
        await ReleaseSecurity.VerifyFileAsync(Path.Combine(Velopack.Locators.VelopackLocator.Current.PackagesDir!, file.Name), file, token);
        token.ThrowIfCancellationRequested();
        manager.ApplyUpdatesAndRestart(update.TargetFullRelease, Program.RestartArguments);
    }

    private static byte[] ReadPublicKey()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Dee47.ReleasePublicKey");
        if (stream is null) throw new InvalidOperationException("This build has no trusted release key.");
        using var bytes = new MemoryStream();
        stream.CopyTo(bytes);
        return bytes.ToArray();
    }

    private async Task<HttpResponseMessage> OpenAsync(Uri uri, CancellationToken token)
    {
        for (int attempt = 0; attempt < 5; attempt++)
        {
            if (uri.Scheme != "https" || uri.UserInfo.Length != 0 ||
                uri.Host is not ("dee47.ru" or "github.com" or "release-assets.githubusercontent.com" or "objects.githubusercontent.com"))
                throw new HttpRequestException("Untrusted update host.");
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.CacheControl = new() { NoCache = true };
            request.Headers.UserAgent.ParseAdd("dee47-network-benchmark");
            var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
            int code = (int)response.StatusCode;
            if (code is >= 300 and < 400 && response.Headers.Location is { } location)
            {
                uri = new Uri(uri, location);
                response.Dispose();
                continue;
            }
            if (response.IsSuccessStatusCode) return response;
            response.Dispose();
            throw new HttpRequestException($"Update source returned HTTP {code}.");
        }
        throw new HttpRequestException("Too many update redirects.");
    }

    private static async Task CopyLimitedAsync(Stream input, Stream output, long limit, Action<long>? progress,
        CancellationToken token)
    {
        var buffer = new byte[65536];
        long total = 0;
        int length;
        while ((length = await input.ReadAsync(buffer, token)) != 0)
        {
            total += length;
            if (total > limit) throw new InvalidDataException("Update body exceeds the allowed size.");
            await output.WriteAsync(buffer.AsMemory(0, length), token);
            progress?.Invoke(total);
        }
    }

    private sealed class VerifiedSource(UpdateService service, ReleasePolicy policy, bool githubFirst) : IUpdateSource
    {
        public Task<VelopackAssetFeed> GetReleaseFeed(IVelopackLogger logger, string? appId,
            string channel, Guid? stagingId = null, VelopackAsset? latestLocalRelease = null)
        {
            if (channel != policy.Channel || appId != ReleaseSecurity.AppId)
                throw new InvalidDataException("Unexpected update channel or package ID.");
            return Task.FromResult(new VelopackAssetFeed
            {
                Assets = policy.Files.Where(f => f.Kind is "full" or "delta").Select(f => new VelopackAsset
                {
                    PackageId = ReleaseSecurity.AppId,
                    Version = SemanticVersion.Parse(policy.Version),
                    Type = f.Kind == "full" ? VelopackAssetType.Full : VelopackAssetType.Delta,
                    FileName = f.Name, Size = f.Size, SHA256 = f.Sha256, SHA1 = f.Sha1!, NotesMarkdown = policy.Notes
                }).ToArray()
            });
        }

        public async Task DownloadReleaseEntry(IVelopackLogger logger, VelopackAsset release, string localFile,
            Action<int> progress, CancellationToken token)
        {
            var file = policy.Files.Single(x => x.Name == release.FileName && x.Kind is "full" or "delta");
            string versionTag = "v" + policy.Version;
            var server = new Uri($"{Origin}versions/{versionTag}/{file.Name}");
            var github = new Uri($"{GitHub}{versionTag}/{file.Name}");
            foreach (Uri uri in githubFirst ? new[] { github, server } : new[] { server, github })
            {
                string temporary = localFile + "." + Guid.NewGuid().ToString("N") + ".unverified";
                try
                {
                    using var response = await service.OpenAsync(uri, token);
                    await using var input = await response.Content.ReadAsStreamAsync(token);
                    await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                        65536, FileOptions.Asynchronous))
                    {
                        await CopyLimitedAsync(input, output, file.Size, total => progress((int)(total * 100 / file.Size)), token);
                    }
                    await ReleaseSecurity.VerifyFileAsync(temporary, file, token);
                    File.Move(temporary, localFile, overwrite: true);
                    return;
                }
                catch (Exception e) when (!token.IsCancellationRequested && e is
                    (HttpRequestException or IOException or InvalidDataException or CryptographicException)) { }
                finally { File.Delete(temporary); }
            }
            throw new CryptographicException("No source supplied the signed package bytes.");
        }
    }

    public void Dispose() => http.Dispose();
}
