using System.Security.Claims;
using Dhole.DataExtraction.Api.Endpoints.Internal;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Dhole.DataExtraction.IntegrationTests;

public sealed class EnvironmentReseedScopeTests
{
    [Fact]
    public void OnlyDedicatedTechnicalCredentialIsAccepted()
    {
        var key = new string('d', 40);
        var old = new string('o', 40);
        var cfg = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["DataExtraction:Internal:EnvironmentReseedKey"] = key,
            ["INTERNAL_SERVICE_KEY"] = old
        }).Build();
        var http = new DefaultHttpContext();
        Assert.False(InternalEnvironmentRecoveryEndpoints.HasValidServiceKey(http, cfg));
        http.Request.Headers[InternalEnvironmentRecoveryEndpoints.ServiceKeyHeader] = old;
        Assert.False(InternalEnvironmentRecoveryEndpoints.HasValidServiceKey(http, cfg));
        http.Request.Headers[InternalEnvironmentRecoveryEndpoints.ServiceKeyHeader] = key;
        Assert.True(InternalEnvironmentRecoveryEndpoints.HasValidServiceKey(http, cfg));
        http.Request.Headers[InternalEnvironmentRecoveryEndpoints.ServiceKeyHeader] = new Microsoft.Extensions.Primitives.StringValues(new[] { key, key });
        Assert.False(InternalEnvironmentRecoveryEndpoints.HasValidServiceKey(http, cfg));
        http.Request.Headers[InternalEnvironmentRecoveryEndpoints.ServiceKeyHeader] = key;
        http.Request.Headers["X-Internal-Service-Key"] = old;
        Assert.False(InternalEnvironmentRecoveryEndpoints.HasValidServiceKey(http, cfg));
        http.Request.Headers.Remove("X-Internal-Service-Key");
        http.Request.Headers["Authorization"] = "Bearer test";
        Assert.False(InternalEnvironmentRecoveryEndpoints.HasValidServiceKey(http, cfg));
        http.Request.Headers.Remove("Authorization");
        http.User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim("role", "SuperAdmin") }, "test"));
        Assert.False(InternalEnvironmentRecoveryEndpoints.HasValidServiceKey(http, cfg));
        http.User = new ClaimsPrincipal(new ClaimsIdentity());
        cfg["INTERNAL_SERVICE_KEY"] = key;
        Assert.False(InternalEnvironmentRecoveryEndpoints.HasValidServiceKey(http, cfg));
    }
}
