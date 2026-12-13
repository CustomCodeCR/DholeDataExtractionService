using System.Security.Claims;
using Dhole.DataExtraction.Api.Endpoints.Internal;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;

namespace Dhole.DataExtraction.IntegrationTests;

[TestClass]
public sealed class EnvironmentReseedScopeTests
{
    [TestMethod]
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
        Assert.IsFalse(InternalEnvironmentRecoveryEndpoints.HasValidServiceKey(http, cfg));
        http.Request.Headers[InternalEnvironmentRecoveryEndpoints.ServiceKeyHeader] = old;
        Assert.IsFalse(InternalEnvironmentRecoveryEndpoints.HasValidServiceKey(http, cfg));
        http.Request.Headers[InternalEnvironmentRecoveryEndpoints.ServiceKeyHeader] = key;
        Assert.IsTrue(InternalEnvironmentRecoveryEndpoints.HasValidServiceKey(http, cfg));
        http.Request.Headers[InternalEnvironmentRecoveryEndpoints.ServiceKeyHeader] = new Microsoft.Extensions.Primitives.StringValues(new[] { key, key });
        Assert.IsFalse(InternalEnvironmentRecoveryEndpoints.HasValidServiceKey(http, cfg));
        http.Request.Headers[InternalEnvironmentRecoveryEndpoints.ServiceKeyHeader] = key;
        http.Request.Headers["X-Internal-Service-Key"] = old;
        Assert.IsFalse(InternalEnvironmentRecoveryEndpoints.HasValidServiceKey(http, cfg));
        http.Request.Headers.Remove("X-Internal-Service-Key");
        http.Request.Headers["Authorization"] = "Bearer test";
        Assert.IsFalse(InternalEnvironmentRecoveryEndpoints.HasValidServiceKey(http, cfg));
        http.Request.Headers.Remove("Authorization");
        http.User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim("role", "SuperAdmin") }, "test"));
        Assert.IsFalse(InternalEnvironmentRecoveryEndpoints.HasValidServiceKey(http, cfg));
        http.User = new ClaimsPrincipal(new ClaimsIdentity());
        cfg["INTERNAL_SERVICE_KEY"] = key;
        Assert.IsFalse(InternalEnvironmentRecoveryEndpoints.HasValidServiceKey(http, cfg));
    }
}
