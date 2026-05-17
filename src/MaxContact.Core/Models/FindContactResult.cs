namespace MaxContact.Core.Models;

public class FindContactResult
{
    public string Phone { get; set; } = string.Empty;
    public string? UserId { get; set; }
    public string? Error { get; set; }
    public bool Found => UserId != null;

    /// <summary>
    /// Результат отправки сообщения. Заполняется, только когда был передан текст.
    /// null — текст не передавался; true/false — попытка отправки состоялась.
    /// </summary>
    public bool? MessageSent { get; set; }

    /// <summary>
    /// Причина, по которой сообщение не удалось отправить.
    /// null при успехе или когда текст не передавался.
    /// </summary>
    public string? MessageError { get; set; }
}
