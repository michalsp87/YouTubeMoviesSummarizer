using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using YouTubeDigest.Services.Notifications;

namespace YouTubeDigest.Services;

/// <summary>
/// Miesięczny budżet na Claude API liczony lokalnie z pola "usage" w odpowiedziach.
/// To uzupełnienie (nie zamiennik) limitu ustawionego w Claude Console → Settings → Spend limits.
/// </summary>
public sealed class BudgetGuard(
    StateStore store,
    INotifier notifier,
    IOptions<DigestOptions> options,
    ILogger<BudgetGuard> log)
{
    private readonly DigestOptions _o = options.Value;

    private static string CurrentMonth => DateTime.UtcNow.ToString("yyyy-MM");

    /// <summary>Szacunek kosztu przed wywołaniem. Celowo zawyżony (~3 znaki/token), żeby nie przekroczyć limitu.</summary>
    public decimal EstimateCost(int promptChars, int maxOutputTokens)
    {
        var inputTokens = promptChars / 3m;
        return inputTokens / 1_000_000m * _o.ClaudeInputPricePerMTok
             + maxOutputTokens / 1_000_000m * _o.ClaudeOutputPricePerMTok;
    }

    public decimal ActualCost(int inputTokens, int outputTokens) =>
        inputTokens / 1_000_000m * _o.ClaudeInputPricePerMTok
      + outputTokens / 1_000_000m * _o.ClaudeOutputPricePerMTok;

    public async Task<bool> IsExhaustedAsync(CancellationToken ct)
    {
        var b = await store.GetBudgetAsync(CurrentMonth, ct);
        return (decimal)b.SpentUsd >= _o.MonthlyBudgetUsd;
    }

    /// <summary>Czy można wydać szacowaną kwotę. Jeśli nie – wysyła (raz w miesiącu) powiadomienie.</summary>
    public async Task<bool> CanSpendAsync(decimal estimatedUsd, CancellationToken ct)
    {
        var b = await store.GetBudgetAsync(CurrentMonth, ct);
        var spent = (decimal)b.SpentUsd;

        if (spent + estimatedUsd <= _o.MonthlyBudgetUsd)
            return true;

        log.LogWarning("Budżet {Month}: wydano {Spent:F4} USD, szacunek {Est:F4} USD, limit {Limit} USD – pomijam.",
            b.RowKey, spent, estimatedUsd, _o.MonthlyBudgetUsd);

        if (!b.ExhaustedNotificationSent)
        {
            await notifier.SendAsync(
                $"⛔ YouTube digest: osiągnięto miesięczny budżet Claude API ({spent:F2} / {_o.MonthlyBudgetUsd:F2} USD). " +
                "Streszczenia przez Claude są wstrzymane do końca miesiąca.", ct);
            b.ExhaustedNotificationSent = true;
            await store.SaveBudgetAsync(b, ct);
        }
        return false;
    }

    public async Task RecordAsync(int inputTokens, int outputTokens, CancellationToken ct)
    {
        var cost = ActualCost(inputTokens, outputTokens);
        var b = await store.GetBudgetAsync(CurrentMonth, ct);

        b.SpentUsd += (double)cost;
        b.InputTokens += inputTokens;
        b.OutputTokens += outputTokens;

        var spent = (decimal)b.SpentUsd;
        log.LogInformation("Koszt wywołania {Cost:F5} USD, razem w {Month}: {Spent:F4} USD", cost, b.RowKey, spent);

        if (!b.WarningSent && spent >= _o.MonthlyBudgetUsd * _o.WarnAtFraction)
        {
            await notifier.SendAsync(
                $"⚠️ YouTube digest: wykorzystano {spent / _o.MonthlyBudgetUsd:P0} miesięcznego budżetu Claude API " +
                $"({spent:F2} / {_o.MonthlyBudgetUsd:F2} USD).", ct);
            b.WarningSent = true;
        }

        await store.SaveBudgetAsync(b, ct);
    }
}
