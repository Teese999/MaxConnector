namespace MaxContact.Core;

public class MaxContactOptions
{
    public string SessionsDir { get; set; } = Path.Combine(AppContext.BaseDirectory, "sessions");
    public string ImgDir { get; set; } = Path.Combine(AppContext.BaseDirectory, "img");
    public bool PrintQrToConsole { get; set; } = true;
    public bool Headless { get; set; } = true;
    public int QrWaitTimeoutMs { get; set; } = 30_000;
    public int AuthWaitTimeoutMs { get; set; } = 120_000;
}
