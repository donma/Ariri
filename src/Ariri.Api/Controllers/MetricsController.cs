using Ariri.Api.Hosting;
using Microsoft.AspNetCore.Mvc;

namespace Ariri.Api.Controllers;

/// <summary>
/// Protected management surface. It is intentionally separate from /api/Op and /api/Qu so the legacy
/// responses, routes and signed payloads are never touched by new functionality.
/// A bearer-style shared secret (Metrics:Token) is required; the endpoint is off when unset.
/// </summary>
[Route("api/Ariri/metrics")]
[ApiController]
public sealed class MetricsController : ControllerBase
{
    private readonly MetricsCollector _metrics;
    private readonly IConfiguration _configuration;

    public MetricsController(MetricsCollector metrics, IConfiguration configuration)
    {
        _metrics = metrics;
        _configuration = configuration;
    }

    [HttpGet]
    public IActionResult Get()
    {
        // Never compare against a token that isn't configured, and never log the supplied value.
        var expectedToken = _configuration["Metrics:Token"];
        if (string.IsNullOrEmpty(expectedToken))
        {
            return NotFound();
        }

        var supplied = Request.Headers["X-Ariri-Metrics-Token"].ToString();
        if (!string.Equals(supplied, expectedToken, StringComparison.Ordinal))
        {
            return Unauthorized();
        }

        return Ok(_metrics.Snapshot());
    }
}
