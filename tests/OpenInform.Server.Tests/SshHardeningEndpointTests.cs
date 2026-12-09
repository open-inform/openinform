using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using OpenInform.Server.Endpoints;

namespace OpenInform.Server.Tests;

public sealed class SshHardeningEndpointTests
{
    [Fact]
    public async Task MutationsRequireStepUpAndReadOnlyOperationsDoNot()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Services.AddRouting();
        await using var app = builder.Build();
        app.MapSshHardeningEndpoints();

        var endpoints = ((IEndpointRouteBuilder)app).DataSources
            .SelectMany(source => source.Endpoints)
            .Cast<RouteEndpoint>()
            .ToArray();
        var start = Find(endpoints, "/api/devices/{mac}/ssh/hardening", "POST");
        var cancel = Find(endpoints, "/api/devices/{mac}/ssh/hardening/cancel", "POST");
        var status = Find(endpoints, "/api/devices/{mac}/ssh/hardening", "GET");
        var plan = Find(endpoints, "/api/devices/{mac}/ssh/hardening/plan", "GET");

        Assert.Equal(SshHardeningEndpoints.StepUpPolicy, AuthorizationPolicy(start));
        Assert.Equal(SshHardeningEndpoints.StepUpPolicy, AuthorizationPolicy(cancel));
        Assert.Null(AuthorizationPolicy(status));
        Assert.Null(AuthorizationPolicy(plan));
        Assert.Equal("SecurityAdminStepUp", SshHardeningEndpoints.StepUpPolicy);
    }

    private static RouteEndpoint Find(RouteEndpoint[] endpoints, string pattern, string method) =>
        Assert.Single(endpoints, endpoint =>
            endpoint.RoutePattern.RawText?.TrimEnd('/') == pattern &&
            endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods.Contains(method) == true);

    private static string? AuthorizationPolicy(RouteEndpoint endpoint) =>
        endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>().SingleOrDefault()?.Policy;
}
