using Dhole.DataExtraction.Api.Endpoints;
using Dhole.DataExtraction.Persistence.DbContexts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Dhole.DataExtraction.IntegrationTests;

[TestClass]
public sealed class RealtimeRecoveryGranularScopeTests
{
    [TestMethod]
    public async Task RecoveryRoutesKeepLegacyAndSeparateResourcePolicies()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Services.AddAuthorization();
        builder.Services.AddScoped<ServiceDbContext>(_ => throw new InvalidOperationException("Metadata only"));
        await using var app = builder.Build();
        app.MapRealtimeAccessEndpoints();
        var expected = new[] { "execution", "emailjob", "airequest" };
        var endpoints = ((IEndpointRouteBuilder)app).DataSources.SelectMany(x => x.Endpoints).OfType<RouteEndpoint>().ToArray();
        Assert.AreEqual(expected.Length, endpoints.Length);
        foreach (var resource in expected)
        {
            var endpoint = endpoints.Single(x => x.RoutePattern.RawText!.TrimStart('/') == $"api/data-extraction/realtime-access/{resource}/{{id:guid}}");
            var policies = endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>().Select(x => x.Policy).Where(x => !string.IsNullOrEmpty(x)).ToArray();
            CollectionAssert.AreEquivalent(new[] { "Scope:data-extraction.email-extractions.view", $"Scope:dhole.data-extraction.realtime-access.{resource}.view" }, policies);
            Assert.IsNull(endpoint.Metadata.GetMetadata<IAllowAnonymous>());
        }
    }
}
