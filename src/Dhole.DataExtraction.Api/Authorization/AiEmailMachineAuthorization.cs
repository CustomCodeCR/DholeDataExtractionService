using System.Security.Cryptography;
using System.Text;

namespace Dhole.DataExtraction.Api.Authorization;

public static class AiEmailMachineAuthorization
{
    public const string ReadScope = "dhole.data-extraction.internal.ai-email-requests.view";
    public const string ReconcileScope = "dhole.data-extraction.internal.ai-email-requests.reconcile";
    public const string ReadHeader = "X-DataExtraction-Ai-Email-Read-Key";
    public const string ReconcileHeader = "X-DataExtraction-Ai-Email-Reconcile-Key";
    private const string ReadKey = "DataExtraction:Internal:AiEmailReadKey";
    private const string ReconcileKey = "DataExtraction:Internal:AiEmailReconcileKey";

    public static bool Allows(HttpContext http, IConfiguration config, bool read)
    {
        if (http.User.Identity?.IsAuthenticated == true ||
            http.Request.Headers.ContainsKey("Authorization") ||
            http.Request.Headers.ContainsKey("X-Internal-Service-Key") ||
            http.Request.Headers.ContainsKey("X-DataExtraction-Environment-Reseed-Key") ||
            http.Request.Headers.ContainsKey(read ? ReconcileHeader : ReadHeader))
            return false;
        var expected = config[read ? ReadKey : ReconcileKey];
        var provided = http.Request.Headers[read ? ReadHeader : ReconcileHeader];
        if (string.IsNullOrWhiteSpace(expected) || expected.Length < 32 ||
            provided.Count != 1 || string.IsNullOrWhiteSpace(provided[0]) ||
            new[] { config[read ? ReconcileKey : ReadKey], config["DataExtraction:Internal:EnvironmentReseedKey"], config["INTERNAL_SERVICE_KEY"], config["InternalServices:ServiceKey"] }
                .Any(key => string.Equals(key, expected, StringComparison.Ordinal)))
            return false;
        return CryptographicOperations.FixedTimeEquals(
            SHA256.HashData(Encoding.UTF8.GetBytes(expected)),
            SHA256.HashData(Encoding.UTF8.GetBytes(provided[0]!)));
    }
}
