using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace YouTubeDigest.Services.Summarization;

/// <summary>
/// Zapasowa ścieżka, gdy nie ma transkrypcji: Gemini dostaje sam link do filmu i ogląda go po stronie Google.
/// Działa tylko dla filmów publicznych. Darmowy plan: limit ok. 8 h wideo z YouTube dziennie.
/// Koszt nie jest liczony do budżetu Claude (przy darmowym planie wynosi 0).
/// </summary>
public sealed class GeminiVideoSummarizer(
    HttpClient http,
    IOptions<DigestOptions> options,
    IOptions<SecretOptions> secrets)
{
    private readonly DigestOptions _o = options.Value;

    public bool IsConfigured => !string.IsNullOrWhiteSpace(secrets.Value.GeminiApiKey);

    public async Task<SummaryResult> SummarizeAsync(VideoInfo video, CancellationToken ct)
    {
        var body = new
        {
            system_instruction = new { parts = new[] { new { text = PromptBuilder.SystemPrompt(_o) } } },
            contents = new[]
            {
                new
                {
                    parts = new object[]
                    {
                        new { file_data = new { file_uri = video.Url } },
                        new { text = PromptBuilder.UserPromptForVideo(video) }
                    }
                }
            },
            generationConfig = new { responseMimeType = "application/json" }
        };

        using var request = new HttpRequestMessage(HttpMethod.Post, $"v1beta/models/{_o.GeminiModel}:generateContent")
        {
            Content = JsonContent.Create(body)
        };
        request.Headers.Add("x-goog-api-key", secrets.Value.GeminiApiKey);

        using var response = await http.SendAsync(request, ct);
        var raw = await response.Content.ReadAsStringAsync(ct);

        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException(
                $"Gemini API {(int)response.StatusCode}: {(raw.Length > 500 ? raw[..500] : raw)}",
                null, response.StatusCode);

        using var doc = JsonDocument.Parse(raw);
        var text = string.Concat(doc.RootElement
            .GetProperty("candidates")[0]
            .GetProperty("content")
            .GetProperty("parts")
            .EnumerateArray()
            .Where(p => p.TryGetProperty("text", out _))
            .Select(p => p.GetProperty("text").GetString()));

        var (importance, summary, reason) = PromptBuilder.ParseResult(text);
        return new SummaryResult(importance, summary, reason, $"Gemini ({_o.GeminiModel}, wideo)", 0, 0);
    }
}
