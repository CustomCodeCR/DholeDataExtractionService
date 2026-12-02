using System.Text.Json;
using CustomCodeFramework.Messaging.Outbox;
using Microsoft.Extensions.Configuration;

namespace Dhole.DataExtraction.Persistence.Messaging;

/// <summary>Metadata-only owner reconciliation hints; no document contents, email bodies or credentials.</summary>
public static class AnalyticsChange
{
    public const string EventName = "extraction.analytics.record.changed.v1";
    public const string StreamName = "dhole.analytics.ingestion.events";

    public static bool IsEnabled(IConfiguration? configuration) =>
        string.Equals(configuration?["Analytics:ChangeProducer:Enabled"], "true", StringComparison.OrdinalIgnoreCase);

    public static OutboxMessage Create(string kind, Guid id, string action, DateTimeOffset now)
    {
        if (kind is not ("execution" or "emailjob" or "airequest") || id == Guid.Empty ||
            action is not ("created" or "updated" or "deleted") || now == default || now.Offset != TimeSpan.Zero)
            throw new ArgumentException("Invalid analytics change.");
        var eventId = Guid.NewGuid();
        return new OutboxMessage
        {
            EventId = eventId, EventName = EventName, EventType = EventName, SourceService = "DholeDataExtractionService",
            CorrelationId = eventId.ToString("D"), Status = OutboxMessageStatus.Pending, RetryCount = 0,
            CreatedAtUtc = now.UtcDateTime,
            PayloadJson = JsonSerializer.Serialize(new { eventId, sourceService = "DholeDataExtractionService", eventName = EventName,
                schemaVersion = 1, occurredAtUtc = now, entityKind = kind, recordId = id, action })
        };
    }

    public static string ResolveStream(IConfiguration configuration)
    {
        var stream = configuration["Redis:AnalyticsIngestion:StreamName"] ?? StreamName;
        if (stream != StreamName || stream == configuration["Redis:Streams:DefaultStreamName"] ||
            stream == configuration["Redis:Streams:Consumer:StreamName"])
            throw new InvalidOperationException("Analytics requires the isolated warehouse stream.");
        return stream;
    }
}
