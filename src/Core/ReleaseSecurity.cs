using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Dee47.Benchmark;

public sealed record SignedEnvelope(string Payload, string Signature);
public sealed record ReleaseFile(string Name, long Size, string Sha256, string Kind, string? Sha1 = null);
public sealed record ReleasePolicy(int Schema, string App, string Channel, long Serial, DateTimeOffset Issued,
    DateTimeOffset Expires, string Version, string Notes, bool Withdrawn, ReleaseFile[] Files);
public sealed record AcceptedRelease(long Serial, string Digest);

public static partial class ReleaseSecurity
{
    public const string AppId = "dee47.NetworkBenchmark";
    public const long MaxFileBytes = 512 * 1024 * 1024;

    [GeneratedRegex(@"\A[0-9A-Za-z][0-9A-Za-z._-]{0,150}\z")]
    private static partial Regex Filename();
    [GeneratedRegex(@"\A(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(-[0-9A-Za-z-]+(\.[0-9A-Za-z-]+)*)?\z")]
    private static partial Regex Version();

    public static (ReleasePolicy Policy, AcceptedRelease Accepted) Verify(ReadOnlySpan<byte> bytes,
        ReadOnlySpan<byte> publicKey, string channel, DateTimeOffset now, AcceptedRelease? previous)
    {
        if (bytes.Length is 0 or > 256 * 1024) throw new InvalidDataException("Release metadata size is invalid.");
        var envelope = JsonSerializer.Deserialize<SignedEnvelope>(bytes, Data.Json)
            ?? throw new InvalidDataException("Missing release envelope.");
        byte[] payload = Convert.FromBase64String(envelope.Payload);
        byte[] signature = Convert.FromBase64String(envelope.Signature);
        using var verifier = ECDsa.Create();
        verifier.ImportSubjectPublicKeyInfo(publicKey, out int consumed);
        if (consumed != publicKey.Length || verifier.KeySize != 256 ||
            !verifier.VerifyData(payload, signature, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence))
            throw new CryptographicException("Release metadata signature is invalid.");
        var policy = JsonSerializer.Deserialize<ReleasePolicy>(payload, Data.Json)
            ?? throw new InvalidDataException("Missing release policy.");
        if (policy.Schema != 1 || policy.App != AppId || channel is not ("stable" or "beta") ||
            policy.Channel != channel || policy.Serial < 1 || policy.Issued > now.AddMinutes(10) ||
            policy.Expires <= now || policy.Expires <= policy.Issued || policy.Expires - policy.Issued > TimeSpan.FromDays(30) ||
            policy.Version is null || !Version().IsMatch(policy.Version) ||
            channel == "stable" && policy.Version.Contains('-') || policy.Notes is null || policy.Notes.Length > 20000 ||
            policy.Files is null || policy.Files.Length > 40)
            throw new InvalidDataException("Release policy is invalid or expired.");
        string digest = Convert.ToHexString(SHA256.HashData(payload));
        if (previous is not null && (policy.Serial < previous.Serial ||
            policy.Serial == previous.Serial && !string.Equals(digest, previous.Digest, StringComparison.Ordinal)))
            throw new CryptographicException("Release policy replay or conflict.");
        if ((policy.Withdrawn ? policy.Files.Length != 0 : policy.Files.Count(x => x?.Kind == "full") != 1) ||
            policy.Files.Any(f => f is null || f.Name is null || !Filename().IsMatch(f.Name) ||
                f.Size is < 1 or > MaxFileBytes || !IsHex(f.Sha256, 64) ||
                f.Kind is not ("full" or "delta" or "installer" or "portable" or "checksums") ||
                f.Kind is ("full" or "delta") && (!f.Name.EndsWith(".nupkg", StringComparison.OrdinalIgnoreCase) || !IsHex(f.Sha1, 40))) ||
            policy.Files.Select(x => x.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != policy.Files.Length)
            throw new InvalidDataException("Release asset list is invalid.");
        return (policy, new(policy.Serial, digest));
    }

    private static bool IsHex(string? value, int length) =>
        value?.Length == length && value.All(Uri.IsHexDigit);

    public static async Task VerifyFileAsync(string path, ReleaseFile expected, CancellationToken token)
    {
        await using var file = File.OpenRead(path);
        if (file.Length != expected.Size) throw new CryptographicException("Package size differs from signed metadata.");
        var digest = await SHA256.HashDataAsync(file, token);
        if (!CryptographicOperations.FixedTimeEquals(digest, Convert.FromHexString(expected.Sha256)))
            throw new CryptographicException("Package digest differs from signed metadata.");
    }
}
