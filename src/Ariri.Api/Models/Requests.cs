namespace Ariri.Api.Models;

/// <summary>
/// Legacy request DTOs. Every field is <c>string?</c>: the original allowed omitted fields and used
/// <c>string.IsNullOrEmpty</c> checks. Never annotate these with [Required]; doing so would change
/// the automatic model validation behaviour of the old service.
/// </summary>
public class RequestUpdateData
{
    public string? Id { get; set; }

    public string? Data { get; set; }

    public string? Ext1 { get; set; }

    public string? Ext2 { get; set; }

    public string? Ext3 { get; set; }

    public string? Group { get; set; }

    public string? Table { get; set; }

    public string? Sign { get; set; }
}

public class RequestDeleteData
{
    public string? Table { get; set; }

    public string? Group { get; set; }

    public string? Id { get; set; }

    public string? Sign { get; set; }
}

public class RequestCreateTable
{
    public string? Table { get; set; }

    public string? Sign { get; set; }
}

public class RequestIsTableExist
{
    public string? Table { get; set; }

    public string? Sign { get; set; }
}

public class RequestQueryDataFull
{
    public string? Table { get; set; }

    public string? Group { get; set; }

    public string? Id { get; set; }

    public string? Sign { get; set; }
}

public class RequestIsDataExist
{
    public string? Table { get; set; }

    public string? Group { get; set; }

    public string? Id { get; set; }

    public string? Sign { get; set; }
}
