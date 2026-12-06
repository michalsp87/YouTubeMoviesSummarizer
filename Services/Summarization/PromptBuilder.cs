using System.Text.Json;
using System.Text.RegularExpressions;

namespace YouTubeDigest.Services.Summarization;

/// <summary>Wspólny prompt i parsowanie odpowiedzi dla Claude i Gemini.</summary>
public static partial class PromptBuilder
{
    public static string SystemPrompt(DigestOptions o) => $"""
        Jesteś asystentem, który streszcza filmy z YouTube dla jednej osoby i ocenia, czy warto jej o nich powiedzieć.
        Zainteresowania tej osoby: {(string.IsNullOrWhiteSpace(o.Interests) ? "ogólnie technologia i rozwój zawodowy" : o.Interests)}.

        Oceń istotność filmu dla tej osoby w skali 1–10:
        - 9–10: przełomowa informacja, ważna zmiana, coś, co warto obejrzeć od razu,
        - 7–8: konkretna, nowa i przydatna wiedza w obszarze zainteresowań,
        - 4–6: ciekawe, ale bez pilności lub poza głównymi zainteresowaniami,
        - 1–3: powtórka, clickbait, reklama, treść bez nowej wartości.
        Bądź surowy – większość filmów nie zasługuje na więcej niż 6.

        Odpowiedz WYŁĄCZNIE obiektem JSON, bez komentarzy i bez bloków kodu:
        {"{"}"importance": <liczba 1-10>, "summary": "<streszczenie: 3–6 zwięzłych punktów, każdy od nowej linii zaczynającej się od '• '>", "reason": "<jedno zdanie: dlaczego taka ocena>"{"}"}
        Język odpowiedzi: {o.Language} (niezależnie od języka filmu).
        """;

    public static string UserPromptForTranscript(VideoInfo v, string transcript, bool truncated) => $"""
        Kanał: {v.ChannelTitle}
        Tytuł: {v.Title}
        Opublikowano: {v.Published:yyyy-MM-dd}
        {(truncated ? "Uwaga: transkrypcja została obcięta z powodu długości.\n" : "")}
        <transkrypcja>
        {transcript}
        </transkrypcja>
        """;

    public static string UserPromptForVideo(VideoInfo v) => $"""
        Kanał: {v.ChannelTitle}
        Tytuł: {v.Title}
        Opublikowano: {v.Published:yyyy-MM-dd}
        Obejrzyj załączony film i przygotuj odpowiedź zgodnie z instrukcją.
        """;

    /// <summary>Wyciąga JSON nawet jeśli model owinął go w ```json ... ``` albo dodał tekst.</summary>
    public static (int Importance, string Summary, string Reason) ParseResult(string modelText)
    {
        var match = JsonObjectRegex().Match(modelText);
        if (!match.Success)
            throw new FormatException($"Model nie zwrócił JSON-a: {Shorten(modelText)}");

        using var doc = JsonDocument.Parse(match.Value);
        var root = doc.RootElement;

        var importance = root.TryGetProperty("importance", out var i)
            ? i.ValueKind == JsonValueKind.Number ? i.GetInt32() : int.Parse(i.GetString() ?? "0")
            : 0;
        var summary = root.TryGetProperty("summary", out var s) ? s.GetString() ?? "" : "";
        var reason = root.TryGetProperty("reason", out var r) ? r.GetString() ?? "" : "";

        return (Math.Clamp(importance, 1, 10), summary.Trim(), reason.Trim());
    }

    private static string Shorten(string s) => s.Length <= 200 ? s : s[..200] + "…";

    [GeneratedRegex(@"\{[\s\S]*\}")]
    private static partial Regex JsonObjectRegex();
}
