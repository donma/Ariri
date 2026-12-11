using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Formatters;
using Microsoft.Net.Http.Headers;

namespace Ariri.Api.ControlPlane;

/// <summary>
/// JSON formatter used only by <c>/api/cp</c>.
///
/// The legacy contract requires PascalCase property names and it is configured globally on MVC, so it
/// cannot be relaxed for the whole application without breaking byte-compatibility. The control plane
/// is a new surface with no such constraint, so it gets a second formatter with web defaults
/// (camelCase) that only claims requests under <c>/api/cp</c>; everything else falls through to the
/// legacy formatter unchanged.
/// </summary>
public sealed class ControlPlaneJsonOutputFormatter : TextOutputFormatter
{
    private static readonly PathString ControlPlaneRoot = new("/api/cp");

    private readonly JsonSerializerOptions _options;

    public ControlPlaneJsonOutputFormatter()
    {
        _options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            // The control plane is a machine-facing API; indentation is not worth the bytes.
            WriteIndented = false,
        };

        SupportedEncodings.Add(Encoding.UTF8);
        SupportedEncodings.Add(Encoding.Unicode);
        SupportedMediaTypes.Add(MediaTypeHeaderValue.Parse("application/json"));
        SupportedMediaTypes.Add(MediaTypeHeaderValue.Parse("text/json"));
    }

    protected override bool CanWriteType(Type? type) => true;

    public override bool CanWriteResult(OutputFormatterCanWriteContext context) =>
        context.HttpContext.Request.Path.StartsWithSegments(ControlPlaneRoot)
        && base.CanWriteResult(context);

    public override async Task WriteResponseBodyAsync(OutputFormatterWriteContext context, Encoding selectedEncoding)
    {
        var response = context.HttpContext.Response;
        await JsonSerializer.SerializeAsync(
                response.Body,
                context.Object,
                context.ObjectType ?? typeof(object),
                _options,
                context.HttpContext.RequestAborted)
            .ConfigureAwait(false);
    }
}