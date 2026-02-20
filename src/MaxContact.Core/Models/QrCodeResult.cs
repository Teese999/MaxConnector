namespace MaxContact.Core.Models;

public class QrCodeResult
{
    public string SessionId { get; set; } = string.Empty;
    public string? QrValue { get; set; }
    public string? SvgContent { get; set; }
    public DateTime ExtractedAt { get; set; } = DateTime.UtcNow;
}
