namespace TalentPipeline.Infrastructure;

/// <summary>
/// State-changing API requests are accepted only from the pilot's own origin. Session cookies are SameSite=Strict,
/// and multipart uploads carry no antiforgery token, so this also refuses a sibling origin reusing the cookie.
/// Browsers send Origin on cross-origin and non-GET requests and Sec-Fetch-Site on every request; clients that send
/// neither (such as the API tests) are not browsers acting for another site.
/// </summary>
public static class SameOrigin
{
    public static bool IsCrossOrigin(HttpRequest request) =>
        (request.Headers.TryGetValue("Origin", out var origin)
            && !string.Equals(origin.ToString(), $"{request.Scheme}://{request.Host}", StringComparison.OrdinalIgnoreCase))
        || (request.Headers["Sec-Fetch-Site"] is { Count: > 0 } fetchSite && fetchSite != "same-origin");

    /// <summary>
    /// Refuses every cross-origin POST, PUT, PATCH, or DELETE under /api with 403, before sign-in or the endpoint
    /// runs, so no state-changing endpoint can be added without the check.
    /// </summary>
    public static IApplicationBuilder UseSameOriginWrites(this IApplicationBuilder app) =>
        app.Use(async (context, next) =>
        {
            var request = context.Request;
            if (request.Path.StartsWithSegments("/api") && !HttpMethods.IsGet(request.Method)
                && !HttpMethods.IsHead(request.Method) && !HttpMethods.IsOptions(request.Method)
                && IsCrossOrigin(request))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }

            await next(context);
        });
}
