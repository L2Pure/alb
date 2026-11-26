using System.Net.Http;
using System.Text;
using System.Text.Json;
using AlbionLocal.Photon;

namespace AlbionLocal.Server;

/// <summary>
/// Lightweight, thread-safe Telegram notification service.
/// Sends notifications asynchronously without blocking the server or throwing unhandled exceptions.
/// </summary>
public static class TelegramNotifier
{
    private static readonly HttpClient HttpClient = new()
    {
        Timeout = TimeSpan.FromSeconds(5)
    };

    private static TelegramConfig _config = new();

    /// <summary>
    /// Sets the active Telegram configuration.
    /// </summary>
    public static void Initialize(TelegramConfig config)
    {
        _config = config ?? new TelegramConfig();
        if (_config.Enabled)
        {
            Log.Info("telegram", "Telegram notifications enabled.");
        }
    }

    /// <summary>
    /// Non-blocking background notification about a real player login.
    /// </summary>
    /// <param name="playerName">Player character name.</param>
    /// <param name="ipAddress">Player remote IP address without port.</param>
    /// <param name="clusterId">Current cluster/map ID.</param>
    /// <param name="config">Optional override config; uses initialized server config if omitted.</param>
    public static void NotifyPlayerLogin(string playerName, string ipAddress, string clusterId, TelegramConfig? config = null)
    {
        var cfg = config ?? _config;
        if (cfg is not { Enabled: true }) return;
        if (string.IsNullOrWhiteSpace(cfg.BotToken) || string.IsNullOrWhiteSpace(cfg.ChatId)) return;

        var token = cfg.BotToken.Trim();
        var chatId = cfg.ChatId.Trim();

        _ = Task.Run(async () =>
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));

                string url;
                if (token.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || token.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    url = token.EndsWith("/sendMessage", StringComparison.OrdinalIgnoreCase)
                        ? token
                        : $"{token.TrimEnd('/')}/sendMessage";
                }
                else
                {
                    var cleanToken = token.TrimStart('/');
                    var botPrefix = cleanToken.StartsWith("bot", StringComparison.OrdinalIgnoreCase) ? "" : "bot";
                    url = $"https://api.telegram.org/{botPrefix}{cleanToken}/sendMessage";
                }

                var text = $"🎮 Игрок вошел в мир!\n👤 Никнейм: {playerName}\n🌐 IP-адрес: {ipAddress}\n🗺️ Кластер: {clusterId}";

                var payload = new
                {
                    chat_id = chatId,
                    text = text
                };

                var json = JsonSerializer.Serialize(payload);
                using var content = new StringContent(json, Encoding.UTF8, "application/json");

                using var response = await HttpClient.PostAsync(url, content, cts.Token).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    var responseBody = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                    Log.Warn("telegram", $"Failed to send login notification for '{playerName}': HTTP {(int)response.StatusCode} - {responseBody}");
                }
                else
                {
                    Log.Info("telegram", $"Login notification sent for '{playerName}' ({ipAddress})");
                }
            }
            catch (Exception ex)
            {
                Log.Warn("telegram", $"Error sending Telegram notification for '{playerName}': {ex.Message}");
            }
        });
    }
}
