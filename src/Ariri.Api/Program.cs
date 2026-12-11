using System.Globalization;
using Ariri.Api.Configuration;
using Ariri.Api.ControlPlane;
using Ariri.Api.Hosting;
using Ariri.Core.Admin;
using Microsoft.Extensions.Options;

WebApplicationBuilder builder;

// Deployment culture must match the legacy site: Table names use culture-sensitive ToLower() and
// response Ids use culture-sensitive ToUpper(). Legacy:Culture pins it explicitly; the invariant
// culture is never forced.
ApplyCulture(Environment.GetEnvironmentVariable("ARIRI_CULTURE") ?? "zh-TW");

try
{
    builder = WebApplication.CreateBuilder(args);
}
catch (Exception ex)
{
    Console.Error.WriteLine($"Ariri failed to start: {ex.Message}");
    return 1;
}

var culture = builder.Configuration["Legacy:Culture"];
if (!string.IsNullOrWhiteSpace(culture))
{
    ApplyCulture(culture);
}

builder.Services.AddControllers().AddJsonOptions(opts =>
{
    // Legacy contract: PascalCase property names, nulls serialized as null.
    opts.JsonSerializerOptions.PropertyNamingPolicy = null;
    opts.JsonSerializerOptions.DictionaryKeyPolicy = null;
    opts.JsonSerializerOptions.PropertyNameCaseInsensitive = true;
});

// The legacy project had Nullable disabled, so ASP.NET Core never treated a non-nullable [FromBody]
// parameter as implicitly required. .NET 10 does, which would add an extra "src field is required"
// model error to every automatic 400. Disable the convention to keep the original 400 payload.
builder.Services.Configure<Microsoft.AspNetCore.Mvc.MvcOptions>(options =>
{
    options.SuppressImplicitRequiredAttributeForNonNullableReferenceTypes = true;

    // The control plane is a new surface with no legacy naming constraint, so it emits camelCase for
    // the SPA and for programmatic clients. The formatter only claims /api/cp; every other path keeps
    // the PascalCase legacy formatter, so the compatibility contract is untouched.
    options.OutputFormatters.Insert(0, new Ariri.Api.ControlPlane.ControlPlaneJsonOutputFormatter());
});

builder.Services.AddRazorPages();
builder.Services.AddLegacyStorage(builder.Configuration);
builder.Services.AddControlPlane();

builder.Services.Configure<HostOptions>(options =>
{
    options.ShutdownTimeout = TimeSpan.FromSeconds(
        builder.Configuration.GetSection("Writer").GetValue<int?>("ShutdownDrainSeconds") ?? 30 + 5);
});

var app = builder.Build();
var legacy = app.Services.GetRequiredService<LegacyOptions>();

// Force construction at startup: a bad path, a missing DB file, a rejected PRAGMA or a second process
// holding the deployment lock must fail immediately instead of on the first request.
_ = app.Services.GetRequiredService<StorageRuntime>();
var metrics = app.Services.GetRequiredService<MetricsCollector>();

// Bootstrap the control plane: schema v2 is already applied by the runtime, so ensure the default
// admin account exists and warn while the upstream sample secrets are still in place.
var users = app.Services.GetRequiredService<IAdminUserStore>();
if (users.EnsureDefaultUser())
{
    Console.WriteLine(
        "Control plane initialised with the default account 'admin'. " +
        "You MUST sign in to /cp/ and change the password before exposing this server.");
}

var secrets = app.Services.GetRequiredService<ILegacySecretStore>();
if (secrets.HashTokenIsSample || secrets.SignatureSaltIsSample || secrets.ClearTokenIsSample)
{
    Console.WriteLine(
        "WARNING: legacy signing material still uses the upstream sample values " +
        "(HashToken/SignatureSalt/ClearToken). Rotate them from /cp/ before production.");
}

if (legacy.UseHttpsRedirection)
{
    // Kept only for deployments that really serve HTTPS on the same host. The original site terminated
    // TLS at the proxy, so enabling it unconditionally would add a 307 the legacy contract never had.
    app.UseHttpsRedirection();
}

if (legacy.MaxRequestBodyBytes > 0)
{
    app.Use(async (context, next) =>
    {
        if (context.Request.ContentLength is { } length && length > legacy.MaxRequestBodyBytes)
        {
            context.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
            return;
        }

        await next(context);
    });
}

// Request timing for metrics only; it never modifies the response.
app.Use(async (context, next) =>
{
    var start = System.Diagnostics.Stopwatch.GetTimestamp();
    var failed = false;
    try
    {
        await next(context);
        failed = context.Response.StatusCode >= 500;
    }
    catch
    {
        failed = true;
        throw;
    }
    finally
    {
        var elapsed = (System.Diagnostics.Stopwatch.GetTimestamp() - start) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        metrics.RecordRequest(elapsed, failed);
    }
});

// /cp without a trailing slash must not 404. This is plain middleware rather than a route because
// ASP.NET route matching ignores the trailing slash: an endpoint mapped to "/cp" would also match
// "/cp/" and redirect to itself forever.
app.Use(async (context, next) =>
{
    if (context.Request.Path.Equals(new PathString("/cp")))
    {
        context.Response.Redirect("/cp/", permanent: false);
        return;
    }

    await next(context);
});

app.UseDefaultFiles();
app.UseStaticFiles();
app.UseRouting();
app.UseAuthorization();

// Swagger was removed by request. The API contract is documented at /cp/docs, which is generated from
// the same source and can be copied or downloaded for other agents.
app.MapRazorPages();
app.MapControllers();

var lifetime = app.Services.GetRequiredService<IHostApplicationLifetime>();
lifetime.ApplicationStopping.Register(() => Console.WriteLine("Ariri is draining the write queue..."));

try
{
    await app.RunAsync();
    return 0;
}
catch (Exception ex)
{
    Console.Error.WriteLine($"Ariri terminated unexpectedly: {ex.Message}");
    return 1;
}

static void ApplyCulture(string name)
{
    try
    {
        var cultureInfo = CultureInfo.GetCultureInfo(name);
        CultureInfo.DefaultThreadCurrentCulture = cultureInfo;
        CultureInfo.DefaultThreadCurrentUICulture = cultureInfo;
        Thread.CurrentThread.CurrentCulture = cultureInfo;
        Thread.CurrentThread.CurrentUICulture = cultureInfo;
    }
    catch (CultureNotFoundException)
    {
        Console.Error.WriteLine($"Unknown culture '{name}'; keeping the current culture. ToLower()/ToUpper() results may differ from the legacy site.");
    }
}

/// <summary>Exposed so <c>WebApplicationFactory</c> can host the real startup path in tests.</summary>
public partial class Program;
