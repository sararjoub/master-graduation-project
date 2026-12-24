using Microsoft.AspNetCore.Mvc.ApplicationModels;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Routing;

namespace SkillsSwap;

internal sealed class CleanPageUrls : IApplicationModelConvention
{
    // These parameterized page routes predate MVC-style URLs as well.
    private static readonly HashSet<string> LegacyDetailPages = new(StringComparer.OrdinalIgnoreCase)
    {
        "/expert-applications/{id:int}",
        "/expert-applications/{id:int}/resubmit",
        "/expert-booking/confirmed/{id:long}"
    };

    private sealed record LegacyPage;

    public void Apply(ApplicationModel application)
    {
        foreach (var controller in application.Controllers)
        foreach (var action in controller.Actions)
        foreach (var selector in action.Selectors.ToArray())
        {
            var legacyRoute = selector.AttributeRouteModel;
            var legacyPath = legacyRoute?.Template;
            if (legacyRoute is null || legacyPath is null) continue;

            var isHtml = legacyPath.EndsWith(".html", StringComparison.OrdinalIgnoreCase);
            var isGet = selector.EndpointMetadata.OfType<HttpMethodAttribute>()
                .Any(attribute => attribute.HttpMethods.Contains(HttpMethods.Get));
            if (!isHtml && (!isGet || !LegacyDetailPages.Contains(legacyPath))) continue;

            var prefix = controller.RouteValues.ContainsKey("area") ? "/[area]" : string.Empty;
            var parameters = isHtml ? string.Empty : "/" + legacyPath.Split('/').Single(segment => segment.StartsWith('{'));
            var canonical = new SelectorModel(selector);
            canonical.AttributeRouteModel!.Template = prefix + "/[controller]/[action]" + parameters;
            action.Selectors.Add(canonical);

            // Old forms still execute the same action with their original HTTP method and filters.
            legacyRoute.SuppressLinkGeneration = true;
            if (isGet) selector.EndpointMetadata.Add(new LegacyPage());

            if (isHtml)
            {
                var shortAlias = new SelectorModel(selector);
                shortAlias.AttributeRouteModel!.Template = legacyPath[..^5];
                action.Selectors.Add(shortAlias);
            }
        }
    }

    public static void RedirectLegacyPages(WebApplication app)
    {
        var links = app.Services.GetRequiredService<LinkGenerator>();
        app.Use(async (context, next) =>
        {
            var endpoint = context.GetEndpoint();
            if (endpoint?.Metadata.GetMetadata<LegacyPage>() is not null &&
                endpoint.Metadata.GetMetadata<ControllerActionDescriptor>() is { } action)
            {
                var path = links.GetPathByAction(context, action.ActionName, action.ControllerName, context.Request.RouteValues);
                if (path is not null)
                {
                    context.Response.Redirect(path + context.Request.QueryString.ToUriComponent());
                    return;
                }
            }

            await next(context);
        });
    }
}
