namespace MaxContact.Core.Models;

public class FindContactResult
{
    public string Phone { get; set; } = string.Empty;
    public string? UserId { get; set; }
    public string? Error { get; set; }
    public bool Found => UserId != null;
}
