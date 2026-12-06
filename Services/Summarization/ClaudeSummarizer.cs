using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace YouTubeDigest.Services.Summarization;

/// <summary>Streszczenie transkrypcji przez Claude Messages API (POST https://api.anthropic.com/v1/messages).</summary>
public sealed class ClaudeSummarizer(
    HttpClient http,
    IOptions<DigestOptions> options,
    IOptions<SecretOptions> secrets)
{
    private readonly DigestOptions _o = options.Value;

    public bool IsConfigured => !string.IsNullOrWhiteSpace(secrets.Value.AnthropicApiKey);

    public async Task<SummaryResult> SummarizeAsync(VideoInfo video, string transcript, bool truncated, CancellationToken ct)
    {
        var body = new
        {
            model = _o.ClaudeModel,
            max_tokens = _o.ClaudeMaxOutputTokens,
            system = PromptBuilder.SystemPrompt(_o),
            messages = new[]
            {
                new { role = "user", content = PromptBuilder.UserPromptForTranscript(video, transcript, truncated) }
            }
        };

        using var request = new HttpRequestMessage(HttpMethod.Post, "v1/messages")
        {
            Content = JsonContent.Create(body)
        };
        request.Headers.Add("x-api-key", secrets.Value.AnthropicApiKey);
        request.Headers.Add("anthropic-version", "2023-06-01");

        using var response = await http.SendAsync(request, ct);
        var raw = await response.Content.ReadAsStringAsync(ct);

        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException(
                $"Claude API {(int)response.StatusCode}: {(raw.Length > 500 ? raw[..500] : raw)}",
                null, response.StatusCode);

        using var doc = JsonDocument.Parse(raw);
        var root = doc.RootElement;

        var text = string.Concat(root.GetProperty("content").EnumerateArray()
            .Where(b => b.GetProperty("type").GetString() == "text")
            .Select(b => b.GetProperty("text").GetString()));

        var usage = root.GetProperty("usage");
        var inputTokens = usage.GetProperty("input_tokens").GetInt32();
        var outputTokens = usage.GetProperty("output_tokens").GetInt32();

        var (importance, summary, reason) = PromptBuilder.ParseResult(text);
        return new SummaryResult(importance, summary, reason, $"Claude ({_o.ClaudeModel})", inputTokens, outputTokens);
    }

    /// <summary>Długość promptu w znakach – do szacowania kosztu przed wywołaniem.</summary>
    public int PromptChars(VideoInfo video, string transcript, bool truncated) =>
        PromptBuilder.SystemPrompt(_o).Length + PromptBuilder.UserPromptForTranscript(video, transcript, truncated).Length;
}
