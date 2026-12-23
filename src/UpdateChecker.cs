using System.Net;
using System.Text.Json;

namespace VaalCheck;

/// <summary>Питає в GitHub номер останнього випуску. Нічого не завантажує й нічого про гравця не надсилає.</summary>
public static class UpdateChecker
{
    public const string ReleasePage = "https://github.com/d3n0at/poe2-vaalcheck/releases/latest";

    public static Version Current
    {
        get
        {
            var v = typeof(UpdateChecker).Assembly.GetName().Version ?? new Version(0, 0, 0);
            return new Version(v.Major, v.Minor, Math.Max(v.Build, 0));
        }
    }

    /// <summary>Сторінка releases/latest переспрямовує на .../tag/vX.Y.Z; номер беремо з адреси, саму сторінку не відкриваємо.</summary>
    public static async Task<Version?> GetLatestAsync()
    {
        using var handler = new HttpClientHandler { AllowAutoRedirect = false };
        using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("VaalCheck");
        using var resp = await http.GetAsync(ReleasePage, HttpCompletionOption.ResponseHeadersRead);
        return resp.StatusCode is HttpStatusCode.Found or HttpStatusCode.MovedPermanently
            ? ParseTag(resp.Headers.Location?.ToString())
            : null;
    }

    public static Version? ParseTag(string? url)
    {
        const string mark = "/releases/tag/v";
        int i = url?.IndexOf(mark, StringComparison.Ordinal) ?? -1;
        if (i < 0 || !Version.TryParse(url![(i + mark.Length)..], out var v)) return null;
        return new Version(v.Major, v.Minor, Math.Max(v.Build, 0));
    }
}

/// <summary>Налаштування поруч із програмою: чи перевіряти оновлення і про яку версію вже сказано.</summary>
public sealed class Settings
{
    public bool CheckUpdates { get; set; } = true;
    public string NotifiedVersion { get; set; } = "";

    public static Settings Load(string path)
    {
        try
        {
            return JsonSerializer.Deserialize<Settings>(File.ReadAllText(path)) ?? new Settings();
        }
        catch
        {
            return new Settings(); // файлу ще нема або він зіпсований
        }
    }

    public void Save(string path) =>
        File.WriteAllText(path, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
}
