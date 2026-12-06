using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace YouTubeDigest.Services.Transcripts;

public interface ITranscriptProvider
{
    string Name { get; }
    Task<TranscriptResult> GetTranscriptAsync(VideoInfo video, CancellationToken ct);
}

/// <summary>
/// Supadata: GET https://api.supadata.ai/v1/transcript?url=...&text=true&mode=native
/// mode=native → tylko istniejące napisy (1 kredyt), bez drogiego generowania AI (2 kredyty/min).
/// 206 = brak napisów, 404/403 = film niedostępny, 5xx = błąd przejściowy (niepłatny).
/// </summary>
public sealed class SupadataTranscriptProvider(
    HttpClient http,
    IOptions<SecretOptions> secrets,
    ILogger<SupadataTranscriptProvider> log) : ITranscriptProvider
{
    public string Name => "Supadata";

    public async Task<TranscriptResult> GetTranscriptAsync(VideoInfo video, CancellationToken ct)
    {
        var apiKey = secrets.Value.SupadataApiKey;
        if (string.IsNullOrWhiteSpace(apiKey))
            return TranscriptResult.Unavailable();

        var url = $"v1/transcript?url={Uri.EscapeDataString(video.Url)}&text=true&mode=native";
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Add("x-api-key", apiKey);

        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, ct);
        }
        // HttpRequestException, timeout Polly (TimeoutRejectedException), otwarty circuit breaker (BrokenCircuitException)…
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            log.LogWarning(ex, "Supadata niedostępna dla {VideoId}", video.VideoId);
            return TranscriptResult.Transient();
        }

        using (response)
        {
            switch (response.StatusCode)
            {
                case HttpStatusCode.PartialContent:          // 206 – brak napisów
                case HttpStatusCode.NotFound:
                case HttpStatusCode.Forbidden:
                    log.LogInformation("Brak transkrypcji ({Status}) dla {VideoId}", (int)response.StatusCode, video.VideoId);
                    return TranscriptResult.Unavailable();

                case HttpStatusCode.Accepted:                // 202 – zadanie asynchroniczne (przy native nie powinno wystąpić)
                    log.LogInformation("Supadata zwróciła zadanie asynchroniczne dla {VideoId} – spróbuję w kolejnym przebiegu", video.VideoId);
                    return TranscriptResult.Transient();
            }

            if (!response.IsSuccessStatusCode)
            {
                var body = await response.Content.ReadAsStringAsync(ct);
                log.LogWarning("Supadata {Status} dla {VideoId}: {Body}", (int)response.StatusCode, video.VideoId, Truncate(body, 300));
                return (int)response.StatusCode >= 500 || response.StatusCode == HttpStatusCode.TooManyRequests
                    ? TranscriptResult.Transient()
                    : TranscriptResult.Unavailable();
            }

            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            using var json = await JsonDocument.ParseAsync(stream, cancellationToken: ct);

            var content = json.RootElement.TryGetProperty("content", out var c) && c.ValueKind == JsonValueKind.String
                ? c.GetString()
                : null;
            var lang = json.RootElement.TryGetProperty("lang", out var l) ? l.GetString() : null;

            return string.IsNullOrWhiteSpace(content)
                ? TranscriptResult.Unavailable()
                : new TranscriptResult(TranscriptStatus.Ok, content, lang);
        }
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max];
}
