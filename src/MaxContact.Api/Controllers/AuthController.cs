using MaxContact.Core.Models;
using MaxContact.Core.Services;
using Microsoft.AspNetCore.Mvc;

namespace MaxContact.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
public class AuthController : ControllerBase
{
    private readonly MaxAuthService _authService;
    private readonly ILogger<AuthController> _logger;

    public AuthController(MaxAuthService authService, ILogger<AuthController> logger)
    {
        _authService = authService;
        _logger = logger;
    }

    /// <summary>
    /// Start a new QR auth session. Returns QR code data for scanning.
    /// </summary>
    [HttpPost("start")]
    public async Task<IActionResult> StartAuth([FromQuery] string? sessionId = null)
    {
        _logger.LogInformation("Starting auth session (requested id: {Id})", sessionId ?? "auto");

        var session = await _authService.StartAuthSessionAsync(sessionId);

        // Print QR to console as well
        if (session.CurrentQr != null)
        {
            MaxAuthService.PrintQrToConsole(session.CurrentQr);
        }

        return Ok(new AuthStartResponse
        {
            SessionId = session.SessionId,
            Status = session.Status.ToString(),
            QrValue = session.CurrentQr?.QrValue
        });
    }

    /// <summary>
    /// Get current QR code for a session. QR may refresh periodically.
    /// </summary>
    [HttpGet("qr/{sessionId}")]
    public async Task<IActionResult> GetQr(string sessionId)
    {
        var qr = await _authService.GetCurrentQrAsync(sessionId);
        if (qr == null)
            return NotFound(new { error = "Session not found or QR not available" });

        return Ok(new QrResponse
        {
            SessionId = qr.SessionId,
            QrValue = qr.QrValue,
            ExtractedAt = qr.ExtractedAt
        });
    }

    /// <summary>
    /// Check auth status. Poll this after QR is displayed.
    /// </summary>
    [HttpGet("status/{sessionId}")]
    public async Task<IActionResult> GetStatus(string sessionId)
    {
        var session = await _authService.GetSessionAsync(sessionId);
        if (session == null)
            return NotFound(new { error = "Session not found" });

        return Ok(new AuthStatusResponse
        {
            SessionId = session.SessionId,
            Status = session.Status.ToString(),
            AuthenticatedAt = session.AuthenticatedAt
        });
    }

    /// <summary>
    /// Long-poll endpoint. Waits up to 2 minutes for user to scan QR.
    /// </summary>
    [HttpPost("wait/{sessionId}")]
    public async Task<IActionResult> WaitForAuth(string sessionId, CancellationToken ct)
    {
        var success = await _authService.WaitForAuthAsync(sessionId, ct);
        var session = await _authService.GetSessionAsync(sessionId);

        return Ok(new AuthStatusResponse
        {
            SessionId = sessionId,
            Status = session?.Status.ToString() ?? "Unknown",
            AuthenticatedAt = session?.AuthenticatedAt
        });
    }

    /// <summary>
    /// Find a user ID by phone number. Requires an authenticated session.
    /// </summary>
    [HttpPost("findIdByPhone/{sessionId}")]
    public async Task<IActionResult> FindIdByPhone(string sessionId, [FromBody] FindByPhoneRequest request)
    {
        _logger.LogInformation("FindIdByPhone: session={SessionId}, phone={Phone}", sessionId, request.Phone);

        var result = await _authService.FindIdByPhoneAsync(sessionId, request.Phone);

        if (!result.Found)
            return NotFound(new { error = result.Error ?? "User not found", phone = result.Phone });

        return Ok(new { userId = result.UserId, phone = result.Phone });
    }

    /// <summary>
    /// Find a user ID by phone via WebSocket (opcode 46). Faster than UI-based search.
    /// </summary>
    [HttpPost("findIdByPhoneWs/{sessionId}")]
    public async Task<IActionResult> FindIdByPhoneWs(string sessionId, [FromBody] FindByPhoneRequest request)
    {
        _logger.LogInformation("FindIdByPhoneWs: session={SessionId}, phone={Phone}", sessionId, request.Phone);

        var result = await _authService.FindIdByPhoneWsAsync(sessionId, request.Phone);

        if (!result.Found)
            return NotFound(new { error = result.Error ?? "User not found", phone = result.Phone });

        return Ok(new { userId = result.UserId, phone = result.Phone });
    }
}

public class FindByPhoneRequest
{
    public string Phone { get; set; } = string.Empty;
}

public class AuthStartResponse
{
    public string SessionId { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string? QrValue { get; set; }
}

public class QrResponse
{
    public string SessionId { get; set; } = string.Empty;
    public string? QrValue { get; set; }
    public DateTime ExtractedAt { get; set; }
}

public class AuthStatusResponse
{
    public string SessionId { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public DateTime? AuthenticatedAt { get; set; }
}
