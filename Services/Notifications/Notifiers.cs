using System.Net.Http.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace YouTubeDigest.Services.Notifications;

public interface INotifier
{
    Task SendAsync(string message, CancellationToken ct);
}

/// <summary>Telegram Bot API – darmowy i oficjalny. Token od @BotFather, chat_id np. z @userinfobot.</summary>
public sealed class TelegramNotifier(HttpClient http, IOptions<SecretOptions> secrets, ILogger<TelegramNotifier> log) : INotifier
{
    private const int MaxLength = 4000; // limit Telegrama to 4096 znaków

    public async Task SendAsync(string message, CancellationToken ct)
    {
        var s = secrets.Value;
        if (string.IsNullOrWhiteSpace(s.TelegramBotToken) || string.IsNullOrWhiteSpace(s.TelegramChatId))
        {
            log.LogWarning("Telegram nieskonfigurowany – wiadomość tylko w logach:\n{Message}", message);
            return;
        }

        var text = message.Length <= MaxLength ? message : message[..MaxLength] + "…";
        using var response = await http.PostAsJsonAsync(
            $"bot{s.TelegramBotToken}/sendMessage",
            new { chat_id = s.TelegramChatId, text, disable_web_page_preview = false },
            ct);

        if (!response.IsSuccessStatusCode)
            log.LogError("Telegram {Status}: {Body}", (int)response.StatusCode, await response.Content.ReadAsStringAsync(ct));
    }
}

/// <summary>
/// CallMeBot – WhatsApp do siebie, darmowy tylko do użytku osobistego. To nieoficjalny most, nie API Mety.
/// Wiadomość idzie w URL, więc jest skracana.
/// </summary>
public sealed class CallMeBotNotifier(HttpClient http, IOptions<SecretOptions> secrets, ILogger<CallMeBotNotifier> log) : INotifier
{
    private const int MaxLength = 1500;

    public async Task SendAsync(string message, CancellationToken ct)
    {
        var s = secrets.Value;
        if (string.IsNullOrWhiteSpace(s.CallMeBotPhone) || string.IsNullOrWhiteSpace(s.CallMeBotApiKey))
        {
            log.LogWarning("CallMeBot nieskonfigurowany – wiadomość tylko w logach:\n{Message}", message);
            return;
        }

        var text = message.Length <= MaxLength ? message : message[..MaxLength] + "…";
        var url = $"whatsapp.php?phone={Uri.EscapeDataString(s.CallMeBotPhone)}" +
                  $"&text={Uri.EscapeDataString(text)}&apikey={Uri.EscapeDataString(s.CallMeBotApiKey)}";

        using var response = await http.GetAsync(url, ct);
        if (!response.IsSuccessStatusCode)
            log.LogError("CallMeBot {Status}: {Body}", (int)response.StatusCode, await response.Content.ReadAsStringAsync(ct));
    }
}
