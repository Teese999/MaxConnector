namespace MaxContact.Core.Models;

public class AuthSession
{
    public string SessionId { get; set; } = Guid.NewGuid().ToString("N");
    public AuthStatus Status { get; set; } = AuthStatus.Pending;
    public QrCodeResult? CurrentQr { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? AuthenticatedAt { get; set; }
    public string? UserDataDir { get; set; }
}

public enum AuthStatus
{
    Pending,
    QrReady,
    Authenticated,
    Failed
}
