using CustomCodeFramework.Auth.DependencyInjection;
using CustomCodeFramework.Mongo.DependencyInjection;
using CustomCodeFramework.Redis.DependencyInjection;
using Dhole.AI.Contracts.Grpc;
using Dhole.Config.Contracts.Grpc;
using Dhole.DataExtraction.Application.Abstractions.Cache;
using Dhole.DataExtraction.Application.Abstractions.Extraction;
using Dhole.DataExtraction.Application.Abstractions.Files;
using Dhole.DataExtraction.Application.Abstractions.Emails;
using Dhole.DataExtraction.Application.Abstractions.Mongo;
using Dhole.DataExtraction.Application.Abstractions.Services;
using Dhole.DataExtraction.Infrastructure.Cache;
using Dhole.DataExtraction.Infrastructure.Email;
using Dhole.DataExtraction.Infrastructure.Extraction;
using Dhole.DataExtraction.Infrastructure.Extraction.Csv;
using Dhole.DataExtraction.Infrastructure.Extraction.Email;
using Dhole.DataExtraction.Infrastructure.Extraction.Excel;
using Dhole.DataExtraction.Infrastructure.Extraction.Pdf;
using Dhole.DataExtraction.Infrastructure.Files;
using Dhole.DataExtraction.Infrastructure.GrpcClients;
using Dhole.DataExtraction.Infrastructure.Mapping;
using Dhole.DataExtraction.Infrastructure.Mongo;
using Dhole.DataExtraction.Infrastructure.Normalization;
using Dhole.DataExtraction.Infrastructure.Pipeline;
using Dhole.DataExtraction.Infrastructure.Pricing;
using Dhole.DataExtraction.Infrastructure.Quality;
using Dhole.DataExtraction.Infrastructure.Storage;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Dhole.DataExtraction.Infrastructure.DependencyInjection;

public static class InfrastructureServiceCollectionExtensions
{
    public static IServiceCollection AddInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration,
        bool includeWebAuthentication = true
    )
    {
        if (includeWebAuthentication)
        {
            services.AddCustomCodeAuth(configuration);

            services.PostConfigure<AuthenticationOptions>(options =>
            {
                options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
                options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
                options.DefaultScheme = JwtBearerDefaults.AuthenticationScheme;
            });
        }

        services.AddCustomCodeRedis(configuration);
        services.AddCustomCodeMongo(configuration);

        services.AddScoped<IDataExtractionCacheService, DataExtractionCacheService>();
        services.AddScoped<IExtractionFileReader, ExtractionFileReader>();

        var storageServiceEnabled = bool.TryParse(
            configuration["StorageService:Enabled"],
            out var configuredStorageServiceEnabled
        ) && configuredStorageServiceEnabled;

        if (storageServiceEnabled)
        {
            var storageAddress = configuration["StorageService:Address"];
            if (string.IsNullOrWhiteSpace(storageAddress))
            {
                throw new InvalidOperationException(
                    "StorageService:Address es requerido cuando StorageService:Enabled=true."
                );
            }

            var storageTimeoutSeconds = ReadPositiveInt(
                configuration["StorageService:TimeoutSeconds"],
                120
            );

            services.AddHttpClient<IStorageServiceClient, StorageServiceClient>(client =>
            {
                client.BaseAddress = new Uri(storageAddress.Trim().TrimEnd('/') + "/");
                client.Timeout = TimeSpan.FromSeconds(storageTimeoutSeconds);
            }).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
            services.AddScoped<IExtractionSourceFileStorage, StorageServiceExtractionSourceFileStorage>();
            services.AddScoped<IEmailFileStorage, StorageServiceEmailFileStorage>();
        }
        else
        {
            services.AddScoped<IExtractionSourceFileStorage, LocalExtractionSourceFileStorage>();
            services.AddScoped<IEmailFileStorage, LocalEmailFileStorage>();
        }

        services.AddScoped<IEmailReader, ImapEmailReader>();
        services.AddScoped<IEmailSecretResolver, EmailSecretResolver>();
        services.AddScoped<IEmailRateClassifier, EmailRateClassifier>();
        services.AddScoped<IEmailAgentResolver, EmailAgentResolver>();
        services.AddHttpClient<IPricingImportClient, HttpPricingImportClient>()
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });

        services.AddScoped<ExcelDocumentExtractor>();
        services.AddScoped<IDocumentExtractor, LegacyCompatibleExcelDocumentExtractor>();
        services.AddScoped<IDocumentExtractor, CsvDocumentExtractor>();
        services.AddScoped<PdfDocumentExtractor>();
        services.AddScoped<IDocumentExtractor, CarrierAwarePdfDocumentExtractor>();
        services.AddScoped<IDocumentExtractor, EmailDocumentExtractor>();
        services.AddScoped<IDocumentExtractorFactory, DocumentExtractorFactory>();

        services.AddScoped<IColumnMappingService, ColumnMappingService>();
        services.AddScoped<IImportProfileResolver, ImportProfileResolver>();
        services.AddScoped<IPricingRecordNormalizer, PricingRecordNormalizer>();
        services.AddScoped<IPricingCatalogStandardizer, PricingCatalogStandardizer>();
        services.AddScoped<IDataQualityValidator, DataQualityValidator>();
        services.AddScoped<IExtractionPipeline, ExtractionPipeline>();
        services.AddScoped<
            IAutomatedPricingExtractionService,
            AutomatedPricingExtractionService
        >();

        services.AddScoped<IExtractionSnapshotWriter, ExtractionSnapshotWriter>();
        services.AddScoped<AiExtractionGrpcClient>();
        services.AddScoped<AdaptivePricingAiExtractionClient>();
        services.AddScoped<IAiExtractionClient, ResilientPricingAiExtractionClient>();
        services.AddSingleton<IDocumentOcrService, DocumentOcrService>();
        services.AddSingleton<Dhole.DataExtraction.Infrastructure.Markdown.MarkItDownConverter>();
        services.AddScoped<IAiEmailContentReader, AiEmailContentReader>();

        var configGrpcAddress = configuration["Grpc:Clients:Config:Address"];
        if (string.IsNullOrWhiteSpace(configGrpcAddress))
        {
            throw new InvalidOperationException(
                "Debe configurar Grpc:Clients:Config:Address para consultar los catálogos."
            );
        }

        services.AddGrpcClient<ConfigCatalogGrpc.ConfigCatalogGrpcClient>(options =>
        {
            options.Address = new Uri(configGrpcAddress);
        });

        services.AddScoped<IConfigCatalogClient, ConfigCatalogGrpcClient>();

        var aiGrpcAddress = configuration["Grpc:Clients:AI:Address"];
        if (string.IsNullOrWhiteSpace(aiGrpcAddress))
        {
            aiGrpcAddress = "http://localhost:5307";
        }

        var aiMaxMessageSize = ReadPositiveInt(
            configuration["Grpc:Clients:AI:MaxMessageSizeBytes"],
            64 * 1024 * 1024
        );

        AppContext.SetSwitch("System.Net.Http.SocketsHttpHandler.Http2UnencryptedSupport", true);

        services
            .AddGrpcClient<AiExecutionGrpc.AiExecutionGrpcClient>(options =>
            {
                options.Address = new Uri(aiGrpcAddress);
            })
            .ConfigureChannel(options =>
            {
                options.MaxReceiveMessageSize = aiMaxMessageSize;
                options.MaxSendMessageSize = aiMaxMessageSize;
            })
            .ConfigurePrimaryHttpMessageHandler(() =>
                new SocketsHttpHandler { EnableMultipleHttp2Connections = true }
            );

        return services;
    }

    private static int ReadPositiveInt(string? value, int fallback)
    {
        return int.TryParse(value, out var parsed) && parsed > 0 ? parsed : fallback;
    }
}
