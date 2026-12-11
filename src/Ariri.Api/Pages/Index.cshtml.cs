using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Ariri.Api.Pages;

public sealed class IndexModel : PageModel
{
    private readonly ILogger<IndexModel> _logger;

    public IndexModel(ILogger<IndexModel> logger)
    {
        _logger = logger;
    }

    public void OnGet()
    {
    }
}
