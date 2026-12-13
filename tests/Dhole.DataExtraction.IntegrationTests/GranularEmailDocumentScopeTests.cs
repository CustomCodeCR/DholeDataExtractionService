using Dhole.DataExtraction.Api.Endpoints;
using Dhole.DataExtraction.Api.Endpoints.Emails;
using Dhole.DataExtraction.Application.Abstractions.Emails;
using Dhole.DataExtraction.Application.Abstractions.Extraction;
using Dhole.DataExtraction.Application.Abstractions.Messaging;
using Dhole.DataExtraction.Application.Abstractions.Services;
using Dhole.DataExtraction.Persistence.DbContexts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Dhole.DataExtraction.IntegrationTests;

[TestClass]
public sealed class GranularEmailDocumentScopeTests
{
    [TestMethod]
    public async Task EveryEmailAndDocumentOperationHasDistinctScope()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Services.AddAuthorization();
        builder.Services.AddScoped<ServiceDbContext>(_ => throw new InvalidOperationException("Metadata only"));
        builder.Services.AddScoped<IEmailRateClassifier>(_ => throw new InvalidOperationException("Metadata only"));
        builder.Services.AddScoped<IIntegrationEventOutboxWriter>(_ => throw new InvalidOperationException("Metadata only"));
        builder.Services.AddScoped<IDocumentExtractorFactory>(_ => throw new InvalidOperationException("Metadata only"));
        builder.Services.AddScoped<IAiEmailContentReader>(_ => throw new InvalidOperationException("Metadata only"));
        await using var app = builder.Build();
        app.MapEmailIngestionEndpoints();
        app.MapTabularExtractionEndpoints();
        app.MapLogisticsDocumentEndpoints();
        var expected = new Dictionary<string, string>
        {
            ["GET /api/data-extraction/email/accounts"] = "Scope:dhole.data-extraction.email-accounts.view",
            ["POST /api/data-extraction/email/accounts"] = "Scope:dhole.data-extraction.email-accounts.create",
            ["PUT /api/data-extraction/email/accounts/{id:guid}"] = "Scope:dhole.data-extraction.email-accounts.edit",
            ["PATCH /api/data-extraction/email/accounts/{id:guid}/active"] = "Scope:dhole.data-extraction.email-accounts.set-active",
            ["DELETE /api/data-extraction/email/accounts/{id:guid}"] = "Scope:dhole.data-extraction.email-accounts.delete",
            ["GET /api/data-extraction/email/messages"] = "Scope:dhole.data-extraction.email-messages.view",
            ["GET /api/data-extraction/email/pricing-imports/{pricingImportBatchId:guid}/source"] = "Scope:dhole.data-extraction.pricing-imports.view-email-source",
            ["GET /api/data-extraction/email/messages/{id:guid}"] = "Scope:dhole.data-extraction.email-messages.view-detail",
            ["POST /api/data-extraction/email/messages/{id:guid}/ignore"] = "Scope:dhole.data-extraction.email-messages.ignore",
            ["POST /api/data-extraction/email/messages/{id:guid}/reprocess"] = "Scope:dhole.data-extraction.email-messages.reprocess",
            ["POST /api/data-extraction/email/extraction-jobs/{jobId:guid}/send-to-pricing"] = "Scope:dhole.data-extraction.email-extractions.send-to-pricing",
            ["GET /api/data-extraction/email/extraction-jobs"] = "Scope:dhole.data-extraction.email-extractions.view",
            ["POST /api/data-extraction/tabular/extract"] = "Scope:dhole.data-extraction.tabular.extract",
            ["POST /api/data-extraction/documents/analyze"] = "Scope:dhole.data-extraction.documents.analyze",
        };
        var endpoints = ((IEndpointRouteBuilder)app).DataSources.SelectMany(s => s.Endpoints).OfType<RouteEndpoint>().ToArray();
        Assert.AreEqual(expected.Count, endpoints.Length);
        foreach (var endpoint in endpoints)
        {
            var method = endpoint.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods.Single();
            var key = method + " /" + endpoint.RoutePattern.RawText!.TrimStart('/');
            Assert.IsTrue(expected.TryGetValue(key, out var scope), key);
            var policies = endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>().Select(x => x.Policy).Where(x => !string.IsNullOrEmpty(x)).ToArray();
            CollectionAssert.AreEqual(new[] { scope }, policies, key);
            Assert.IsNull(endpoint.Metadata.GetMetadata<IAllowAnonymous>(), key);
        }
        Assert.AreEqual(expected.Count, expected.Values.Distinct().Count());
    }
}
