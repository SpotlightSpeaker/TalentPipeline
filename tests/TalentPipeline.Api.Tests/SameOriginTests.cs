using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace TalentPipeline.Api.Tests;

// Session cookies are SameSite=Strict, and every state-changing API request must also come from the pilot's own
// origin: a request another site makes the browser send is refused before it reaches sign-in or the endpoint.
public sealed partial class SameOriginTests(PilotApplication application) : IClassFixture<PilotApplication>
{
    private static readonly string[] UnsafeMethods = ["POST", "PUT", "PATCH", "DELETE"];

    [Theory]
    [InlineData("Origin", "https://evil.example")]
    [InlineData("Sec-Fetch-Site", "cross-site")]
    [InlineData("Sec-Fetch-Site", "same-site")]
    public async Task Every_state_changing_api_endpoint_refuses_cross_origin_requests(string header, string value)
    {
        using var client = application.CreateSession();
        var routes = MutatingRoutes();
        Assert.Contains(routes, route => route.Path.StartsWith("/api/referrals/", StringComparison.Ordinal));
        Assert.Contains(routes, route => route.Path.StartsWith("/api/feedback/meetings/", StringComparison.Ordinal));

        var allowed = new List<string>();
        foreach (var (method, path) in routes)
        {
            using var request = new HttpRequestMessage(new HttpMethod(method), path) { Content = JsonContent.Create(new { }) };
            request.Headers.Add(header, value);
            using var response = await client.SendAsync(request);
            if (response.StatusCode != HttpStatusCode.Forbidden)
                allowed.Add($"{method} {path} -> {(int)response.StatusCode}");
        }

        Assert.Empty(allowed);
    }

    [Fact]
    public async Task Same_origin_requests_and_reads_still_reach_the_endpoint()
    {
        using var client = application.CreateSession();
        using var login = new HttpRequestMessage(HttpMethod.Post, "/api/identity/login")
        {
            Content = JsonContent.Create(new { login = "nobody@example.test", password = "Wrong!Password2026" })
        };
        login.Headers.Add("Origin", "https://localhost");
        login.Headers.Add("Sec-Fetch-Site", "same-origin");
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(login)).StatusCode);

        using var read = new HttpRequestMessage(HttpMethod.Get, "/api/events");
        read.Headers.Add("Sec-Fetch-Site", "cross-site");
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(read)).StatusCode);
    }

    private (string Method, string Path)[] MutatingRoutes() =>
        application.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(endpoint => endpoint.RoutePattern.RawText?.TrimStart('/').StartsWith("api/", StringComparison.Ordinal) == true)
            .SelectMany(endpoint => (endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? [])
                .Where(UnsafeMethods.Contains)
                .Select(method => (method, "/" + Parameter().Replace(endpoint.RoutePattern.RawText!.TrimStart('/'),
                    match => match.Value.Contains(":guid") ? Guid.NewGuid().ToString() : "1"))))
            .Distinct().ToArray();

    [GeneratedRegex(@"\{[^}]+\}")]
    private static partial Regex Parameter();
}
