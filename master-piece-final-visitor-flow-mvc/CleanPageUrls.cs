using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Routing.Patterns;

namespace SkillsSwap;

internal static class CleanPageUrls
{
    public static void UseCleanPageUrls(this WebApplication app)
    {
        var routes = (IEndpointRouteBuilder)app;
        var pages = new Lazy<Dictionary<string, string>>(() => routes.DataSources
            .SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>()
            .Where(endpoint => endpoint.Metadata.GetMetadata<ControllerActionDescriptor>() is not null &&
                endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods.Contains(HttpMethods.Get) == true &&
                endpoint.RoutePattern.PathSegments.All(segment => segment.Parts.All(part => part is RoutePatternLiteralPart)))
            .Select(endpoint => "/" + endpoint.RoutePattern.RawText!.TrimStart('/'))
            .Where(path => path.EndsWith(".html", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToDictionary(path => path[..^5], StringComparer.OrdinalIgnoreCase));

        app.Use(async (context, next) =>
        {
            var path = context.Request.Path.Value ?? string.Empty;
            if (pages.Value.TryGetValue(path, out var legacyPath))
            {
                // MVC and its existing policies still receive their original route.
                context.Request.Path = new PathString(legacyPath);
            }
            else if (HttpMethods.IsGet(context.Request.Method) &&
                path.EndsWith(".html", StringComparison.OrdinalIgnoreCase) &&
                pages.Value.TryGetValue(path[..^5], out legacyPath))
            {
                var cleanPath = context.Request.PathBase.Add(new PathString(legacyPath[..^5]));
                context.Response.Redirect(cleanPath.ToUriComponent() + context.Request.QueryString.ToUriComponent());
                return;
            }

            await next(context);
        });
    }
}
