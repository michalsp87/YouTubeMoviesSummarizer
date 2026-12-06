namespace YouTubeDigest;

public sealed record VideoInfo(
    string VideoId,
    string ChannelId,
    string ChannelTitle,
    string Title,
    DateTimeOffset Published,
    string Url,
    bool IsShort);

/// <summary>Wynik streszczenia. Tokeny są potrzebne do liczenia kosztów (0 dla darmowego Gemini).</summary>
public sealed record SummaryResult(
    int Importance,
    string Summary,
    string Reason,
    string Source,
    int InputTokens,
    int OutputTokens);

public enum TranscriptStatus { Ok, Unavailable, TransientError }

public sealed record TranscriptResult(TranscriptStatus Status, string? Text = null, string? Lang = null)
{
    public static TranscriptResult Unavailable() => new(TranscriptStatus.Unavailable);
    public static TranscriptResult Transient() => new(TranscriptStatus.TransientError);
}
