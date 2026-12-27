using System;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;

namespace HardHatMediaPlayer.Services;

/// <summary>Asks GitHub for the newest release. Nothing is downloaded or installed, and nothing about the user is sent.</summary>
public static class UpdateService
{
    public const string ReleasesPage = "https://github.com/swoodee/hard-hat-media-player/releases/latest";
    private const string Api = "https://api.github.com/repos/swoodee/hard-hat-media-player/releases/latest";

    public static Version Current => typeof(UpdateService).Assembly.GetName().Version ?? new Version(0, 0, 0);

    /// <summary>The newest version ("0.4.0"), or null when GitHub can't be reached.</summary>
    public static async Task<string?> LatestAsync()
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("HardHatMediaPlayer");
            using var json = JsonDocument.Parse(await http.GetStringAsync(Api));
            return json.RootElement.GetProperty("tag_name").GetString()?.TrimStart('v');
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException or System.Collections.Generic.KeyNotFoundException) { return null; }
    }

    public static bool IsNewer(string? latest, Version current) =>
        Version.TryParse(latest, out var v) && new Version(v.Major, v.Minor, Math.Max(0, v.Build)) > new Version(current.Major, current.Minor, Math.Max(0, current.Build));
}
