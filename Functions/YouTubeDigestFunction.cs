using System.Text;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using YouTubeDigest.Services;
using YouTubeDigest.Services.Notifications;
using YouTubeDigest.Services.Summarization;
using YouTubeDigest.Services.Transcripts;

namespace YouTubeDigest.Functions;

/// <summary>
/// Co godzinę (DigestSchedule): RSS kanałów → nowe filmy → transkrypcja (Supadata) → streszczenie i ocena (Claude)
/// → powiadomienie, jeśli ocena ≥ progu. Gdy brak transkrypcji: zapasowo Gemini z linkiem do filmu.
/// </summary>
public sealed class YouTubeDigestFunction(
    RssFeedReader rss,
    StateStore store,
    ITranscriptProvider transcripts,
    ClaudeSummarizer claude,
    GeminiVideoSummarizer gemini,
    BudgetGuard budget,
    INotifier notifier,
    IOptions<DigestOptions> options,
    ILogger<YouTubeDigestFunction> log)
{
    private readonly DigestOptions _o = options.Value;

    [Function(nameof(YouTubeDigestFunction))]
    public async Task Run([TimerTrigger("%DigestSchedule%")] TimerInfo timer, CancellationToken ct)
    {
        await store.EnsureCreatedAsync(ct);

        var channels = _o.GetChannelIds();
        if (channels.Count == 0)
        {
            log.LogWarning("Brak kanałów w Digest__ChannelIds – nic do zrobienia.");
            return;
        }

        var candidates = new List<(VideoInfo Video, VideoEntity State)>();

        foreach (var channelId in channels)
        {
            try
            {
                candidates.AddRange(await CollectNewVideosAsync(channelId, ct));
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                log.LogError(ex, "Nie udało się odczytać RSS kanału {ChannelId}", channelId);
            }
        }

        var toProcess = candidates
            .OrderBy(c => c.Video.Published)        // najpierw najstarsze, żeby nic nie utknęło
            .Take(_o.MaxVideosPerRun)
            .ToList();

        log.LogInformation("Nowych filmów: {Count}, przetwarzam teraz: {Now}", candidates.Count, toProcess.Count);

        foreach (var (video, state) in toProcess)
        {
            if (ct.IsCancellationRequested) break;
            await ProcessVideoAsync(video, state, ct);
        }
    }

    /// <summary>
    /// Zwraca filmy do przetworzenia. Przy pierwszym kontakcie z kanałem oznacza wszystko z RSS jako "Seeded",
    /// żeby nie dostać od razu 15 powiadomień o starych filmach.
    /// </summary>
    private async Task<List<(VideoInfo, VideoEntity)>> CollectNewVideosAsync(string channelId, CancellationToken ct)
    {
        var videos = await rss.GetLatestAsync(channelId, ct);
        var result = new List<(VideoInfo, VideoEntity)>();

        if (!await store.IsChannelSeededAsync(channelId, ct))
        {
            foreach (var v in videos)
                await store.UpsertVideoAsync(NewEntity(v, VideoStatus.Seeded), ct);

            log.LogInformation("Kanał {ChannelId} dodany – zapamiętano {Count} istniejących filmów bez streszczania.",
                channelId, videos.Count);
            return result;
        }

        foreach (var v in videos)
        {
            var state = await store.GetVideoAsync(channelId, v.VideoId, ct);

            if (state is null)
            {
                if (_o.SkipShorts && v.IsShort)
                {
                    await store.UpsertVideoAsync(NewEntity(v, VideoStatus.Skipped), ct);
                    continue;
                }
                state = NewEntity(v, VideoStatus.Pending);
            }

            if (state.Status == VideoStatus.Pending)
                result.Add((v, state));
        }

        return result;
    }

    private async Task ProcessVideoAsync(VideoInfo video, VideoEntity state, CancellationToken ct)
    {
        state.Attempts++;

        try
        {
            var (summary, budgetBlocked) = await SummarizeAsync(video, ct);

            if (summary is null && budgetBlocked)
            {
                // Brak budżetu to nie wina filmu – nie zużywamy prób, poczeka na nowy miesiąc lub większy limit.
                state.Attempts--;
                state.LastError = "Wstrzymane: budżet Claude API wyczerpany";
                await store.UpsertVideoAsync(state, ct);
                return;
            }

            if (summary is null)
            {
                // Brak transkrypcji i brak Gemini / błąd przejściowy / brak budżetu – spróbujemy w kolejnym przebiegu.
                await MarkRetryOrFailedAsync(video, state, "Brak streszczenia (transkrypcja/budżet)", ct);
                return;
            }

            state.Status = VideoStatus.Done;
            state.Importance = summary.Importance;
            state.Source = summary.Source;
            state.LastError = null;
            await store.UpsertVideoAsync(state, ct);

            log.LogInformation("{Title}: ocena {Importance}/10 ({Source})", video.Title, summary.Importance, summary.Source);

            if (summary.Importance >= _o.ImportanceThreshold)
                await notifier.SendAsync(FormatMessage(video, summary), ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            log.LogError(ex, "Błąd przetwarzania {VideoId}", video.VideoId);
            await MarkRetryOrFailedAsync(video, state, ex.Message, ct);
        }
    }

    /// <summary>Kolejność: transkrypcja + Claude (z kontrolą budżetu) → zapasowo Gemini z linkiem → null.</summary>
    private async Task<(SummaryResult? Result, bool BudgetBlocked)> SummarizeAsync(VideoInfo video, CancellationToken ct)
    {
        var transcript = await transcripts.GetTranscriptAsync(video, ct);
        var budgetBlocked = false;

        if (transcript.Status == TranscriptStatus.Ok && claude.IsConfigured)
        {
            var text = transcript.Text!;
            var truncated = text.Length > _o.MaxTranscriptChars;
            if (truncated) text = text[.._o.MaxTranscriptChars];

            var estimate = budget.EstimateCost(claude.PromptChars(video, text, truncated), _o.ClaudeMaxOutputTokens);

            if (await budget.CanSpendAsync(estimate, ct))
            {
                var result = await claude.SummarizeAsync(video, text, truncated, ct);
                await budget.RecordAsync(result.InputTokens, result.OutputTokens, ct);
                return (result, false);
            }
            budgetBlocked = true; // → próbujemy darmowego Gemini poniżej
        }

        // Transient (np. Supadata leży) też idzie do Gemini – Gemini nie potrzebuje transkrypcji.
        if (gemini.IsConfigured)
        {
            log.LogInformation("Używam Gemini z linkiem dla {VideoId} (transkrypcja: {Status})", video.VideoId, transcript.Status);
            return (await gemini.SummarizeAsync(video, ct), false);
        }

        return (null, budgetBlocked);
    }

    private async Task MarkRetryOrFailedAsync(VideoInfo video, VideoEntity state, string error, CancellationToken ct)
    {
        state.LastError = error.Length > 500 ? error[..500] : error;

        if (state.Attempts >= _o.MaxAttemptsPerVideo)
        {
            state.Status = VideoStatus.Failed;
            await notifier.SendAsync(
                $"❗ YouTube digest: nie udało się przetworzyć filmu po {state.Attempts} próbach.\n" +
                $"{video.ChannelTitle} – {video.Title}\n{video.Url}\nOstatni błąd: {state.LastError}", ct);
        }

        await store.UpsertVideoAsync(state, ct);
    }

    private static string FormatMessage(VideoInfo v, SummaryResult s)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"🎬 {v.ChannelTitle}: {v.Title}");
        sb.AppendLine($"Istotność: {s.Importance}/10 – {s.Reason}");
        sb.AppendLine();
        sb.AppendLine(s.Summary);
        sb.AppendLine();
        sb.Append(v.Url);
        return sb.ToString();
    }

    private static VideoEntity NewEntity(VideoInfo v, string status) => new()
    {
        PartitionKey = v.ChannelId,
        RowKey = v.VideoId,
        Title = v.Title.Length > 500 ? v.Title[..500] : v.Title,
        Status = status
    };
}
