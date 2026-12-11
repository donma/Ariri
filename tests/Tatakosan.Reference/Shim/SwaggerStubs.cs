// Swagger/documentation stand-ins for the golden master.
//
// The upstream Startup.cs calls AddSwaggerDocument / UseOpenApi / UseSwaggerUi3 from NSwag 13. Rather
// than dragging an old NSwag assembly into the test process (it would be unified with the modern NSwag
// that Ariri.Api references, and NSwag 13's UseSwaggerUi3 no longer exists in 14), these stubs satisfy
// the exact call shapes. Swagger is *not* part of the API contract being compared; the document
// endpoints are covered by Ariri's own contract tests.
using System;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace NSwag.AspNetCore
{
    public class AspNetCoreOpenApiDocumentGeneratorSettings
    {
        public string Title { get; set; }

        public string Version { get; set; }

        public string Description { get; set; }
    }

    public class SwaggerUi3Settings
    {
        public string Path { get; set; }

        public string DocumentPath { get; set; }
    }
}

namespace Microsoft.Extensions.DependencyInjection
{
    public static class ReferenceSwaggerServiceExtensions
    {
        public static IServiceCollection AddSwaggerDocument(
            this IServiceCollection services,
            Action<NSwag.AspNetCore.AspNetCoreOpenApiDocumentGeneratorSettings> configure = null)
        {
            configure?.Invoke(new NSwag.AspNetCore.AspNetCoreOpenApiDocumentGeneratorSettings());
            return services;
        }
    }
}

namespace Microsoft.AspNetCore.Builder
{
    public static class ReferenceSwaggerApplicationBuilderExtensions
    {
        public static IApplicationBuilder UseOpenApi(this IApplicationBuilder app)
        {
            // Document endpoints are intentionally not served by the golden master.
            return app;
        }

        public static IApplicationBuilder UseSwaggerUi3(
            this IApplicationBuilder app,
            Action<NSwag.AspNetCore.SwaggerUi3Settings> configure = null)
        {
            configure?.Invoke(new NSwag.AspNetCore.SwaggerUi3Settings());
            return app;
        }
    }
}