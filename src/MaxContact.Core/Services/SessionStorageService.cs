using System.Text.Json;
using MaxContact.Core.Models;
using Microsoft.Extensions.Logging;
using PuppeteerSharp;

namespace MaxContact.Core.Services;

public class SessionStorageService
{
    private readonly ILogger<SessionStorageService> _logger;
    private readonly string _sessionsDir;
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public SessionStorageService(ILogger<SessionStorageService> logger, string? sessionsDir = null)
    {
        _logger = logger;
        _sessionsDir = sessionsDir ?? Path.Combine(AppContext.BaseDirectory, "sessions");
        Directory.CreateDirectory(_sessionsDir);
    }

    public async Task SaveCookiesAsync(string sessionId, IPage page)
    {
        var cookies = await page.GetCookiesAsync();
        var cookiePath = GetCookiePath(sessionId);
        Directory.CreateDirectory(Path.GetDirectoryName(cookiePath)!);

        var json = JsonSerializer.Serialize(cookies, JsonOptions);
        await File.WriteAllTextAsync(cookiePath, json);
        _logger.LogInformation("Saved {Count} cookies for session {Session}", cookies.Length, sessionId);
    }

    public async Task LoadCookiesAsync(string sessionId, IPage page)
    {
        var cookiePath = GetCookiePath(sessionId);
        if (!File.Exists(cookiePath))
        {
            _logger.LogDebug("No cookies found for session {Session}", sessionId);
            return;
        }

        var json = await File.ReadAllTextAsync(cookiePath);
        var cookies = JsonSerializer.Deserialize<CookieParam[]>(json);
        if (cookies is { Length: > 0 })
        {
            await page.SetCookieAsync(cookies);
            _logger.LogInformation("Loaded {Count} cookies for session {Session}", cookies.Length, sessionId);
        }
    }

    public async Task SaveSessionInfoAsync(AuthSession session)
    {
        var path = GetSessionInfoPath(session.SessionId);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        var json = JsonSerializer.Serialize(session, JsonOptions);
        await File.WriteAllTextAsync(path, json);
    }

    public async Task<AuthSession?> LoadSessionInfoAsync(string sessionId)
    {
        var path = GetSessionInfoPath(sessionId);
        if (!File.Exists(path))
            return null;

        var json = await File.ReadAllTextAsync(path);
        return JsonSerializer.Deserialize<AuthSession>(json);
    }

    public bool HasSession(string sessionId)
    {
        return File.Exists(GetCookiePath(sessionId));
    }

    public List<string> GetAllSessionIds()
    {
        if (!Directory.Exists(_sessionsDir))
            return [];

        return Directory.GetDirectories(_sessionsDir)
            .Select(Path.GetFileName)
            .Where(n => n != null)
            .Cast<string>()
            .ToList();
    }

    private string GetCookiePath(string sessionId) =>
        Path.Combine(_sessionsDir, sessionId, "cookies.json");

    private string GetSessionInfoPath(string sessionId) =>
        Path.Combine(_sessionsDir, sessionId, "session.json");
}
