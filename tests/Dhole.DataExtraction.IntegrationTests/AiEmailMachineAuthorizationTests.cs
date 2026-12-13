using Dhole.DataExtraction.Api.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;

namespace Dhole.DataExtraction.IntegrationTests;

[TestClass]
public sealed class AiEmailMachineAuthorizationTests
{
    [TestMethod]
    public void SeparateKeysRejectWrongSharedAndMixedCredentials()
    {
        var read = new string('a', 32);
        var reconcile = new string('b', 32);
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> {
            ["DataExtraction:Internal:AiEmailReadKey"] = read,
            ["DataExtraction:Internal:AiEmailReconcileKey"] = reconcile
        }).Build();
        var http = new DefaultHttpContext();
        Assert.IsFalse(AiEmailMachineAuthorization.Allows(http, config, true));
        http.Request.Headers[AiEmailMachineAuthorization.ReadHeader] = read;
        Assert.IsTrue(AiEmailMachineAuthorization.Allows(http, config, true));
        Assert.IsFalse(AiEmailMachineAuthorization.Allows(http, config, false));
        http.Request.Headers["Authorization"] = "Bearer invalid";
        Assert.IsFalse(AiEmailMachineAuthorization.Allows(http, config, true));
        http.Request.Headers.Clear();
        http.Request.Headers[AiEmailMachineAuthorization.ReconcileHeader] = reconcile;
        Assert.IsTrue(AiEmailMachineAuthorization.Allows(http, config, false));
        config["DataExtraction:Internal:EnvironmentReseedKey"] = reconcile;
        Assert.IsFalse(AiEmailMachineAuthorization.Allows(http, config, false));
        config["DataExtraction:Internal:EnvironmentReseedKey"] = null;
        config["DataExtraction:Internal:AiEmailReadKey"] = reconcile;
        Assert.IsFalse(AiEmailMachineAuthorization.Allows(http, config, false));
    }
}
