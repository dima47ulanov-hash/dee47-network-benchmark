using System.Text.Json;

namespace Dee47.Benchmark;

public static class WebImport
{
    private sealed record WebTuning(int Version, int Count, int Timeout);
    private sealed record WebTarget(string Id, JsonElement Name, string Category, string Url, string Method,
        string Mode, bool Bust);
    private sealed record WebRow(WebTarget Target, WebSample[] Samples);
    private sealed record WebSample(string Kind, double? Ms, int? Status);
    private sealed record WebRun(Guid Id, DateTimeOffset Date, string? Name, WebTuning Tuning, WebRow[] Rows);

    public static Run[] ReadJson(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        using var root = JsonDocument.Parse(bytes);
        if (root.RootElement.ValueKind == JsonValueKind.Array)
            return root.Deserialize<Run[]>(Data.Json) ?? [];
        if (root.RootElement.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Expected a desktop or VPN Benchmark JSON export.");
        var web = root.Deserialize<WebRun>(Data.Json) ?? throw new InvalidDataException("Invalid web export.");
        if (web.Tuning is not { Version: 2 } || web.Rows is null || web.Rows.Length is < 1 or > 500)
            throw new InvalidDataException("Unsupported VPN Benchmark web measurement version.");
        var options = new ProbeOptions(web.Tuning.Count, web.Tuning.Timeout, 350, 3);
        options.Validate();
        var result = new Run(web.Id, web.Date, string.IsNullOrWhiteSpace(web.Name) ? "VPN Benchmark Web" : web.Name,
            options, web.Rows.Where(row => row?.Samples is { Length: > 0 }).Select(row => ConvertRow(row, web.Date)).ToArray(), "web-v2");
        Data.Validate(result);
        return [result];
    }

    private static Series ConvertRow(WebRow row, DateTimeOffset date)
    {
        WebTarget target = row.Target ?? throw new InvalidDataException("Missing web endpoint.");
        (string? en, string? ru) = target.Name.ValueKind switch
        {
            JsonValueKind.String => (target.Name.GetString(), null),
            JsonValueKind.Object => (Name("en"), Name("ru")),
            _ => (null, null)
        };
        if (target.Mode is not ("cors" or "no-cors" or "same-origin") || target.Url is null)
            throw new InvalidDataException("Invalid web endpoint mode.");
        var method = target.Method switch
        {
            "GET" => Method.HttpGet,
            "HEAD" => Method.HttpHead,
            _ => throw new InvalidDataException("Unsupported web request method.")
        };
        var endpoint = Probes.ParseHttpUri(new Uri(new Uri("https://dee47.ru/vpn-benchmark/"), target.Url).AbsoluteUri);
        var comparable = $"{target.Mode}:{target.Bust}";
        return new(new(target.Id, target.Category, en ?? ru ?? target.Id, endpoint.AbsoluteUri, method,
            NameRu: ru, Source: "https://dee47.ru/vpn-benchmark/", MeasurementMode: comparable),
            row.Samples.Select(s => s is not null && s.Kind is "ok" or "opaque"
                ? new Sample(date, s.Ms ?? throw new InvalidDataException("Web success has no timing."), s.Kind)
                : new Sample(date, null, s?.Kind == "http" ? $"HTTP {s.Status}" : s?.Kind ?? "error")).ToArray());

        string? Name(string language) => target.Name.TryGetProperty(language, out var item) &&
            item.ValueKind == JsonValueKind.String ? item.GetString() : null;
    }
}
