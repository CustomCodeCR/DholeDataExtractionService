using Dhole.DataExtraction.Infrastructure.Storage;
using Microsoft.Extensions.Configuration;

namespace Dhole.DataExtraction.UnitTests;

[TestClass]
public sealed class StorageServiceCredentialsTests
{
    [TestMethod]
    public void EmailSyncRecoversWhenBothDistinctCredentialsAreConfigured()
    {
        var configuration = new ConfigurationManager();
        Assert.IsNull(StorageServiceCredentials.GetError(configuration));

        configuration["StorageService:Enabled"] = "true";
        StringAssert.Contains(StorageServiceCredentials.GetError(configuration), "StorageService:UploadKey");

        configuration["StorageService:UploadKey"] = new string('u', 32);
        StringAssert.Contains(StorageServiceCredentials.GetError(configuration), "StorageService:DownloadKey");

        configuration["StorageService:DownloadKey"] = configuration["StorageService:UploadKey"];
        StringAssert.Contains(StorageServiceCredentials.GetError(configuration), "deben ser distintas");

        configuration["StorageService:DownloadKey"] = new string('d', 32);
        Assert.IsNull(StorageServiceCredentials.GetError(configuration));
    }
}
