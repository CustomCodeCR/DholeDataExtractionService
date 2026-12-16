using System.Security.Cryptography;
using System.Text;
using Dhole.DataExtraction.Persistence.DbContexts;
using Dhole.DataExtraction.Persistence.Seeding;
using Microsoft.EntityFrameworkCore;

namespace Dhole.DataExtraction.Api.Endpoints.Internal;

public static class InternalEnvironmentRecoveryEndpoints
{
    public const string Scope = "dhole.data-extraction.internal.environment-reseed";
    public const string ServiceKeyHeader = "X-DataExtraction-Environment-Reseed-Key";

    public static IEndpointRouteBuilder MapInternalEnvironmentRecoveryEndpoints(
        this IEndpointRouteBuilder app
    )
    {
        app.MapPost(
                "/api/internal/data-extraction/environment-reseed",
                ReseedEnvironmentAsync
            )
            .WithTags("Internal environment recovery")
            .AllowAnonymous();

        return app;
    }

    private static async Task<IResult> ReseedEnvironmentAsync(
        HttpContext httpContext,
        IConfiguration configuration,
        ServiceDbContext dbContext,
        IHostEnvironment hostEnvironment,
        CancellationToken cancellationToken
    )
    {
        if (!HasValidServiceKey(httpContext, configuration))
        {
            return Results.Unauthorized();
        }

        await dbContext.Database.MigrateAsync(cancellationToken);

        var seed = await EnvironmentDataSeeder.SynchronizeAsync(
            dbContext,
            configuration,
            cancellationToken
        );

        if (DataExtractionEnvironmentConfiguration.IsEmailIngestionEnabled(configuration))
        {
            await EmailIngestionAccountSeeder.SynchronizeAsync(
                dbContext,
                configuration,
                cancellationToken
            );
        }

        return Results.Ok(
            new
            {
                environment = hostEnvironment.EnvironmentName,
                emailAccountRestored = seed.EmailAccountRestored,
                emailAddress = seed.EmailAddress,
                emailEnabled = seed.EmailEnabled,
                secretValuesReturned = false,
                completedAtUtc = DateTimeOffset.UtcNow,
            }
        );
    }

    public static bool HasValidServiceKey(HttpContext httpContext, IConfiguration configuration)
    {
        if (httpContext.User.Identity?.IsAuthenticated == true ||
            httpContext.Request.Headers.ContainsKey("Authorization") ||
            httpContext.Request.Headers.ContainsKey("X-Internal-Service-Key"))
            return false;

        var expected = configuration["DataExtraction:Internal:EnvironmentReseedKey"];
        var provided = httpContext.Request.Headers[ServiceKeyHeader];
        if (string.IsNullOrWhiteSpace(expected) || expected.Length < 32 ||
            provided.Count != 1 || string.IsNullOrWhiteSpace(provided[0]) ||
            new[] { configuration["INTERNAL_SERVICE_KEY"], configuration["InternalServices:ServiceKey"] }
                .Any(key => string.Equals(key, expected, StringComparison.Ordinal)))
            return false;

        return CryptographicOperations.FixedTimeEquals(
            SHA256.HashData(Encoding.UTF8.GetBytes(expected)),
            SHA256.HashData(Encoding.UTF8.GetBytes(provided[0]!)));
    }
}
