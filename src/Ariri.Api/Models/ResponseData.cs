namespace Ariri.Api.Models;

/// <summary>Legacy GetFullData payload. Property order is part of the signed JSON contract.</summary>
public class ResponseDataInfo
{
    public string? Id { get; set; }

    public string? Data { get; set; }

    public string? Ext1 { get; set; }

    public string? Ext2 { get; set; }

    public string? Ext3 { get; set; }

    public string? Group { get; set; }
}

/// <summary>Legacy IsDataExist payload.</summary>
public class ResponseDataExist
{
    public bool IsInCache { get; set; }

    public bool IsInStorage { get; set; }
}
