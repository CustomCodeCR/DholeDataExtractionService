using System.Text.Json;
using CustomCodeFramework.Core.Domain.Entities;
using CustomCodeFramework.Messaging.Inbox;
using CustomCodeFramework.Messaging.Outbox;
using CustomCodeFramework.Postgres.EntityFramework.Configurations;
using CustomCodeFramework.Postgres.EntityFramework.DbContexts;
using Dhole.DataExtraction.Domain.Extraction.Entities;
using Dhole.DataExtraction.Domain.Emails.Entities;
using Dhole.DataExtraction.Persistence.Auditing;
using Dhole.DataExtraction.Persistence.Messaging;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace Dhole.DataExtraction.Persistence.DbContexts;

public sealed class ServiceDbContext(DbContextOptions<ServiceDbContext> options,
    IConfiguration? realtimeConfiguration = null)
    : AppDbContextBase(options)
{
    private const string SourceService = "DholeDataExtractionService";

    public DbSet<ExtractionExecution> ExtractionExecutions => Set<ExtractionExecution>();
    public DbSet<SourceDocument> SourceDocuments => Set<SourceDocument>();
    public DbSet<PricingExtractionRecord> PricingExtractionRecords =>
        Set<PricingExtractionRecord>();
    public DbSet<ExtractionIssue> ExtractionIssues => Set<ExtractionIssue>();
    public DbSet<ColumnMappingProfile> ColumnMappingProfiles => Set<ColumnMappingProfile>();
    public DbSet<ColumnMappingRule> ColumnMappingRules => Set<ColumnMappingRule>();

    public DbSet<EmailIngestionAccount> EmailIngestionAccounts => Set<EmailIngestionAccount>();
    public DbSet<EmailMessage> EmailMessages => Set<EmailMessage>();
    public DbSet<EmailAttachment> EmailAttachments => Set<EmailAttachment>();
    public DbSet<EmailExtractionJob> EmailExtractionJobs => Set<EmailExtractionJob>();

    public DbSet<EmailAiAnalysisRequest> EmailAiAnalysisRequests =>
        Set<EmailAiAnalysisRequest>();

    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();
    public DbSet<InboxMessage> InboxMessages => Set<InboxMessage>();

    public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        AppendJobInvalidations();
        AppendAnalyticsChanges();
        AddDomainEventsToOutbox();
        return base.SaveChangesAsync(cancellationToken);
    }

    public override int SaveChanges()
    {
        AppendJobInvalidations();
        AppendAnalyticsChanges();
        AddDomainEventsToOutbox();
        return base.SaveChanges();
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema("data_extraction");

        base.OnModelCreating(modelBuilder);

        modelBuilder.ApplyConfigurationsFromAssembly(typeof(ServiceDbContext).Assembly);

        modelBuilder.ApplyConfiguration(new OutboxMessageConfiguration());
        modelBuilder.ApplyConfiguration(new InboxMessageConfiguration());
    }

    private void AppendAnalyticsChanges()
    {
        if (!AnalyticsChange.IsEnabled(realtimeConfiguration)) return;
        ChangeTracker.DetectChanges();
        foreach (var entry in ChangeTracker.Entries()
            .Where(x => x.State is EntityState.Added or EntityState.Modified or EntityState.Deleted).ToArray())
        {
            var identity = entry.Entity switch
            {
                ExtractionExecution x => ("execution", x.Id),
                EmailExtractionJob x => ("emailjob", x.Id),
                EmailAiAnalysisRequest x => ("airequest", x.Id),
                _ => ("", Guid.Empty)
            };
            if (identity.Item2 == Guid.Empty) continue;
            var action = entry.State == EntityState.Deleted ? "deleted" :
                entry.State == EntityState.Added ? "created" : "updated";
            OutboxMessages.Add(AnalyticsChange.Create(identity.Item1, identity.Item2, action, DateTimeOffset.UtcNow));
        }
    }

    private void AppendJobInvalidations()
    {
        if (!DataExtractionRealtimeInvalidation.IsEnabled(realtimeConfiguration))
            return;
        ChangeTracker.DetectChanges();
        foreach (var entry in ChangeTracker.Entries()
            .Where(x => x.State is EntityState.Added or EntityState.Modified or EntityState.Deleted).ToArray())
        {
            var resource = entry.Entity switch
            {
                ExtractionExecution x => ("execution", x.Id),
                EmailExtractionJob x => ("emailjob", x.Id),
                EmailAiAnalysisRequest x => ("airequest", x.Id),
                _ => ("", Guid.Empty)
            };
            if (resource.Item2 == Guid.Empty) continue;
            var eventId = Guid.NewGuid();
            var now = DateTimeOffset.UtcNow;
            var correlationId = eventId.ToString("D");
            var eventName = DataExtractionRealtimeInvalidation.EventType(resource.Item1);
            OutboxMessages.Add(new OutboxMessage
            {
                EventId = eventId,
                EventType = eventName,
                EventName = eventName,
                SourceService = SourceService,
                PayloadJson = DataExtractionRealtimeInvalidation.Serialize(
                    eventId, resource.Item2, resource.Item1,
                    DataExtractionRealtimeInvalidation.NextVersionHint(), now, correlationId),
                CorrelationId = correlationId,
                Status = OutboxMessageStatus.Pending,
                RetryCount = 0,
                CreatedAtUtc = now.UtcDateTime
            });
        }
    }

    private void AddDomainEventsToOutbox()
    {
        var aggregateRoots = ChangeTracker
            .Entries()
            .Select(x => x.Entity)
            .OfType<AggregateRoot<Guid>>()
            .Where(x => x.DomainEvents.Count > 0)
            .ToList();

        if (aggregateRoots.Count == 0)
        {
            return;
        }

        var outboxMessages = new List<OutboxMessage>();

        foreach (var aggregateRoot in aggregateRoots)
        {
            foreach (var domainEvent in aggregateRoot.DomainEvents)
            {
                var eventType = DomainEventOutboxMapper.GetEventType(domainEvent);
                var eventName = DomainEventOutboxMapper.GetEventName(domainEvent);
                var payloadJson = JsonSerializer.Serialize(domainEvent, domainEvent.GetType());

                var correlationId =
                    AuditExecutionContextAccessor.Current?.CorrelationId ?? Guid.NewGuid();

                outboxMessages.Add(
                    new OutboxMessage
                    {
                        EventId = domainEvent.EventId,
                        EventType = eventType,
                        EventName = eventName,
                        SourceService = SourceService,
                        PayloadJson = payloadJson,
                        HeadersJson = null,
                        CorrelationId = correlationId.ToString(),
                        Status = OutboxMessageStatus.Pending,
                        RetryCount = 0,
                        ErrorMessage = null,
                        CreatedAtUtc = DateTime.UtcNow,
                    }
                );
            }

            aggregateRoot.ClearDomainEvents();
        }

        OutboxMessages.AddRange(outboxMessages);
    }
}
