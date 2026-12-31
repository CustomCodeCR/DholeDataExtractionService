using Microsoft.Extensions.Configuration;

namespace Dhole.DataExtraction.Infrastructure.Storage;

public static class StorageServiceCredentials
{
    public static string? GetError(IConfiguration configuration)
    {
        if (!bool.TryParse(configuration["StorageService:Enabled"], out var enabled) || !enabled)
            return null;

        var upload = GetKey(configuration, "Upload");
        var download = GetKey(configuration, "Download");

        if (upload is null)
            return RequiredMessage("Upload");
        if (download is null)
            return RequiredMessage("Download");
        return string.Equals(upload, download, StringComparison.Ordinal)
            ? "DholeDataExtractionService: StorageService:UploadKey y StorageService:DownloadKey deben ser distintas."
            : null;
    }

    internal static string RequireKey(IConfiguration configuration, string operation) =>
        GetKey(configuration, operation) ?? throw new InvalidOperationException(RequiredMessage(operation));

    private static string? GetKey(IConfiguration configuration, string operation)
    {
        var key = configuration[$"StorageService:{operation}Key"];
        return string.IsNullOrWhiteSpace(key) || key.Length < 32 ? null : key;
    }

    private static string RequiredMessage(string operation) =>
        $"DholeDataExtractionService: configure StorageService:{operation}Key con al menos 32 caracteres.";
}
