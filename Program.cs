using Azure.Data.Tables;
using Azure.Identity;
using Microsoft.Azure.Functions.Worker.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Options;
using YouTubeDigest;
using YouTubeDigest.Services;
using YouTubeDigest.Services.Notifications;
using YouTubeDigest.Services.Summarization;
using YouTubeDigest.Services.Transcripts;

var builder = FunctionsApplication.CreateBuilder(args);

builder.Services
    .AddApplicationInsightsTelemetryWorkerService()
    .ConfigureFunctionsApplicationInsights();

builder.Services.Configure<DigestOptions>(builder.Configuration.GetSection("Digest"));
builder.Services.Configure<SecretOptions>(builder.Configuration.GetSection("Secrets"));

// Stan w Table Storage – to samo konto co AzureWebJobsStorage (lokalnie Azurite).
// Obsługa obu wariantów: connection string albo tożsamość zarządzana (AzureWebJobsStorage__accountName).
builder.Services.AddSingleton(_ =>
{
    var connectionString = builder.Configuration["AzureWebJobsStorage"];
    if (!string.IsNullOrWhiteSpace(connectionString))
        return new TableServiceClient(connectionString);

    var account = builder.Configuration["AzureWebJobsStorage:accountName"]
        ?? throw new InvalidOperationException("Brak AzureWebJobsStorage ani AzureWebJobsStorage__accountName");
    return new TableServiceClient(new Uri($"https://{account}.table.core.windows.net"), new DefaultAzureCredential());
});
builder.Services.AddSingleton<StateStore>();

// --- HTTP + Polly (standardowy pipeline: retry z backoffem, circuit breaker, timeouty) ---

builder.Services.AddHttpClient<RssFeedReader>()
    .AddStandardResilienceHandler();

builder.Services.AddHttpClient<SupadataTranscriptProvider>(c => c.BaseAddress = new Uri("https://api.supadata.ai/"))
    .AddStandardResilienceHandler(o =>
    {
        o.AttemptTimeout.Timeout = TimeSpan.FromSeconds(30);
        o.TotalRequestTimeout.Timeout = TimeSpan.FromSeconds(90);
        o.CircuitBreaker.SamplingDuration = TimeSpan.FromSeconds(60);
    });
builder.Services.AddTransient<ITranscriptProvider>(sp => sp.GetRequiredService<SupadataTranscriptProvider>());

// Streszczenie długiej transkrypcji trwa – dłuższe timeouty, mniej powtórzeń (każda próba może kosztować).
builder.Services.AddHttpClient<ClaudeSummarizer>(c => c.BaseAddress = new Uri("https://api.anthropic.com/"))
    .AddStandardResilienceHandler(o =>
    {
        o.Retry.MaxRetryAttempts = 2;
        o.AttemptTimeout.Timeout = TimeSpan.FromSeconds(90);
        o.TotalRequestTimeout.Timeout = TimeSpan.FromMinutes(4);
        o.CircuitBreaker.SamplingDuration = TimeSpan.FromMinutes(3); // musi być ≥ 2 × AttemptTimeout
    });

builder.Services.AddHttpClient<GeminiVideoSummarizer>(c => c.BaseAddress = new Uri("https://generativelanguage.googleapis.com/"))
    .AddStandardResilienceHandler(o =>
    {
        o.Retry.MaxRetryAttempts = 1;
        o.AttemptTimeout.Timeout = TimeSpan.FromMinutes(2);
        o.TotalRequestTimeout.Timeout = TimeSpan.FromMinutes(4);
        o.CircuitBreaker.SamplingDuration = TimeSpan.FromMinutes(4);
    });

// --- Powiadomienia: Telegram albo CallMeBot (WhatsApp) ---

builder.Services.AddHttpClient<TelegramNotifier>(c => c.BaseAddress = new Uri("https://api.telegram.org/"))
    .AddStandardResilienceHandler();
builder.Services.AddHttpClient<CallMeBotNotifier>(c => c.BaseAddress = new Uri("https://api.callmebot.com/"))
    .AddStandardResilienceHandler();

builder.Services.AddTransient<INotifier>(sp =>
{
    var notifier = sp.GetRequiredService<IOptions<DigestOptions>>().Value.Notifier;
    return notifier.Equals("CallMeBot", StringComparison.OrdinalIgnoreCase)
        ? sp.GetRequiredService<CallMeBotNotifier>()
        : sp.GetRequiredService<TelegramNotifier>();
});

builder.Services.AddTransient<BudgetGuard>();

builder.Build().Run();
