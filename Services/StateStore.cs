using Azure;
using Azure.Data.Tables;

namespace YouTubeDigest.Services;

public sealed class VideoEntity : ITableEntity
{
    public string PartitionKey { get; set; } = "";   // ChannelId
    public string RowKey { get; set; } = "";         // VideoId
    public DateTimeOffset? Timestamp { get; set; }
    public ETag ETag { get; set; }

    public string Title { get; set; } = "";
    public string Status { get; set; } = VideoStatus.Pending;
    public int Attempts { get; set; }
    public int? Importance { get; set; }
    public string? Source { get; set; }
    public string? LastError { get; set; }
}

public static class VideoStatus
{
    public const string Pending = "Pending";
    public const string Done = "Done";
    public const string Failed = "Failed";
    public const string Seeded = "Seeded";   // istniał przed pierwszym uruchomieniem – nie streszczamy
    public const string Skipped = "Skipped"; // np. Shorts
}

public sealed class BudgetEntity : ITableEntity
{
    public string PartitionKey { get; set; } = "budget";
    public string RowKey { get; set; } = "";          // yyyy-MM (UTC)
    public DateTimeOffset? Timestamp { get; set; }
    public ETag ETag { get; set; }

    // Table Storage nie obsługuje decimal – trzymamy double.
    public double SpentUsd { get; set; }
    public long InputTokens { get; set; }
    public long OutputTokens { get; set; }
    public bool WarningSent { get; set; }
    public bool ExhaustedNotificationSent { get; set; }
}

/// <summary>Stan w Azure Table Storage (to samo konto, którego używa Function App).</summary>
public sealed class StateStore
{
    private readonly TableClient _videos;
    private readonly TableClient _budget;

    public StateStore(TableServiceClient service)
    {
        _videos = service.GetTableClient("DigestVideos");
        _budget = service.GetTableClient("DigestBudget");
    }

    public async Task EnsureCreatedAsync(CancellationToken ct)
    {
        await _videos.CreateIfNotExistsAsync(ct);
        await _budget.CreateIfNotExistsAsync(ct);
    }

    public async Task<bool> IsChannelSeededAsync(string channelId, CancellationToken ct)
    {
        await foreach (var _ in _videos.QueryAsync<VideoEntity>(
                           v => v.PartitionKey == channelId, maxPerPage: 1, select: ["RowKey"], cancellationToken: ct))
            return true;
        return false;
    }

    public async Task<VideoEntity?> GetVideoAsync(string channelId, string videoId, CancellationToken ct)
    {
        var r = await _videos.GetEntityIfExistsAsync<VideoEntity>(channelId, videoId, cancellationToken: ct);
        return r.HasValue ? r.Value : null;
    }

    public Task UpsertVideoAsync(VideoEntity entity, CancellationToken ct) =>
        _videos.UpsertEntityAsync(entity, TableUpdateMode.Replace, ct);

    public async Task<BudgetEntity> GetBudgetAsync(string month, CancellationToken ct)
    {
        var r = await _budget.GetEntityIfExistsAsync<BudgetEntity>("budget", month, cancellationToken: ct);
        return r.HasValue ? r.Value! : new BudgetEntity { RowKey = month };
    }

    public Task SaveBudgetAsync(BudgetEntity entity, CancellationToken ct) =>
        _budget.UpsertEntityAsync(entity, TableUpdateMode.Replace, ct);
}
