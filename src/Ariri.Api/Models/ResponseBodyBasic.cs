namespace Ariri.Api.Models;

/// <summary>
/// Legacy response envelope. Property order (Status, Code, Message, TimeStamp, then Content, Sign)
/// matches the original class and therefore the System.Text.Json serialized byte order.
/// Nothing is initialized: the legacy code left unset properties null and clients may rely on it.
/// </summary>
public class ResponseBody
{
    /// <summary>error, warning</summary>
    public string? Status { get; set; }

    /// <summary>錯誤代碼</summary>
    public string? Code { get; set; }

    /// <summary>錯誤訊息</summary>
    public string? Message { get; set; }

    public string? TimeStamp { get; set; }
}

public class ResponseBodyBasic<T> : ResponseBody
{
    public T? Content { get; set; }

    public string? Sign { get; set; }
}
