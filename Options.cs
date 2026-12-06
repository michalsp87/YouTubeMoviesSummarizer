namespace YouTubeDigest;

/// <summary>Ustawienia działania (sekcja "Digest" w App Settings, np. Digest__ChannelIds).</summary>
public sealed class DigestOptions
{
    /// <summary>ID kanałów (UC...), oddzielone przecinkami.</summary>
    public string ChannelIds { get; set; } = "";

    /// <summary>Opis tego, co Cię interesuje – trafia do promptu i decyduje o ocenie istotności.</summary>
    public string Interests { get; set; } = "";

    /// <summary>Język streszczeń.</summary>
    public string Language { get; set; } = "polski";

    /// <summary>Od jakiej oceny (1–10) wysyłać powiadomienie.</summary>
    public int ImportanceThreshold { get; set; } = 7;

    /// <summary>Ile filmów maksymalnie przetworzyć w jednym uruchomieniu (ochrona przed timeoutem i kosztami).</summary>
    public int MaxVideosPerRun { get; set; } = 5;

    /// <summary>Transkrypcje dłuższe są obcinane. 250k znaków ≈ 70–85k tokenów, czyli poniżej progu 100k droższej stawki Haiku 5.5.</summary>
    public int MaxTranscriptChars { get; set; } = 250_000;

    public bool SkipShorts { get; set; } = true;

    /// <summary>Po tylu nieudanych próbach film jest oznaczany jako Failed i pomijany.</summary>
    public int MaxAttemptsPerVideo { get; set; } = 3;

    // --- Budżet Claude API ---
    public decimal MonthlyBudgetUsd { get; set; } = 2.00m;
    public decimal WarnAtFraction { get; set; } = 0.8m;

    // --- Claude ---
    public string ClaudeModel { get; set; } = "claude-haiku-5-5";
    public decimal ClaudeInputPricePerMTok { get; set; } = 0.10m;
    public decimal ClaudeOutputPricePerMTok { get; set; } = 0.50m;
    public int ClaudeMaxOutputTokens { get; set; } = 800;

    // --- Gemini (zapasowo, gdy brak transkrypcji) ---
    public string GeminiModel { get; set; } = "gemini-3.6-flash";

    /// <summary>"Telegram" albo "CallMeBot".</summary>
    public string Notifier { get; set; } = "Telegram";

    public IReadOnlyList<string> GetChannelIds() =>
        ChannelIds.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}

/// <summary>Klucze (sekcja "Secrets"). W Azure najlepiej jako referencje do Key Vault.</summary>
public sealed class SecretOptions
{
    public string AnthropicApiKey { get; set; } = "";
    public string SupadataApiKey { get; set; } = "";
    public string GeminiApiKey { get; set; } = "";
    public string TelegramBotToken { get; set; } = "";
    public string TelegramChatId { get; set; } = "";
    public string CallMeBotPhone { get; set; } = "";
    public string CallMeBotApiKey { get; set; } = "";
}
