using Microsoft.Extensions.Logging;
using PuppeteerSharp;

namespace MaxContact.Core.Services;

public class BrowserService : IAsyncDisposable
{
    private readonly ILogger<BrowserService> _logger;
    private IBrowser? _browser;
    private readonly string _sessionsBaseDir;

    public BrowserService(ILogger<BrowserService> logger, string? sessionsBaseDir = null)
    {
        _logger = logger;
        _sessionsBaseDir = sessionsBaseDir
            ?? Path.Combine(AppContext.BaseDirectory, "sessions");
    }

    public async Task<IBrowser> GetBrowserAsync(string? userDataDir = null)
    {
        if (_browser is { IsClosed: false })
            return _browser;

        _logger.LogInformation("Downloading Chromium if needed...");
        var browserFetcher = new BrowserFetcher();
        await browserFetcher.DownloadAsync();

        var dataDir = userDataDir ?? Path.Combine(_sessionsBaseDir, "default");
        Directory.CreateDirectory(dataDir);

        _logger.LogInformation("Launching browser with user data dir: {Dir}", dataDir);

        _browser = await Puppeteer.LaunchAsync(new LaunchOptions
        {
            Headless = true,
            UserDataDir = dataDir,
            Args = new[]
            {
                "--no-sandbox",
                "--disable-setuid-sandbox",
                "--disable-dev-shm-usage",
                "--disable-gpu"
            }
        });

        return _browser;
    }

    public async Task<IPage> NewPageAsync(string? userDataDir = null)
    {
        var browser = await GetBrowserAsync(userDataDir);
        var page = await browser.NewPageAsync();

        await page.SetViewportAsync(new ViewPortOptions
        {
            Width = 1280,
            Height = 800
        });

        await page.SetUserAgentAsync(
            "Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) " +
            "AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36");

        return page;
    }

    public string GetUserDataDir(string sessionId)
    {
        return Path.Combine(_sessionsBaseDir, sessionId);
    }

    public bool HasSessionData(string sessionId)
    {
        var dir = GetUserDataDir(sessionId);
        return Directory.Exists(dir) && Directory.GetFiles(dir, "*", SearchOption.AllDirectories).Length > 0;
    }

    public async ValueTask DisposeAsync()
    {
        if (_browser is { IsClosed: false })
        {
            _logger.LogInformation("Closing browser...");
            await _browser.CloseAsync();
            _browser.Dispose();
        }
    }
}
