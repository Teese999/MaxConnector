using MaxContact.Core.Models;
using Microsoft.Extensions.Logging;
using PuppeteerSharp;
using QRCoder;

namespace MaxContact.Core.Services;

public class MaxAuthService : IAsyncDisposable
{
    private const string MaxWebUrl = "https://web.max.ru/";
    private const int QrWaitTimeoutMs = 30_000;
    private const int AuthWaitTimeoutMs = 120_000;
    private const int QrRefreshIntervalMs = 3_000;

    private readonly BrowserService _browserService;
    private readonly SessionStorageService _sessionStorage;
    private readonly ILogger<MaxAuthService> _logger;
    private readonly string _imgDir;

    private readonly Dictionary<string, AuthSession> _activeSessions = new();
    private readonly Dictionary<string, IPage> _activePages = new();

    public MaxAuthService(
        BrowserService browserService,
        SessionStorageService sessionStorage,
        ILogger<MaxAuthService> logger,
        string? imgDir = null)
    {
        _browserService = browserService;
        _sessionStorage = sessionStorage;
        _logger = logger;
        _imgDir = imgDir ?? Path.Combine(AppContext.BaseDirectory, "img");
        Directory.CreateDirectory(_imgDir);
    }

    public async Task<AuthSession> StartAuthSessionAsync(string? sessionId = null)
    {
        var session = new AuthSession
        {
            SessionId = sessionId ?? Guid.NewGuid().ToString("N")
        };
        session.UserDataDir = _browserService.GetUserDataDir(session.SessionId);

        // Check if we already have a valid session
        if (_sessionStorage.HasSession(session.SessionId))
        {
            _logger.LogInformation("Found existing session {SessionId}, attempting to reuse", session.SessionId);
            var isValid = await TryResumeSessionAsync(session);
            if (isValid)
            {
                session.Status = AuthStatus.Authenticated;
                session.AuthenticatedAt = DateTime.UtcNow;
                _activeSessions[session.SessionId] = session;
                return session;
            }
        }

        _activeSessions[session.SessionId] = session;

        // Open page and navigate to Max Web
        var page = await _browserService.NewPageAsync(session.UserDataDir);
        _activePages[session.SessionId] = page;

        // Inject WebSocket interceptor: capture messages, store WS ref for sending
        await page.EvaluateFunctionOnNewDocumentAsync(@"() => {
            window.__capturedQrData = null;
            window.__capturedWsMessages = [];
            window.__ws = null;
            window.__wsSeq = 1000;
            window.__wsResponses = {};  // keyed by seq number

            const OrigWs = window.WebSocket;
            window.WebSocket = function(url, protocols) {
                const ws = protocols ? new OrigWs(url, protocols) : new OrigWs(url);
                window.__ws = ws;

                ws.addEventListener('message', function(event) {
                    try {
                        const data = typeof event.data === 'string' ? event.data : null;
                        if (!data) return;
                        const msg = JSON.parse(data);
                        window.__capturedWsMessages.push(msg);

                        // Store response by seq for request/response matching
                        if (msg.seq) {
                            window.__wsResponses[msg.seq] = msg;
                        }

                        // QR payload capture (opcode 288)
                        const p = msg.payload || msg;
                        if (p.qrLink) {
                            window.__capturedQrData = {
                                qrLink: p.qrLink,
                                trackId: p.trackId,
                                ttl: p.ttl,
                                expiresAt: p.expiresAt
                            };
                        }
                    } catch(e) {}
                });
                return ws;
            };
            window.WebSocket.prototype = OrigWs.prototype;
            window.WebSocket.CONNECTING = OrigWs.CONNECTING;
            window.WebSocket.OPEN = OrigWs.OPEN;
            window.WebSocket.CLOSING = OrigWs.CLOSING;
            window.WebSocket.CLOSED = OrigWs.CLOSED;

            // Helper: send WS message and return seq for tracking the response
            window.__wsSend = function(opcode, payload) {
                const seq = ++window.__wsSeq;
                const msg = { ver: 11, cmd: 0, seq: seq, opcode: opcode, payload: payload };
                if (window.__ws && window.__ws.readyState === 1) {
                    window.__ws.send(JSON.stringify(msg));
                }
                return seq;
            };
        }");

        _logger.LogInformation("Navigating to {Url}", MaxWebUrl);
        await page.GoToAsync(MaxWebUrl, new NavigationOptions
        {
            WaitUntil = [WaitUntilNavigation.Networkidle2],
            Timeout = 30_000
        });

        // Wait a bit for SPA to render
        await Task.Delay(2000);

        // Check if already authenticated (session was restored by browser)
        if (await IsAuthenticatedAsync(page))
        {
            _logger.LogInformation("Already authenticated via saved browser session");
            session.Status = AuthStatus.Authenticated;
            session.AuthenticatedAt = DateTime.UtcNow;
            await _sessionStorage.SaveCookiesAsync(session.SessionId, page);
            await _sessionStorage.SaveSessionInfoAsync(session);
            return session;
        }

        // Extract QR code
        var qrResult = await ExtractQrCodeAsync(page, session.SessionId);
        if (qrResult != null)
        {
            session.CurrentQr = qrResult;
            session.Status = AuthStatus.QrReady;
        }
        else
        {
            session.Status = AuthStatus.Failed;
            _logger.LogWarning("Failed to extract QR code");
        }

        return session;
    }

    public async Task<AuthSession?> GetSessionAsync(string sessionId)
    {
        if (_activeSessions.TryGetValue(sessionId, out var session))
        {
            // If QR is ready, check if user has already scanned
            if (session.Status == AuthStatus.QrReady && _activePages.TryGetValue(sessionId, out var page))
            {
                if (await IsAuthenticatedAsync(page))
                {
                    session.Status = AuthStatus.Authenticated;
                    session.AuthenticatedAt = DateTime.UtcNow;
                    await _sessionStorage.SaveCookiesAsync(sessionId, page);
                    await _sessionStorage.SaveSessionInfoAsync(session);
                    _logger.LogInformation("Session {SessionId} authenticated!", sessionId);
                }
                else
                {
                    // QR may have refreshed, re-extract
                    var qr = await ExtractQrCodeAsync(page, sessionId);
                    if (qr != null)
                        session.CurrentQr = qr;
                }
            }
            return session;
        }

        return await _sessionStorage.LoadSessionInfoAsync(sessionId);
    }

    public async Task<QrCodeResult?> GetCurrentQrAsync(string sessionId)
    {
        var session = await GetSessionAsync(sessionId);
        return session?.CurrentQr;
    }

    public async Task<bool> WaitForAuthAsync(string sessionId, CancellationToken ct = default)
    {
        if (!_activePages.TryGetValue(sessionId, out var page))
            return false;

        if (!_activeSessions.TryGetValue(sessionId, out var session))
            return false;

        _logger.LogInformation("Waiting for QR scan on session {SessionId}...", sessionId);

        using var timeoutCts = new CancellationTokenSource(AuthWaitTimeoutMs);
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);

        while (!linkedCts.Token.IsCancellationRequested)
        {
            if (await IsAuthenticatedAsync(page))
            {
                session.Status = AuthStatus.Authenticated;
                session.AuthenticatedAt = DateTime.UtcNow;
                await _sessionStorage.SaveCookiesAsync(sessionId, page);
                await _sessionStorage.SaveSessionInfoAsync(session);
                _logger.LogInformation("Authentication successful for session {SessionId}!", sessionId);
                return true;
            }

            await Task.Delay(QrRefreshIntervalMs, linkedCts.Token);
        }

        return false;
    }

    private async Task<QrCodeResult?> ExtractQrCodeAsync(IPage page, string sessionId)
    {
        _logger.LogInformation("Looking for QR SVG on page...");

        // Check if QR refresh button is visible (QR expired) and click it
        await TryClickQrRefreshButtonAsync(page);

        IElementHandle? svgElement = null;

        // The QR is rendered as an SVG inside <form class="auth auth--qr-code">
        // SvelteKit SPA needs time to hydrate, so use generous timeouts.
        // The page also has a hidden icon sprite <svg aria-hidden="true"> which we must skip.
        string[] svgSelectors =
        [
            "form.auth svg",           // SVG inside auth form (specific class)
            "form svg",                // SVG inside any form
            "div.qr svg",             // SVG inside a QR container div
        ];

        foreach (var selector in svgSelectors)
        {
            try
            {
                _logger.LogDebug("Trying selector: {Selector}", selector);
                svgElement = await page.WaitForSelectorAsync(selector, new WaitForSelectorOptions
                {
                    Timeout = 20_000 // 20s for SPA hydration
                });

                if (svgElement != null)
                {
                    // Verify it's a visible QR SVG, not an icon sprite sheet
                    var svgInfo = await page.EvaluateFunctionAsync<int[]>(@"el => {
                        const isHidden = el.getAttribute('aria-hidden') === 'true'
                            || el.style.display === 'none'
                            || (el.style.width === '0px' && el.style.height === '0px');
                        const childCount = el.querySelectorAll('rect, path, use').length;
                        return [isHidden ? 1 : 0, childCount];
                    }", svgElement);

                    bool isHidden = svgInfo[0] == 1;
                    int childCount = svgInfo[1];

                    if (isHidden)
                    {
                        _logger.LogDebug("SVG with '{Selector}' is hidden (icon sprite), skipping", selector);
                        svgElement = null;
                        continue;
                    }

                    if (childCount > 10)
                    {
                        _logger.LogInformation(
                            "Found QR SVG with selector '{Selector}' ({Count} child elements)",
                            selector, childCount);
                        break;
                    }

                    _logger.LogDebug(
                        "SVG found with '{Selector}' but only {Count} elements — skipping",
                        selector, childCount);
                    svgElement = null;
                }
            }
            catch (WaitTaskTimeoutException)
            {
                _logger.LogDebug("Selector '{Selector}' timed out", selector);
            }
        }

        if (svgElement == null)
        {
            _logger.LogWarning("Could not find QR SVG with primary selectors. Saving debug info...");

            await page.ScreenshotAsync(Path.Combine(_imgDir, $"debug_screenshot_{sessionId}.png"));
            var html = await page.GetContentAsync();
            await File.WriteAllTextAsync(Path.Combine(_imgDir, $"debug_page_{sessionId}.html"), html);
            _logger.LogInformation("Debug files saved to {Dir}", _imgDir);
            return null;
        }

        // 1) Get SVG outerHTML for the REST response (clients can render it directly)
        var svgHtml = await page.EvaluateFunctionAsync<string>(
            "el => el.outerHTML", svgElement);

        // Save SVG HTML for debugging if needed
        await File.WriteAllTextAsync(
            Path.Combine(_imgDir, $"qr_svg_{sessionId}.html"), svgHtml);
        _logger.LogDebug("SVG HTML saved to {Dir}", _imgDir);

        // 2) Extract QR value — primary: WebSocket, fallback: screenshot decode
        string? qrValue = await TryExtractQrFromWebSocketAsync(page);

        // Fallback: screenshot the SVG and decode with ZXing
        if (qrValue == null)
        {
            qrValue = await TryDecodeQrFromScreenshotAsync(page, svgElement, sessionId);
        }

        if (qrValue == null)
            _logger.LogWarning("Could not decode QR value, SVG content is still available for client rendering");

        return new QrCodeResult
        {
            SessionId = sessionId,
            QrValue = qrValue,
            SvgContent = svgHtml,
            ExtractedAt = DateTime.UtcNow
        };
    }

    private static string? DecodeQrFromImage(byte[] imageData)
    {
        try
        {
            var reader = new ZXing.ImageSharp.BarcodeReader<SixLabors.ImageSharp.PixelFormats.Rgba32>();
            reader.Options.TryHarder = true;
            reader.Options.PossibleFormats = [ZXing.BarcodeFormat.QR_CODE];
            using var image = SixLabors.ImageSharp.Image.Load<SixLabors.ImageSharp.PixelFormats.Rgba32>(imageData);
            var result = reader.Decode(image);
            return result?.Text;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Extract QR value from intercepted WebSocket messages.
    /// The QR link arrives via WS as: { opcode: 288, payload: { qrLink, trackId, ttl, expiresAt } }
    /// </summary>
    private async Task<string?> TryExtractQrFromWebSocketAsync(IPage page)
    {
        try
        {
            var qrData = await page.EvaluateFunctionAsync<string[]?>(@"() => {
                const d = window.__capturedQrData;
                if (!d || !d.qrLink) return null;
                return [d.qrLink, d.trackId || '', (d.ttl || 0).toString(), (d.expiresAt || 0).toString()];
            }");

            if (qrData is { Length: >= 1 } && !string.IsNullOrEmpty(qrData[0]))
            {
                _logger.LogInformation(
                    "QR from WebSocket: link={Link}, trackId={TrackId}, ttl={Ttl}ms, expiresAt={Exp}",
                    qrData[0], qrData[1], qrData[2], qrData[3]);
                return qrData[0];
            }

            // Log WS message count for debugging
            var wsCount = await page.EvaluateFunctionAsync<int>(
                "() => (window.__capturedWsMessages || []).length");
            _logger.LogDebug("No QR in WebSocket yet ({Count} messages captured)", wsCount);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "WebSocket QR extraction failed");
        }

        return null;
    }

    /// <summary>
    /// Fallback: screenshot the SVG element, inject CSS for visibility, decode with ZXing.
    /// </summary>
    private async Task<string?> TryDecodeQrFromScreenshotAsync(
        IPage page, IElementHandle svgElement, string sessionId)
    {
        try
        {
            // Inject CSS overrides to ensure QR is visible (black on white)
            await page.EvaluateFunctionAsync(@"el => {
                el.style.setProperty('--icon-primary', '#000000');
                el.style.color = '#000000';
                el.style.backgroundColor = '#ffffff';
                el.style.display = 'block';
                const w = el.getAttribute('width') || '300';
                const h = el.getAttribute('height') || '300';
                el.style.width = (parseInt(w) < 200 ? '300' : w) + 'px';
                el.style.height = (parseInt(h) < 200 ? '300' : h) + 'px';
                el.querySelectorAll('[fill=""currentColor""]').forEach(c => c.setAttribute('fill', '#000000'));
            }", svgElement);

            await Task.Delay(500);

            byte[]? screenshotBytes = null;
            try
            {
                screenshotBytes = await svgElement.ScreenshotDataAsync(new ElementScreenshotOptions
                {
                    Type = ScreenshotType.Png
                });
            }
            catch (PuppeteerException ex)
            {
                _logger.LogWarning("SVG screenshot failed ({Msg}), trying parent", ex.Message);
                var parent = await page.EvaluateFunctionHandleAsync(
                    "el => el.parentElement", svgElement) as IElementHandle;
                if (parent != null)
                {
                    try
                    {
                        screenshotBytes = await parent.ScreenshotDataAsync(new ElementScreenshotOptions
                        {
                            Type = ScreenshotType.Png
                        });
                    }
                    catch { /* fall through */ }
                }
            }

            if (screenshotBytes == null) return null;

            await File.WriteAllBytesAsync(
                Path.Combine(_imgDir, $"qr_screenshot_{sessionId}.png"), screenshotBytes);

            var qrValue = DecodeQrFromImage(screenshotBytes);
            if (qrValue != null)
                _logger.LogInformation("QR value from screenshot decode: {Value}", qrValue);

            return qrValue;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Screenshot QR decode failed");
            return null;
        }
    }

    /// <summary>
    /// If the QR code has expired, a refresh button appears on the page.
    /// Click it to request a new QR code and wait for it to render.
    /// </summary>
    private async Task TryClickQrRefreshButtonAsync(IPage page)
    {
        try
        {
            // Button: <button aria-label="Обновить QR-код"> with refresh icon
            var refreshBtn = await page.QuerySelectorAsync(
                "button[aria-label='Обновить QR-код'], button[aria-label='Refresh QR code']");

            if (refreshBtn == null)
                return;

            _logger.LogInformation("QR refresh button found — QR expired, clicking to get a new one...");
            await refreshBtn.ClickAsync();

            // Wait for the new QR SVG to appear after refresh
            await Task.Delay(3000);
            _logger.LogInformation("QR refresh button clicked, waiting for new QR...");
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "QR refresh button check failed");
        }
    }

    private static async Task<bool> IsAuthenticatedAsync(IPage page)
    {
        try
        {
            // Check URL - if we're past the login page, we're authenticated
            var url = page.Url;
            if (url.Contains("/chats") || url.Contains("/messages") || url.Contains("/contacts"))
                return true;

            // Check for elements that indicate logged-in state
            string[] authIndicators =
            [
                "[class*='chat']",
                "[class*='sidebar']",
                "[class*='conversation']",
                "[data-testid*='chat']"
            ];

            foreach (var selector in authIndicators)
            {
                var element = await page.QuerySelectorAsync(selector);
                if (element != null)
                    return true;
            }

            // Check that QR / login form is NOT present (means we passed auth)
            var qr = await page.QuerySelectorAsync("form svg");
            var loginForm = await page.QuerySelectorAsync("form");
            if (qr == null && loginForm == null)
            {
                // Neither QR nor login form - could be authenticated
                // Check for any content that suggests main app
                var bodyText = await page.EvaluateExpressionAsync<string>("document.body.innerText");
                if (!string.IsNullOrEmpty(bodyText) && bodyText.Length > 100)
                    return true;
            }

            return false;
        }
        catch
        {
            return false;
        }
    }

    private async Task<bool> TryResumeSessionAsync(AuthSession session)
    {
        try
        {
            var page = await _browserService.NewPageAsync(session.UserDataDir);
            _activePages[session.SessionId] = page;

            await _sessionStorage.LoadCookiesAsync(session.SessionId, page);

            await page.GoToAsync(MaxWebUrl, new NavigationOptions
            {
                WaitUntil = [WaitUntilNavigation.Networkidle2],
                Timeout = 30_000
            });

            await Task.Delay(3000);
            return await IsAuthenticatedAsync(page);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to resume session {SessionId}", session.SessionId);
            return false;
        }
    }

    public static void PrintQrToConsole(QrCodeResult qrResult)
    {
        Console.WriteLine();

        if (!string.IsNullOrEmpty(qrResult.QrValue))
        {
            Console.WriteLine("=== QR Code for Max Messenger ===");
            Console.WriteLine($"Value: {qrResult.QrValue}");
            Console.WriteLine();

            using var qrGenerator = new QRCodeGenerator();
            var qrCodeData = qrGenerator.CreateQrCode(qrResult.QrValue, QRCodeGenerator.ECCLevel.L);
            var asciiQr = new AsciiQRCode(qrCodeData);
            Console.WriteLine(asciiQr.GetGraphic(1));
        }
        else
        {
            Console.WriteLine("=== QR Code for Max Messenger ===");
            Console.WriteLine("(Could not decode QR value. Use REST API to get SVG.)");
        }

        Console.WriteLine();
        Console.WriteLine("Scan this QR code with your phone to log in.");
        Console.WriteLine($"Session: {qrResult.SessionId}");
    }

    /// <summary>
    /// Find a user ID by phone number.
    /// Flow: "Начать общение" → "Найти по номеру" → enter phone → "Найти в MAX" → extract ID from URL.
    /// </summary>
    public async Task<FindContactResult> FindIdByPhoneAsync(string sessionId, string phone)
    {
        var result = new FindContactResult { Phone = phone };

        if (!_activePages.TryGetValue(sessionId, out var page))
        {
            result.Error = "No active page for this session. Authenticate first.";
            return result;
        }

        if (!await IsAuthenticatedAsync(page))
        {
            result.Error = "Session is not authenticated. Scan the QR code first.";
            return result;
        }

        // Strip +7 / 8 prefix — the form already has +7 pre-filled
        var phoneDigits = phone.TrimStart('+');
        if (phoneDigits.StartsWith("7") && phoneDigits.Length == 11)
            phoneDigits = phoneDigits[1..];
        else if (phoneDigits.StartsWith("8") && phoneDigits.Length == 11)
            phoneDigits = phoneDigits[1..];

        try
        {
            // 0) Navigate back to main chat list to reset page state
            var currentUrl = page.Url;
            if (currentUrl != "https://web.max.ru/" && !currentUrl.EndsWith("web.max.ru"))
            {
                _logger.LogInformation("Navigating back to main page from {Url}...", currentUrl);
                await page.GoToAsync(MaxWebUrl, new NavigationOptions
                {
                    WaitUntil = [WaitUntilNavigation.Networkidle2],
                    Timeout = 15_000
                });
                await Task.Delay(1000);
            }

            // 1) Click "Начать общение"
            var startBtn = await page.WaitForSelectorAsync(
                "button[aria-label='Начать общение']",
                new WaitForSelectorOptions { Timeout = 10_000 });
            if (startBtn == null)
            {
                result.Error = "Button 'Начать общение' not found";
                return result;
            }

            _logger.LogInformation("Clicking 'Начать общение'...");
            await startBtn.ClickAsync();
            await Task.Delay(1000);

            // 2) Click "Найти по номеру"
            var findByNumberBtn = await page.QuerySelectorAsync("button[aria-label='Найти по номеру']");
            if (findByNumberBtn == null)
            {
                result.Error = "Button 'Найти по номеру' not found in menu";
                return result;
            }

            _logger.LogInformation("Clicking 'Найти по номеру'...");
            await findByNumberBtn.ClickAsync();
            await Task.Delay(1000);

            // 3) Type phone number into the input field
            var phoneInput = await page.QuerySelectorAsync("form#findContact input.field");
            if (phoneInput == null)
            {
                result.Error = "Phone input field not found";
                return result;
            }

            _logger.LogInformation("Typing phone: {Phone}", phoneDigits);
            await phoneInput.TypeAsync(phoneDigits, new PuppeteerSharp.Input.TypeOptions { Delay = 50 });
            await Task.Delay(500);

            // 4) Click "Найти в MAX"
            var searchBtn = await page.EvaluateFunctionHandleAsync(@"() => {
                const spans = document.querySelectorAll('span.text');
                for (const s of spans) {
                    if (s.textContent.trim() === 'Найти в MAX') {
                        return s.closest('button') || s.parentElement;
                    }
                }
                return null;
            }") as IElementHandle;

            if (searchBtn == null)
            {
                result.Error = "Button 'Найти в MAX' not found";
                return result;
            }

            _logger.LogInformation("Clicking 'Найти в MAX'...");

            // Remember current URL before click
            var urlBefore = page.Url;

            await searchBtn.ClickAsync();

            // 5) Wait for navigation or "not found" state
            //    Success: URL changes to https://web.max.ru/{userId}
            //    Failure: stays on same page or shows error
            var foundUserId = false;
            for (int i = 0; i < 20; i++) // up to 10 seconds
            {
                await Task.Delay(500);
                var nowUrl = page.Url;

                if (nowUrl != urlBefore && nowUrl != "https://web.max.ru/")
                {
                    // URL changed — extract user ID from path
                    var uri = new Uri(nowUrl);
                    var pathSegment = uri.AbsolutePath.TrimStart('/');

                    if (!string.IsNullOrEmpty(pathSegment) && pathSegment != "not-found")
                    {
                        result.UserId = pathSegment;
                        _logger.LogInformation("Found user ID: {UserId} for phone {Phone}", pathSegment, phone);
                        foundUserId = true;
                        break;
                    }
                }

                // Check if "not found" message appeared on page
                var notFound = await page.EvaluateFunctionAsync<bool>(@"() => {
                    const body = document.body.innerText || '';
                    return body.includes('не найден') || body.includes('not found')
                        || body.includes('Пользователь не найден');
                }");

                if (notFound)
                {
                    _logger.LogInformation("User not found for phone {Phone}", phone);
                    break;
                }
            }

            if (!foundUserId)
            {
                result.Error = "User not found";
                await page.ScreenshotAsync(Path.Combine(_imgDir, "find_not_found.png"));
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "FindIdByPhone failed for {Phone}", phone);
            result.Error = ex.Message;
        }

        return result;
    }

    /// <summary>
    /// Find user ID by phone via WebSocket (opcode 46).
    /// Sends: {"ver":11,"cmd":0,"seq":N,"opcode":46,"payload":{"phone":"+7XXXXXXXXXX"}}
    /// Receives: {"ver":11,"cmd":1,"seq":N,"opcode":46,"payload":{"contact":{"id":...}}}
    /// Uses QueryObjectsAsync to find live WebSocket instances in the JS heap.
    /// </summary>
    public async Task<FindContactResult> FindIdByPhoneWsAsync(string sessionId, string phone)
    {
        var result = new FindContactResult { Phone = phone };

        if (!_activePages.TryGetValue(sessionId, out var page))
        {
            result.Error = "No active page for this session. Authenticate first.";
            return result;
        }

        // Normalize phone to +7XXXXXXXXXX format
        var normalized = phone.TrimStart('+');
        if (normalized.StartsWith("8") && normalized.Length == 11)
            normalized = "7" + normalized[1..];
        if (!normalized.StartsWith("7"))
            normalized = "7" + normalized;
        normalized = "+" + normalized;

        try
        {
            // Step 1: Find the live WebSocket connection
            // Fast path: check window.__ws from our constructor wrapper
            var wsReady = await page.EvaluateFunctionAsync<bool>(@"() => {
                return !!(window.__ws && window.__ws.readyState === 1);
            }");

            if (!wsReady)
            {
                _logger.LogInformation("window.__ws not available, searching JS heap via QueryObjects...");

                // Search the entire JS heap for WebSocket instances
                var wsPrototype = await page.EvaluateFunctionHandleAsync("() => WebSocket.prototype");
                var wsInstances = await page.QueryObjectsAsync(wsPrototype);

                wsReady = await page.EvaluateFunctionAsync<bool>(@"(instances) => {
                    for (const ws of instances) {
                        if (ws.readyState === 1) {
                            window.__ws = ws;
                            console.log('[MaxParser] Found WS via QueryObjects:', ws.url);
                            return true;
                        }
                    }
                    console.log('[MaxParser] No open WS found. Count:', instances.length,
                        'States:', instances.map(w => w.readyState));
                    return false;
                }", wsInstances);

                await wsPrototype.DisposeAsync();
                await wsInstances.DisposeAsync();

                if (wsReady)
                    _logger.LogInformation("Found open WebSocket via QueryObjects heap scan");
            }

            if (!wsReady)
            {
                result.Error = "No open WebSocket connection found";
                return result;
            }

            // Step 2: Hook response listener + send opcode 46 in one atomic call
            var seq = await page.EvaluateFunctionAsync<int>(@"(phone) => {
                if (!window.__wsResponses) window.__wsResponses = {};
                if (!window.__wsSeq) window.__wsSeq = 1000;

                // Hook response listener if not already hooked
                if (window.__ws && !window.__ws.__responseHooked) {
                    window.__ws.__responseHooked = true;
                    window.__ws.addEventListener('message', function(e) {
                        try {
                            const msg = JSON.parse(e.data);
                            if (msg.seq) window.__wsResponses[msg.seq] = msg;
                        } catch(err) {}
                    });
                }

                const seq = ++window.__wsSeq;
                const msg = JSON.stringify({ ver: 11, cmd: 0, seq: seq, opcode: 46, payload: { phone: phone } });
                window.__ws.send(msg);
                return seq;
            }", normalized);

            _logger.LogInformation("Sent WS opcode 46 for phone {Phone}, seq={Seq}", normalized, seq);

            // Step 3: Poll for response (up to 10 seconds)
            for (int i = 0; i < 20; i++)
            {
                await Task.Delay(500);

                var contactId = await page.EvaluateFunctionAsync<string?>(@"(seq) => {
                    const resp = window.__wsResponses[seq];
                    if (!resp) return null;
                    delete window.__wsResponses[seq];
                    const contact = resp.payload?.contact;
                    if (contact && contact.id) return contact.id.toString();
                    return '';  // response received but no contact
                }", seq);

                if (contactId != null)
                {
                    if (contactId != "")
                    {
                        result.UserId = contactId;
                        _logger.LogInformation("Found user ID via WS: {UserId} for phone {Phone}",
                            contactId, phone);
                    }
                    else
                    {
                        result.Error = "User not found";
                        _logger.LogInformation("WS response has no contact for phone {Phone}", phone);
                    }
                    return result;
                }
            }

            result.Error = "Timeout waiting for WS response";
            _logger.LogWarning("WS response timeout for phone {Phone}, seq={Seq}", phone, seq);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "FindIdByPhoneWs failed for {Phone}", phone);
            result.Error = ex.Message;
        }

        return result;
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var page in _activePages.Values)
        {
            try { await page.CloseAsync(); } catch { }
        }
        _activePages.Clear();
    }
}
