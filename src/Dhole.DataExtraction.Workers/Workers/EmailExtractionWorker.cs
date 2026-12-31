using System.Data;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using CustomCodeFramework.Workers.Abstractions;
using Dhole.DataExtraction.Application.Abstractions.Emails;
using Dhole.DataExtraction.Application.Abstractions.Extraction;
using Dhole.DataExtraction.Application.Abstractions.Messaging;
using Dhole.DataExtraction.Contracts.AsyncEmail;
using Dhole.DataExtraction.Contracts.Extraction;
using Dhole.DataExtraction.Domain.Emails;
using Dhole.DataExtraction.Domain.Emails.Entities;
using Dhole.DataExtraction.Domain.Emails.Enums;
using Dhole.DataExtraction.Domain.Extraction.Enums;
using Dhole.DataExtraction.Infrastructure.Email;
using Dhole.DataExtraction.Infrastructure.Files;
using Dhole.DataExtraction.Infrastructure.Storage;
using Dhole.DataExtraction.Infrastructure.Markdown;
using Dhole.DataExtraction.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore;

namespace Dhole.DataExtraction.Workers.Workers;

internal sealed class EmailExtractionWorker(
    ServiceDbContext dbContext,
    IEmailFileStorage fileStorage,
    IAutomatedPricingExtractionService automatedExtraction,
    IEmailRateClassifier classifier,
    IIntegrationEventOutboxWriter outbox,
    IConfiguration configuration,
    ILogger<EmailExtractionWorker> logger,
    MarkItDownConverter? markItDown = null
) : IBackgroundWorker
{
    private static readonly JsonSerializerOptions JsonOptions = new(
        JsonSerializerDefaults.Web
    )
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private static readonly HashSet<string> ReviewablePricingIssueCodes = new(
        StringComparer.OrdinalIgnoreCase
    )
    {
        "missing_agent",
        "unknown_agent",
        "expired_rate",
    };

    private readonly string _leaseOwner =
        $"{Environment.MachineName}:{Environment.ProcessId}:{Guid.NewGuid():N}";

    public string Name => "data-extraction.email-extraction";

    public async Task ExecuteAsync(
        IWorkerExecutionContext context,
        CancellationToken cancellationToken
    )
    {
        if (!ReadBoolean(configuration["EmailIngestion:Enabled"], false))
        {
            logger.LogDebug(
                "{WorkerName} está desactivado por EmailIngestion:Enabled=false.",
                Name
            );
            return;
        }

        if (!ReadBoolean(configuration["AI:AsyncEmail:Enabled"], true))
        {
            logger.LogDebug(
                "{WorkerName} está desactivado por AI:AsyncEmail:Enabled=false.",
                Name
            );
            return;
        }

        if (StorageServiceCredentials.GetError(configuration) is { } error)
        {
            logger.LogWarning("{StorageConfigurationError}", error);
            return;
        }

        await PrepareAsync(cancellationToken);
        await ProcessAvailableJobsAsync(
            ReadPositiveInt(configuration["EmailIngestion:MaxExtractionJobsPerRun"], 50),
            cancellationToken
        );
    }

    internal async Task PrepareAsync(CancellationToken cancellationToken)
    {
        dbContext.ChangeTracker.Clear();
        if (ReadBoolean(configuration["EmailIngestion:ArchivePreviousMonths"], true))
        {
            var archived = await EmailHistoricalMonthCleanup.ArchiveAsync(
                dbContext,
                ReadPositiveInt(configuration["EmailIngestion:HistoricalArchiveBatchSize"], 250),
                cancellationToken);
            if (archived > 0)
                logger.LogInformation(
                    "Se archivaron {Count} correos tarifarios de meses anteriores; no se borraron fuentes ni importaciones.",
                    archived);
        }
        await EmailDeliveryNotificationJobCleanup.IgnoreAsync(dbContext, cancellationToken);
        await ReconcilePreviouslyCompletedEmailStatesAsync(cancellationToken);
        await RecoverStaleJobsAsync(cancellationToken);
        await RecoverUnsupportedAttachmentJobsAsync(cancellationToken);
        await RecoverRedundantBodyJobsAsync(cancellationToken);
        await RecoverPayloadUrlRejectedJobsAsync(cancellationToken);
        await RecoverUnprocessedJobsAsync(cancellationToken);
    }

    /// <summary>
    /// Reconciles parent emails whose child jobs have already reached a durable
    /// outcome. Successful imports always win; terminal failures/review states
    /// must not remain labeled "Procesando" when there is no active child job.
    /// </summary>
    private async Task ReconcilePreviouslyCompletedEmailStatesAsync(
        CancellationToken cancellationToken)
    {
        var successfulCandidates = await dbContext.EmailMessages
            .Where(message => !message.IsDeleted
                && (message.Status == EmailMessageStatus.Processing
                    || message.Status == EmailMessageStatus.Queued
                    || message.Status == EmailMessageStatus.NeedsReview
                    || message.Status == EmailMessageStatus.Failed)
                && dbContext.EmailExtractionJobs.Any(job =>
                    !job.IsDeleted
                    && job.EmailMessageId == message.Id
                    && job.Status == EmailExtractionJobStatus.SentToPricing
                    && job.PricingImportBatchId.HasValue))
            .OrderBy(message => message.ReceivedAt)
            .Take(500)
            .ToListAsync(cancellationToken);

        if (successfulCandidates.Count > 0)
        {
            foreach (var message in successfulCandidates)
                message.MarkExtracted();

            await dbContext.SaveChangesAsync(cancellationToken);
            logger.LogInformation(
                "Se conciliaron {Count} correos que ya tenían importaciones exitosas.",
                successfulCandidates.Count);
        }

        // The AI dashboard can correctly report zero running jobs while the
        // parent is stuck in Processing. Reconcile parents with no running AI,
        // extraction or Pricing child; a Pending child belongs in Queued.
        var inFlightStatuses = new[]
        {
            EmailExtractionJobStatus.Extracting,
            EmailExtractionJobStatus.AwaitingAi,
            EmailExtractionJobStatus.AiProcessing,
            EmailExtractionJobStatus.ValidatingAiResult,
            EmailExtractionJobStatus.AwaitingPricing,
        };

        var terminalCandidates = await dbContext.EmailMessages
            .Where(message => !message.IsDeleted
                && (message.Status == EmailMessageStatus.Processing
                    || message.Status == EmailMessageStatus.Queued)
                && dbContext.EmailExtractionJobs.Any(job =>
                    !job.IsDeleted && job.EmailMessageId == message.Id)
                && !dbContext.EmailExtractionJobs.Any(job =>
                    !job.IsDeleted
                    && job.EmailMessageId == message.Id
                    && inFlightStatuses.Contains(job.Status)))
            .OrderBy(message => message.ReceivedAt)
            .Take(100)
            .ToListAsync(cancellationToken);

        foreach (var message in terminalCandidates)
            await EmailJobStateCoordinator.RecalculateAsync(
                dbContext, message.Id, cancellationToken);

        if (terminalCandidates.Count > 0)
        {
            await dbContext.SaveChangesAsync(cancellationToken);
            logger.LogInformation(
                "Se conciliaron {Count} correos con trabajos terminados o diferidos sin extracción/IA/Pricing activos.",
                terminalCandidates.Count);
        }
    }

    internal async Task ProcessAvailableJobsAsync(
        int maxJobs,
        CancellationToken cancellationToken
    )
    {
        for (var index = 0; index < maxJobs; index++)
        {
            dbContext.ChangeTracker.Clear();
            var job = await ClaimNextJobAsync(cancellationToken);
            if (job is null)
            {
                break;
            }

            await ProcessJobAsync(job, cancellationToken);
        }
    }

    private async Task<EmailExtractionJob?> ClaimNextJobAsync(
        CancellationToken cancellationToken
    )
    {
        var leaseMinutes = ReadPositiveInt(
            configuration["EmailIngestion:ProcessingLeaseMinutes"],
            10
        );
        var now = DateTime.UtcNow;

        return await dbContext.ExecuteInRetryableTransactionAsync<EmailExtractionJob?>(
            async () =>
            {
                var job = await dbContext.EmailExtractionJobs
                    .FromSqlInterpolated(
                        $"""
                        SELECT *
                        FROM data_extraction."EmailExtractionJobs"
                        WHERE status = 'Pending'
                          AND is_deleted = FALSE
                          AND (next_attempt_at_utc IS NULL OR next_attempt_at_utc <= {now})
                        ORDER BY created_at_utc
                        FOR UPDATE SKIP LOCKED
                        LIMIT 1
                        """
                    )
                    .FirstOrDefaultAsync(cancellationToken);

                if (job is null)
                {
                    return null;
                }

                job.MarkExtracting(_leaseOwner, now.AddMinutes(leaseMinutes));
                await dbContext.SaveChangesAsync(cancellationToken);
                return job;
            },
            IsolationLevel.ReadCommitted,
            cancellationToken
        );
    }

    private async Task RecoverStaleJobsAsync(CancellationToken cancellationToken)
    {
        var now = DateTime.UtcNow;
        var maximumAttempts = ReadPositiveInt(
            configuration["EmailIngestion:MaxExtractionAttemptCount"],
            3
        );
        var staleJobs = await dbContext.EmailExtractionJobs
            .Where(job =>
                job.Status == EmailExtractionJobStatus.Extracting
                && !job.IsDeleted
                && job.LeaseExpiresAtUtc.HasValue
                && job.LeaseExpiresAtUtc.Value < now
            )
            .OrderBy(job => job.LeaseExpiresAtUtc)
            .Take(100)
            .ToListAsync(cancellationToken);

        foreach (var job in staleJobs)
        {
            if (job.AttemptCount >= maximumAttempts)
            {
                job.MarkFailed(
                    job.ExtractionExecutionId,
                    "DataExtraction.ExtractionLeaseExpired",
                    "La extracción determinística agotó sus intentos después de perder el lease."
                );
            }
            else
            {
                job.ScheduleRetry(
                    "DataExtraction.ExtractionLeaseExpired",
                    "Se recuperó un trabajo cuyo lease de extracción venció.",
                    now
                );
            }

            await EmailJobStateCoordinator.RecalculateAsync(
                dbContext,
                job.EmailMessageId,
                cancellationToken
            );
        }

        if (staleJobs.Count > 0)
        {
            await dbContext.SaveChangesAsync(cancellationToken);
            logger.LogWarning(
                "Se recuperaron {JobCount} trabajos de extracción con lease vencido.",
                staleJobs.Count
            );
        }
    }


    private async Task RecoverUnsupportedAttachmentJobsAsync(
        CancellationToken cancellationToken
    )
    {
        // Apply the SAME policy as polling/classification. Previous SQL whitelists
        // silently discarded Word, HTML and text attachments as unsupported.
        var candidates = await (
            from job in dbContext.EmailExtractionJobs
            join attachment in dbContext.EmailAttachments
                on job.EmailAttachmentId equals (Guid?)attachment.Id
            where !job.IsDeleted && !attachment.IsDeleted
                && job.SourceType == EmailContentSourceType.Attachment
                && job.Status != EmailExtractionJobStatus.SentToPricing
                && job.Status != EmailExtractionJobStatus.AwaitingPricing
                && job.Status != EmailExtractionJobStatus.Ignored
            orderby job.CreatedAtUtc
            select new { Job = job, Attachment = attachment }
        ).Take(500).ToListAsync(cancellationToken);

        var unsupported = candidates
            .Where(item => !EmailAttachmentExtractionPolicy.IsSupported(item.Attachment))
            .ToArray();
        var messageIds = new HashSet<Guid>();
        foreach (var item in unsupported)
        {
            item.Job.MarkIgnored(
                $"El adjunto se omitió porque el formato no es seguro o no se puede convertir. Se conserva el original; formatos admitidos: {EmailAttachmentExtractionPolicy.SupportedTypesDescription}."
            );
            messageIds.Add(item.Job.EmailMessageId);
        }

        foreach (var messageId in messageIds)
            await EmailJobStateCoordinator.RecalculateAsync(dbContext, messageId, cancellationToken);

        if (unsupported.Length > 0)
        {
            await dbContext.SaveChangesAsync(cancellationToken);
            logger.LogInformation(
                "Se ignoraron {JobCount} trabajos antiguos de adjuntos no convertibles.",
                unsupported.Length
            );
        }
    }

    private async Task RecoverRedundantBodyJobsAsync(
        CancellationToken cancellationToken
    )
    {
        var recoverableStatuses = new[]
        {
            EmailExtractionJobStatus.Pending,
            EmailExtractionJobStatus.NeedsReview,
            EmailExtractionJobStatus.Failed,
        };
        var candidates = await dbContext.EmailExtractionJobs
            .Where(job =>
                !job.IsDeleted
                && job.SourceType == EmailContentSourceType.Body
                && recoverableStatuses.Contains(job.Status)
            )
            .OrderBy(job => job.CreatedAtUtc)
            .Take(250)
            .ToListAsync(cancellationToken);

        if (candidates.Count == 0)
        {
            return;
        }

        var ignoredCount = 0;
        foreach (var group in candidates.GroupBy(job => job.EmailMessageId))
        {
            var message = await dbContext.EmailMessages.FirstOrDefaultAsync(
                item => item.Id == group.Key && !item.IsDeleted,
                cancellationToken
            );
            if (message is null)
            {
                continue;
            }

            var account = await dbContext.EmailIngestionAccounts.FirstOrDefaultAsync(
                item => item.Id == message.EmailIngestionAccountId && !item.IsDeleted,
                cancellationToken
            );
            if (account is null)
            {
                continue;
            }

            var attachments = await dbContext.EmailAttachments
                .Where(item => item.EmailMessageId == message.Id && !item.IsDeleted)
                .ToListAsync(cancellationToken);
            var classification = classifier.Classify(message, attachments, account);
            if (classification.AttachmentIdsToProcess.Count == 0 || classification.ProcessBody)
            {
                continue;
            }

            foreach (var job in group)
            {
                job.MarkIgnored(
                    "Se archivó el resultado del cuerpo porque el correo contiene un adjunto tarifario soportado y el mensaje actual no incluye una tarifa independiente. El historial citado no se procesa como una importación adicional."
                );
                ignoredCount++;
            }

            await EmailJobStateCoordinator.RecalculateAsync(
                dbContext,
                message.Id,
                cancellationToken
            );
        }

        if (ignoredCount == 0)
        {
            return;
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        logger.LogInformation(
            "Se archivaron {JobCount} trabajos redundantes del cuerpo de correos con adjuntos tarifarios.",
            ignoredCount
        );
    }

    private async Task RecoverPayloadUrlRejectedJobsAsync(
        CancellationToken cancellationToken
    )
    {
        var minimumConfidence = ReadPercentage(
            configuration["AI:AutomaticExtraction:MinimumDeterministicConfidence"],
            75m
        );
        var candidates = await (
            from job in dbContext.EmailExtractionJobs
            join message in dbContext.EmailMessages on job.EmailMessageId equals message.Id
            where !job.IsDeleted
                && !message.IsDeleted
                && message.Status != EmailMessageStatus.Extracted
                && !dbContext.EmailExtractionJobs.Any(sibling =>
                    !sibling.IsDeleted
                    && sibling.EmailMessageId == job.EmailMessageId
                    && sibling.Status == EmailExtractionJobStatus.SentToPricing
                    && sibling.PricingImportBatchId.HasValue)
                && (job.Status == EmailExtractionJobStatus.NeedsReview
                    || job.Status == EmailExtractionJobStatus.Failed)
                && message.ClassificationConfidence >= minimumConfidence
                && (
                    job.LastErrorCode == "AI.DataExtractionPayloadUrlRejected"
                    || (job.ErrorMessage != null
                        && job.ErrorMessage.Contains(
                            "La URL del payload no pertenece al servicio DataExtraction configurado."
                        ))
                )
            orderby job.CreatedAtUtc
            select job
        )
            .Take(250)
            .ToListAsync(cancellationToken);

        if (candidates.Count == 0)
        {
            return;
        }

        var messageIds = new HashSet<Guid>();
        foreach (var job in candidates)
        {
            job.Retry();
            messageIds.Add(job.EmailMessageId);
        }

        foreach (var messageId in messageIds)
        {
            await EmailJobStateCoordinator.RecalculateAsync(
                dbContext,
                messageId,
                cancellationToken
            );
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        logger.LogWarning(
            "Se reencolaron {JobCount} trabajos afectados por URLs antiguas de payload.",
            candidates.Count
        );
    }

    /// <summary>
    /// Automatically retries tariff emails that did not yield a usable Pricing import.
    /// A bounded exponential delay prevents retry storms, while the job remains
    /// recoverable indefinitely without creating another provisional Pricing key.
    /// Runs in the dispatcher maintenance phase, before parallel job claims.
    /// </summary>
    private async Task RecoverUnprocessedJobsAsync(CancellationToken cancellationToken)
    {
        if (!ReadBoolean(configuration["EmailIngestion:AutoReprocessEnabled"], true))
            return;

        var baseDelayMinutes = ReadPositiveInt(
            configuration["EmailIngestion:AutoReprocessBaseDelayMinutes"], 10);
        var maxDelayMinutes = Math.Max(baseDelayMinutes, ReadPositiveInt(
            configuration["EmailIngestion:AutoReprocessMaxDelayMinutes"], 1440));
        var now = DateTime.UtcNow;
        var maximumAutomaticAttempts = Math.Clamp(
            ReadPositiveInt(configuration["EmailIngestion:AutoReprocessMaxAttempts"], 3),
            1, 20);
        var inspectedCount = Math.Clamp(ReadPositiveInt(
            configuration["EmailIngestion:AutoReprocessScanCount"], 500), 1, 1000);

        await dbContext.ExecuteInRetryableTransactionAsync(
            async () =>
            {
                // Row locks protect against two worker replicas retrying the same
                // failed job simultaneously. Active AI/Pricing jobs are excluded.
                var candidates = await dbContext.EmailExtractionJobs
                    .FromSqlInterpolated($"""
                        SELECT *
                        FROM data_extraction."EmailExtractionJobs"
                        WHERE status IN ('NeedsReview', 'Failed')
                          AND is_deleted = FALSE
                          AND pricing_import_batch_id IS NULL
                          AND pricing_request_id IS NULL
                          AND (finished_at IS NULL OR finished_at <= {now.AddMinutes(-baseDelayMinutes)})
                        ORDER BY finished_at NULLS FIRST, created_at_utc
                        FOR UPDATE SKIP LOCKED
                        LIMIT {inspectedCount}
                        """)
                    .ToListAsync(cancellationToken);

                var scheduled = 0;
                var messageIds = new HashSet<Guid>();
                foreach (var job in candidates)
                {
                    // Stop retry storms after a bounded number of actual extractions.
                    // The source and failed job remain available for manual recovery.
                    var failedBeforeReadingAttachment =
                        job.LastErrorCode == "DataExtraction.AsyncEmailPreparationFailed"
                        && job.ErrorMessage == "StorageService:DownloadKey must be configured."
                        && job.EmailAttachmentId.HasValue
                        && !job.AiRequestId.HasValue
                        && !job.ExtractionExecutionId.HasValue;
                    if (!failedBeforeReadingAttachment && job.AttemptCount >= maximumAutomaticAttempts)
                        continue;

                    // Content already extracted correctly but requiring a commercial
                    // approval is a human decision, not an extraction failure.
                    // Preserve live AI lease recovery and unrecoverable source errors.
                    if (job.LastErrorCode is
                        "DataExtraction.DeterministicReviewRequired"
                        or "DataExtraction.EmailMessageNotFound"
                        or "DataExtraction.EmailAccountNotFound"
                        or "DataExtraction.UnrecognizedTariffModality"
                        or "AI.EmailJobLeaseExpired"
                        // An orphaned request needs manual reconciliation with the
                        // AI source of truth before any new request can be issued.
                        // Never automatically reopen and duplicate this payload.
                        or "AI.EmailRequestOrphaned")
                        continue;

                    var delayFactor = 1L << Math.Clamp(job.AttemptCount - 1, 0, 12);
                    var delayMinutes = Math.Min(
                        (long)maxDelayMinutes,
                        (long)baseDelayMinutes * delayFactor);
                    if (!failedBeforeReadingAttachment
                        && (job.FinishedAt ?? job.CreatedAtUtc).AddMinutes(delayMinutes) > now)
                        continue;

                    var message = await dbContext.EmailMessages.FirstOrDefaultAsync(
                        item => item.Id == job.EmailMessageId && !item.IsDeleted,
                        cancellationToken);
                    // The message may still carry an old Processing state
                    // until the maintenance reconciliation commits. A successful
                    // sibling is definitive evidence, so never restart its other
                    // failed attempts automatically.
                    if (await dbContext.EmailExtractionJobs.AnyAsync(
                            other => !other.IsDeleted
                                && other.EmailMessageId == job.EmailMessageId
                                && other.Status == EmailExtractionJobStatus.SentToPricing
                                && other.PricingImportBatchId.HasValue,
                            cancellationToken))
                        continue;

                    if (message is not null
                        && ReadBoolean(configuration["EmailIngestion:ArchivePreviousMonths"], true)
                        && EmailHistoricalMonthPolicy.ShouldArchive(message.ReceivedAt, now))
                        continue;

                    if (message is null
                        || message.Status is EmailMessageStatus.Invalid
                            or EmailMessageStatus.Ignored
                            or EmailMessageStatus.Duplicated
                            or EmailMessageStatus.Extracted)
                        continue;

                    var account = await dbContext.EmailIngestionAccounts.FirstOrDefaultAsync(
                        item => item.Id == message.EmailIngestionAccountId && !item.IsDeleted,
                        cancellationToken);
                    if (account is null || !account.IsActive || !account.AutoProcess)
                        continue;

                    // A newer successful/pending Pricing import of this exact source
                    // must never be requeued by the recovery sweep.
                    var alreadySent = await dbContext.EmailExtractionJobs.AnyAsync(
                        item => item.Id != job.Id
                            && !item.IsDeleted
                            && item.EmailMessageId == job.EmailMessageId
                            && item.SourceType == job.SourceType
                            && item.EmailAttachmentId == job.EmailAttachmentId
                            && (item.PricingImportBatchId.HasValue
                                || item.Status == EmailExtractionJobStatus.AwaitingPricing),
                        cancellationToken);
                    if (alreadySent)
                        continue;

                    if (failedBeforeReadingAttachment)
                        job.Retry();
                    else
                        job.ScheduleAutomaticReprocess(now);
                    messageIds.Add(job.EmailMessageId);
                    scheduled++;
                }

                foreach (var messageId in messageIds)
                    await EmailJobStateCoordinator.RecalculateAsync(
                        dbContext, messageId, cancellationToken);

                if (scheduled > 0)
                {
                    await dbContext.SaveChangesAsync(cancellationToken);
                    logger.LogInformation(
                        "Se reencolaron {JobCount} extracciones de correo sin resultado utilizable. " +
                        "Continuarán con backoff automático hasta poder procesarse.",
                        scheduled);
                }
            },
            IsolationLevel.ReadCommitted,
            cancellationToken);
    }

    private async Task ProcessJobAsync(
        EmailExtractionJob job,
        CancellationToken cancellationToken
    )
    {
        try
        {
            var message = await dbContext.EmailMessages.FirstOrDefaultAsync(
                item => item.Id == job.EmailMessageId && !item.IsDeleted,
                cancellationToken
            );
            if (message is null)
            {
                await MarkTerminalFailureAsync(
                    job,
                    "DataExtraction.EmailMessageNotFound",
                    "No se encontró el correo asociado al trabajo.",
                    cancellationToken
                );
                return;
            }

            if (ReadBoolean(configuration["EmailIngestion:ArchivePreviousMonths"], true)
                && EmailHistoricalMonthPolicy.ShouldArchive(message.ReceivedAt, DateTime.UtcNow)
                && !job.PricingRequestId.HasValue && !job.PricingImportBatchId.HasValue)
            {
                job.MarkIgnored(EmailHistoricalMonthCleanup.ArchiveReason);
                if (message.Status != EmailMessageStatus.Extracted)
                    message.MarkIgnored(EmailHistoricalMonthCleanup.ArchiveReason);
                await dbContext.SaveChangesAsync(cancellationToken);
                return;
            }

            // Pending jobs from older worker versions must not resurrect an email
            // that has already been classified as outside supported modalities.
            if (message.Status == EmailMessageStatus.Invalid)
            {
                job.MarkIgnored(EmailTariffModalityPolicy.InvalidReason);
                await dbContext.SaveChangesAsync(cancellationToken);
                return;
            }

            var ignoreReason = EmailSubjectIgnorePolicy.GetIgnoreReason(
                message.Subject, message.FromAddress, message.FromName,
                message.BodyText, message.BodyHtml
            );
            if (ignoreReason is not null)
            {
                job.MarkIgnored(ignoreReason);
                message.MarkIgnored(ignoreReason);
                await dbContext.SaveChangesAsync(cancellationToken);
                return;
            }

            var account = await dbContext.EmailIngestionAccounts.FirstOrDefaultAsync(
                item => item.Id == message.EmailIngestionAccountId && !item.IsDeleted,
                cancellationToken
            );
            if (account is null)
            {
                await MarkTerminalFailureAsync(
                    job,
                    "DataExtraction.EmailAccountNotFound",
                    "No se encontró la cuenta de correo asociada al mensaje.",
                    cancellationToken
                );
                return;
            }

            if (
                await IgnoreUnsupportedAttachmentAsync(
                    job,
                    message,
                    cancellationToken
                )
            )
            {
                return;
            }

            if (job.SourceType == EmailContentSourceType.Body)
            {
                // Previously queued body jobs must be validated too, otherwise
                // older unrelated messages will keep reentering the retry loop.
                var bodyEvidence = string.Join("\n", new[]
                {
                    message.Subject,
                    EmailPricingContentSelector.SelectPreferredBody(
                        message.BodyText, message.BodyHtml)
                }.Where(value => !string.IsNullOrWhiteSpace(value)));
                if (!EmailTariffModalityPolicy.HasSupportedModality(bodyEvidence))
                {
                    job.MarkIgnored(EmailTariffModalityPolicy.InvalidReason);
                    await EmailJobStateCoordinator.RecalculateAsync(
                        dbContext, message.Id, cancellationToken);
                    await dbContext.SaveChangesAsync(cancellationToken);
                    return;
                }

                var processableAttachments = await GetProcessableAttachmentsAsync(
                    message.Id,
                    cancellationToken
                );

                if (processableAttachments.Count > 0)
                {
                    // Reclassify at execution time as well. This closes body jobs that were
                    // queued by an older deployment before the attachment-first policy was
                    // introduced. A body is only processed alongside attachments when the
                    // selected current message section itself contains real tariff amounts.
                    var currentClassification = classifier.Classify(
                        message,
                        processableAttachments,
                        account
                    );

                    if (!currentClassification.ProcessBody)
                    {
                        job.MarkIgnored(
                            "Se omitió el cuerpo porque el correo contiene un adjunto tarifario soportado y la sección actual del mensaje no contiene una tarifa independiente con montos."
                        );
                        await EmailJobStateCoordinator.RecalculateAsync(
                            dbContext,
                            message.Id,
                            cancellationToken
                        );
                        await dbContext.SaveChangesAsync(cancellationToken);
                        return;
                    }
                }
            }

            var input = await BuildExtractionInputAsync(job, message, cancellationToken);
            var deterministicResponse = await automatedExtraction.ExtractDeterministicAsync(
                input.Request,
                cancellationToken
            );
            if (await StopInvalidAttachmentAsync(
                job, message, input, deterministicResponse, cancellationToken))
                return;

            var deterministicConfidence = classifier.CalculateExtractionConfidence(
                deterministicResponse,
                message,
                input.Attachment
            );
            var minimumDeterministicConfidence = ReadPercentage(
                configuration[
                    "AI:AutomaticExtraction:MinimumDeterministicConfidence"
                ],
                75m
            );
            var deterministicIsUsable = IsUsable(deterministicResponse);
            var forceAiConfigured = ReadBoolean(
                configuration["AI:AutomaticExtraction:ForceAiForEmail"],
                true
            );
            var requiresAiForComplexStructure = RequiresAiForComplexPricingEmail(
                message,
                job.SourceType,
                deterministicResponse
            );
            var forceAi = forceAiConfigured || requiresAiForComplexStructure;
            var classificationConfidence = message.ClassificationConfidence ?? 0m;
            var useClassificationConfidenceForBypass = ReadBoolean(
                configuration[
                    "AI:AutomaticExtraction:UseClassificationConfidenceForBypass"
                ],
                false
            );
            var hasHardBlockingIssues = HasHardBlockingIssues(
                deterministicResponse
            );
            var classificationAllowsBypass =
                useClassificationConfidenceForBypass
                && classificationConfidence >= minimumDeterministicConfidence;
            var deterministicAllowsBypass =
                deterministicConfidence >= minimumDeterministicConfidence;
            var bypassAiWhenDeterministicRowsExist = ReadBoolean(
                configuration[
                    "AI:AutomaticExtraction:BypassAiWhenDeterministicRowsExist"
                ],
                true
            );
            // When the deterministic extractor already produced structurally complete
            // rows, keep them for both email bodies and attachments. Unknown Config values
            // are reviewable and must not cause AI to replace a full PDF matrix with a
            // truncated interpretation.
            var deterministicRowsAllowBypass =
                bypassAiWhenDeterministicRowsExist
                && deterministicIsUsable
                && !hasHardBlockingIssues;

            // An attachment is the primary source of truth. If the deterministic parser
            // already reconstructed complete rows, do not force a second AI interpretation
            // just because ForceAiForEmail is enabled globally. That was the path that
            // replaced valid PDF/XLSX rows with "AI no encontró filas" results.
            if (
                job.SourceType == EmailContentSourceType.Attachment
                && deterministicRowsAllowBypass
            )
            {
                logger.LogInformation(
                    "Trabajo de adjunto {EmailExtractionJobId} conserva {RowCount} filas determinísticas completas sin reinterpretarlas con AI. Confianza {DeterministicConfidence:0.##}%.",
                    job.Id,
                    deterministicResponse.Rows.Count,
                    deterministicConfidence
                );

                await CompleteWithDeterministicResultAsync(
                    job,
                    message,
                    account,
                    input,
                    deterministicResponse,
                    deterministicConfidence,
                    cancellationToken
                );
                return;
            }

            if (
                !forceAi
                && classificationAllowsBypass
                && deterministicIsUsable
                && !hasHardBlockingIssues
            )
            {
                logger.LogInformation(
                    "Trabajo {EmailExtractionJobId} se resolverá sin AI por confianza de clasificación y extracción determinística válida. "
                        + "Clasificación {ClassificationConfidence:0.##}%; "
                        + "determinística {DeterministicConfidence:0.##}%; umbral {Threshold:0.##}%.",
                    job.Id,
                    classificationConfidence,
                    deterministicConfidence,
                    minimumDeterministicConfidence
                );

                await CompleteWithDeterministicResultAsync(
                    job,
                    message,
                    account,
                    input,
                    deterministicResponse,
                    deterministicConfidence,
                    cancellationToken
                );
                return;
            }

            if (
                !forceAi
                && deterministicIsUsable
                && (deterministicAllowsBypass || deterministicRowsAllowBypass)
                && !hasHardBlockingIssues
            )
            {
                var bypassReason = deterministicRowsAllowBypass
                    && !deterministicAllowsBypass
                        ? "filas determinísticas revisables"
                        : "confianza determinística";

                logger.LogInformation(
                    "Trabajo {EmailExtractionJobId} se resolverá sin AI por {BypassReason}. "
                        + "Clasificación {ClassificationConfidence:0.##}%; "
                        + "determinística {DeterministicConfidence:0.##}%; umbral {Threshold:0.##}%.",
                    job.Id,
                    bypassReason,
                    classificationConfidence,
                    deterministicConfidence,
                    minimumDeterministicConfidence
                );

                await CompleteWithDeterministicResultAsync(
                    job,
                    message,
                    account,
                    input,
                    deterministicResponse,
                    deterministicConfidence,
                    cancellationToken
                );
                return;
            }

            logger.LogInformation(
                "Trabajo {EmailExtractionJobId} requiere AI. "
                    + "Confianza de clasificación {ClassificationConfidence:0.##}%; "
                    + "confianza determinística {DeterministicConfidence:0.##}%; "
                    + "umbral {Threshold:0.##}%; filas {RowCount}; usable {IsUsable}; "
                    + "bloqueos duros {HasHardBlockingIssues}; estructura compleja {RequiresAiForComplexStructure}.",
                job.Id,
                classificationConfidence,
                deterministicConfidence,
                minimumDeterministicConfidence,
                deterministicResponse.Rows.Count,
                deterministicIsUsable,
                hasHardBlockingIssues,
                requiresAiForComplexStructure
            );

            // Do not flood Ollama: deterministic results can still go directly to
            // Pricing, but an unresolved source must wait if AI already has enough
            // outstanding requests. A capacity deferral does not consume a retry.
            var maximumOutstandingAi = Math.Clamp(
                ReadPositiveInt(configuration["AI:AsyncEmail:MaxOutstandingRequests"], 12),
                1, 256);
            var outstandingAi = await dbContext.EmailExtractionJobs
                .AsNoTracking()
                .CountAsync(item => !item.IsDeleted
                    && (item.Status == EmailExtractionJobStatus.AwaitingAi
                        || item.Status == EmailExtractionJobStatus.AiProcessing),
                    cancellationToken);
            if (outstandingAi >= maximumOutstandingAi)
            {
                var delaySeconds = Math.Clamp(
                    ReadPositiveInt(configuration["AI:AsyncEmail:BackpressureDelaySeconds"], 90),
                    15, 3600);
                job.DeferForAiCapacity(DateTime.UtcNow.AddSeconds(delaySeconds));
                await EmailJobStateCoordinator.RecalculateAsync(
                    dbContext, message.Id, cancellationToken);
                await dbContext.SaveChangesAsync(cancellationToken);
                logger.LogInformation(
                    "Análisis AI diferido para {EmailExtractionJobId}: {Outstanding}/{Maximum} "
                        + "solicitudes en espera; nuevo intento en {DelaySeconds}s.",
                    job.Id, outstandingAi, maximumOutstandingAi, delaySeconds);
                return;
            }

            var prepared = await automatedExtraction.PrepareAiRequestAsync(
                input.Request,
                deterministicResponse,
                new AutomatedPricingExtractionContext(
                    message.Id,
                    input.Attachment?.Id,
                    message.FromAddress,
                    message.Subject,
                    message.BodyText,
                    message.BodyHtml,
                    job.SourceType.ToString(),
                    ForceAiAnalysis: false
                ),
                imageStoragePath: null,
                cancellationToken
            );
            var payloadJson = JsonSerializer.Serialize(prepared.Payload, JsonOptions);
            var aiRequest = EmailAiAnalysisRequest.Create(
                job.Id,
                message.Id,
                input.Attachment?.Id,
                deterministicResponse.ExtractionExecutionId,
                job.ProvisionalPricingImportId,
                input.Request.CorrelationId,
                prepared.RequestHash,
                payloadJson,
                imageStoragePath: null,
                imageContentType: null
            );
            var integrationEvent =
                new AiPricingEmailAnalysisRequestedIntegrationEvent(
                    Guid.NewGuid(),
                    aiRequest.Id,
                    job.Id,
                    message.Id,
                    input.Attachment?.Id,
                    job.ProvisionalPricingImportId,
                    deterministicResponse.ExtractionExecutionId,
                    input.Request.CorrelationId,
                    prepared.RequestHash,
                    BuildPayloadUrl(aiRequest.Id),
                    DateTime.UtcNow
                );

            await dbContext.ExecuteInRetryableTransactionAsync(
                async () =>
                {
                    message.MarkProcessing();
                    await dbContext.EmailAiAnalysisRequests.AddAsync(
                        aiRequest,
                        cancellationToken
                    );
                    job.MarkAwaitingAi(
                        aiRequest.Id,
                        deterministicResponse.ExtractionExecutionId,
                        prepared.RequestHash
                    );
                    await outbox.WriteAsync(
                        typeof(AiPricingEmailAnalysisRequestedIntegrationEvent).FullName!,
                        AsyncEmailMessageTypes.AiRequested,
                        integrationEvent,
                        integrationEvent.CorrelationId,
                        cancellationToken
                    );
                    await dbContext.SaveChangesAsync(cancellationToken);
                },
                IsolationLevel.ReadCommitted,
                cancellationToken
            );

            logger.LogInformation(
                "Trabajo {EmailExtractionJobId} preparado para AI sin espera bloqueante. "
                    + "Solicitud {AiRequestId}; correo {EmailMessageId}; adjunto {EmailAttachmentId}; "
                    + "CorrelationId {CorrelationId}; RequestHash {RequestHash}.",
                job.Id,
                aiRequest.Id,
                message.Id,
                input.Attachment?.Id,
                input.Request.CorrelationId,
                prepared.RequestHash
            );
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            logger.LogError(
                exception,
                "Falló la preparación asíncrona del trabajo {EmailExtractionJobId}.",
                job.Id
            );
            await PersistRetryOrFailureAsync(job.Id, exception);
        }
    }

    /// <summary>
    /// A supported file extension does not prove an attachment contains an FCL,
    /// LCL, FTL, LTL or air rate. Use the actual converted content to stop
    /// conclusively unrelated documents before sending them to AI/Pricing.
    /// Unreadable files are not automatically declared invalid.
    /// </summary>
    private async Task<bool> StopInvalidAttachmentAsync(
        EmailExtractionJob job,
        EmailMessage message,
        EmailExtractionInput input,
        ExtractPricingDataResponse result,
        CancellationToken cancellationToken)
    {
        var attachment = input.Attachment;
        if (attachment is null || markItDown is null
            || !MarkItDownConverter.SupportsExtension(attachment.FileExtension))
            return false;

        // Native parsing may already have produced a valid FCL/LCL/AIR/etc
        // matrix; never discard it because the email subject is generic.
        if (result.Rows.Any(row =>
            string.Equals(row.ContainerType, "AIR", StringComparison.OrdinalIgnoreCase)
            || EmailTariffModalityPolicy.HasSupportedModality(row.ContainerType)))
            return false;

        var markdown = await markItDown.ConvertAsync(
            input.Request.FileContent,
            attachment.FileName,
            attachment.ContentType,
            attachment.FileExtension,
            cancellationToken);

        if (string.IsNullOrWhiteSpace(markdown))
            return false; // Scanned PDF/images may need visual AI instead.

        var clearlyUnrelated = EmailTariffModalityPolicy.IsReadableAndUnrelated(markdown);
        var evidence = string.Join("\n", new[]
        {
            message.Subject, message.BodyText, message.BodyHtml,
            attachment.FileName, markdown
        }.Where(value => !string.IsNullOrWhiteSpace(value)));
        var hasSupportedMode = EmailTariffModalityPolicy.HasSupportedModality(evidence);

        if (clearlyUnrelated)
        {
            job.MarkIgnored(EmailTariffModalityPolicy.InvalidReason);
            await EmailJobStateCoordinator.RecalculateAsync(
                dbContext, message.Id, cancellationToken);
            await dbContext.SaveChangesAsync(cancellationToken);
            logger.LogInformation(
                "Se descartó el adjunto {EmailAttachmentId}: sin tarifas de modalidad admitida.",
                attachment.Id);
            return true;
        }

        // Legible but without enough evidence: do not retry indefinitely or
        // invent a modality; allow a human to review the original document.
        if (!hasSupportedMode && markdown.Length >= 60)
        {
            job.MarkNeedsReview(
                result.ExtractionExecutionId, 0m,
                "No se identificó una modalidad FTL, LTL, aérea, LCL o FCL. "
                + "Requiere revisión manual; se detuvo el reproceso automático.",
                "DataExtraction.UnrecognizedTariffModality");
            await EmailJobStateCoordinator.RecalculateAsync(
                dbContext, message.Id, cancellationToken);
            await dbContext.SaveChangesAsync(cancellationToken);
            return true;
        }

        return false;
    }

    private async Task<bool> IgnoreUnsupportedAttachmentAsync(
        EmailExtractionJob job,
        EmailMessage message,
        CancellationToken cancellationToken
    )
    {
        if (
            job.SourceType != EmailContentSourceType.Attachment
            || !job.EmailAttachmentId.HasValue
        )
        {
            return false;
        }

        var attachment = await dbContext.EmailAttachments.FirstOrDefaultAsync(
            item => item.Id == job.EmailAttachmentId.Value && !item.IsDeleted,
            cancellationToken
        );
        if (attachment is null || EmailAttachmentExtractionPolicy.IsSupported(attachment))
        {
            return false;
        }

        job.MarkIgnored(
            $"El adjunto '{attachment.FileName}' no se extrajo. Solo se permiten {EmailAttachmentExtractionPolicy.SupportedTypesDescription}; los formatos no compatibles quedan almacenados sin extracción."
        );
        await EmailJobStateCoordinator.RecalculateAsync(
            dbContext,
            message.Id,
            cancellationToken
        );
        await dbContext.SaveChangesAsync(cancellationToken);
        return true;
    }

    private async Task CompleteHighConfidenceWithoutAiAsync(
        EmailExtractionJob job,
        EmailMessage message,
        ExtractPricingDataResponse deterministicResponse,
        decimal classificationConfidence,
        decimal deterministicConfidence,
        bool hasHardBlockingIssues,
        CancellationToken cancellationToken
    )
    {
        var reason = deterministicResponse.Rows.Count == 0
            ? $"El correo fue clasificado con {classificationConfidence:0.##}% de confianza, pero la extracción determinística no produjo filas. Se envía a revisión sin llamar a AI."
            : $"El correo fue clasificado con {classificationConfidence:0.##}% de confianza, pero presenta validaciones bloqueantes. Se envía a revisión sin llamar a AI.";
        var errorCode = deterministicResponse.ErrorCode
            ?? (hasHardBlockingIssues
                ? "DataExtraction.HighConfidenceBlockingIssues"
                : "DataExtraction.HighConfidenceNoRows");

        job.MarkNeedsReview(
            deterministicResponse.ExtractionExecutionId,
            Math.Max(classificationConfidence, deterministicConfidence),
            reason,
            errorCode
        );
        await EmailJobStateCoordinator.RecalculateAsync(
            dbContext,
            message.Id,
            cancellationToken
        );
        await dbContext.SaveChangesAsync(cancellationToken);

        logger.LogWarning(
            "Trabajo {EmailExtractionJobId} no usará AI pese a no ser utilizable. "
                + "Clasificación {ClassificationConfidence:0.##}%; determinística {DeterministicConfidence:0.##}%; "
                + "filas {RowCount}; bloqueos {HasHardBlockingIssues}.",
            job.Id,
            classificationConfidence,
            deterministicConfidence,
            deterministicResponse.Rows.Count,
            hasHardBlockingIssues
        );
    }

    private async Task CompleteWithDeterministicResultAsync(
        EmailExtractionJob job,
        EmailMessage message,
        EmailIngestionAccount account,
        EmailExtractionInput input,
        ExtractPricingDataResponse response,
        decimal confidence,
        CancellationToken cancellationToken
    )
    {
        if (!response.ExtractionExecutionId.HasValue)
        {
            job.MarkNeedsReview(
                response.ExtractionExecutionId,
                confidence,
                "La normalización determinística superó el umbral, pero no produjo ExtractionExecutionId.",
                "DataExtraction.MissingExtractionExecutionId"
            );
            await EmailJobStateCoordinator.RecalculateAsync(
                dbContext,
                job.EmailMessageId,
                cancellationToken
            );
            await dbContext.SaveChangesAsync(cancellationToken);
            return;
        }

        input.Attachment?.MarkExtracted();
        var shouldSendToPricing =
            account.AutoSendToPricing
            && confidence >= account.AutoSendMinConfidence;

        if (!shouldSendToPricing)
        {
            job.MarkNeedsReview(
                response.ExtractionExecutionId,
                confidence,
                $"Extracción determinística completada con confianza {confidence:0.##}%. "
                    + "No se invocó AI porque el resultado fue utilizable y no presentó bloqueos duros, "
                    + "pero requiere revisión antes de crear la tarifa en Pricing.",
                "DataExtraction.DeterministicReviewRequired"
            );
            await EmailJobStateCoordinator.RecalculateAsync(
                dbContext,
                job.EmailMessageId,
                cancellationToken
            );
            await dbContext.SaveChangesAsync(cancellationToken);

            logger.LogInformation(
                "Trabajo {EmailExtractionJobId} resuelto sin AI con {Confidence:0.##}% y enviado a revisión.",
                job.Id,
                confidence
            );
            return;
        }

        var requestId = Guid.NewGuid();
        var pricingEvent = new PricingImportFromExtractionRequestedIntegrationEvent(
            Guid.NewGuid(),
            requestId,
            job.Id,
            response.ExtractionExecutionId.Value,
            job.ProvisionalPricingImportId,
            message.Id,
            input.Attachment?.Id,
            "Email",
            message.FromAddress,
            message.Subject,
            input.Request.OriginalFileName,
            confidence,
            $"{job.SourceType}:Deterministic",
            input.Request.CorrelationId,
            response,
            DateTime.UtcNow
        );

        await dbContext.ExecuteInRetryableTransactionAsync(
            async () =>
            {
                job.MarkAwaitingPricingFromDeterministic(
                    requestId,
                    response.ExtractionExecutionId.Value,
                    confidence
                );
                await outbox.WriteAsync(
                    typeof(PricingImportFromExtractionRequestedIntegrationEvent).FullName!,
                    AsyncEmailMessageTypes.PricingRequested,
                    pricingEvent,
                    pricingEvent.CorrelationId,
                    cancellationToken
                );
                message.MarkProcessing();
                await dbContext.SaveChangesAsync(cancellationToken);
            },
            IsolationLevel.ReadCommitted,
            cancellationToken
        );

        logger.LogInformation(
            "Trabajo {EmailExtractionJobId} resuelto sin AI y enviado a Pricing. "
                + "Confianza {Confidence:0.##}%; ExtractionExecutionId {ExtractionExecutionId}; "
                + "PricingRequestId {PricingRequestId}.",
            job.Id,
            confidence,
            response.ExtractionExecutionId,
            requestId
        );
    }

    private static bool HasHardBlockingIssues(
        ExtractPricingDataResponse response
    )
    {
        return response.Issues.Any(issue =>
            issue.IsBlocking && !IsReviewablePricingIssue(issue.Code)
        );
    }

    private static bool IsReviewablePricingIssue(string code)
    {
        return ReviewablePricingIssueCodes.Contains(code)
            || code.StartsWith("unknown_", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsUsable(ExtractPricingDataResponse response)
    {
        return response.Success
            && response.Rows.Count > 0
            && response.Summary.TotalRows > 0;
    }

    private async Task PersistRetryOrFailureAsync(Guid jobId, Exception exception)
    {
        try
        {
            dbContext.ChangeTracker.Clear();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var job = await dbContext.EmailExtractionJobs.FirstOrDefaultAsync(
                item => item.Id == jobId && !item.IsDeleted,
                timeout.Token
            );
            if (job is null)
            {
                return;
            }
            if (job.Status != EmailExtractionJobStatus.Extracting)
            {
                logger.LogInformation(
                    "El trabajo {EmailExtractionJobId} ya quedó en estado {Status}; "
                        + "no se sobrescribe después de un resultado de commit ambiguo.",
                    job.Id,
                    job.Status
                );
                return;
            }

            var maximumAttempts = ReadPositiveInt(
                configuration["EmailIngestion:MaxExtractionAttemptCount"],
                3
            );
            var errorMessage = Limit(exception.GetBaseException().Message, 4000);
            if (job.AttemptCount >= maximumAttempts)
            {
                job.MarkFailed(
                    job.ExtractionExecutionId,
                    "DataExtraction.AsyncEmailPreparationFailed",
                    errorMessage
                );
            }
            else
            {
                var delaySeconds = ReadPositiveInt(
                    configuration["EmailIngestion:ExtractionRetryDelaySeconds"],
                    30
                );
                job.ScheduleRetry(
                    "DataExtraction.AsyncEmailPreparationFailed",
                    errorMessage,
                    DateTime.UtcNow.AddSeconds(delaySeconds)
                );
            }

            await EmailJobStateCoordinator.RecalculateAsync(
                dbContext,
                job.EmailMessageId,
                timeout.Token
            );
            await dbContext.SaveChangesAsync(timeout.Token);
        }
        catch (Exception persistenceException)
        {
            dbContext.ChangeTracker.Clear();
            logger.LogCritical(
                persistenceException,
                "No se pudo persistir el retry/fallo del trabajo {EmailExtractionJobId}.",
                jobId
            );
        }
    }

    private async Task MarkTerminalFailureAsync(
        EmailExtractionJob job,
        string errorCode,
        string errorMessage,
        CancellationToken cancellationToken
    )
    {
        job.MarkFailed(job.ExtractionExecutionId, errorCode, errorMessage);
        await EmailJobStateCoordinator.RecalculateAsync(
            dbContext,
            job.EmailMessageId,
            cancellationToken
        );
        await dbContext.SaveChangesAsync(cancellationToken);
    }

    private async Task<EmailExtractionInput> BuildExtractionInputAsync(
        EmailExtractionJob job,
        EmailMessage message,
        CancellationToken cancellationToken
    )
    {
        if (job.SourceType == EmailContentSourceType.Attachment)
        {
            if (!job.EmailAttachmentId.HasValue)
            {
                throw new InvalidOperationException(
                    "El trabajo de adjunto no tiene EmailAttachmentId."
                );
            }

            var attachment = await dbContext.EmailAttachments.FirstOrDefaultAsync(
                item => item.Id == job.EmailAttachmentId.Value && !item.IsDeleted,
                cancellationToken
            ) ?? throw new InvalidOperationException(
                "No se encontró el adjunto asociado al trabajo."
            );
            if (!EmailAttachmentExtractionPolicy.IsSupported(attachment))
            {
                throw new InvalidOperationException(
                    $"El formato del adjunto no es compatible. Solo se permiten {EmailAttachmentExtractionPolicy.SupportedTypesDescription}."
                );
            }

            var attachmentContent = await fileStorage.ReadAsync(
                attachment.StoragePath,
                cancellationToken
            );
            var request = new ExtractionDataRequest(
                job.ProvisionalPricingImportId,
                $"email-{message.Id:N}-{attachment.Id:N}",
                attachment.FileName,
                attachment.ContentType,
                attachment.FileExtension,
                attachment.SizeBytes,
                attachment.FileHash,
                null,
                null,
                "Email Ingestion Worker",
                attachmentContent
            )
            {
                SourceOriginType = "EmailAttachment",
                // Keep the specialized PDF/Excel parsers for the first attempt.
                // Subsequent retries prioritize MarkItDown for new table structure.
                PreferMarkItDown = job.AttemptCount > 1
                    || new[] { ".doc", ".docx", ".pptx", ".msg", ".eml", ".html", ".htm", ".rtf" }
                        .Contains(attachment.FileExtension, StringComparer.OrdinalIgnoreCase),
                SourceOriginId = attachment.Id,
                SourceEmailMessageId = message.Id,
                SourceEmailAttachmentId = attachment.Id,
                SourceEmailSubject = message.Subject,
                SourceEmailBodyText = message.BodyText,
                SourceEmailBodyHtml = message.BodyHtml,
                StoragePath = attachment.StoragePath,
            };

            return new EmailExtractionInput(request, attachment);
        }

        // MarkItDown is the primary reader for the body, including HTML tables.
        // Keep the original content selector as a safe fallback.
        var body = markItDown is null ? null : await markItDown.ConvertEmailBodyAsync(
            message.BodyText,
            message.BodyHtml,
            cancellationToken
        );
        body ??= EmailPricingContentSelector.SelectPreferredBody(
            message.BodyText,
            message.BodyHtml
        );
        if (string.IsNullOrWhiteSpace(body))
        {
            throw new InvalidOperationException("El correo no tiene cuerpo para procesar.");
        }

        // Use a focused plain-text representation for deterministic extraction.
        // Outlook HTML frequently splits one rate sentence across several block
        // elements and includes months of quoted history in the same body.
        const string extension = ".txt";
        const string contentType = "text/plain";
        var content = Encoding.UTF8.GetBytes(body);
        var fileName = $"email-body-{message.Id:N}{extension}";
        var requestBody = new ExtractionDataRequest(
            job.ProvisionalPricingImportId,
            $"email-{message.Id:N}-body",
            fileName,
            contentType,
            extension,
            content.LongLength,
            FileHashCalculator.ComputeSha256(content),
            null,
            null,
            "Email Ingestion Worker",
            content
        )
        {
            SourceOriginType = "EmailBody",
            SourceOriginId = message.Id,
            SourceEmailMessageId = message.Id,
            SourceEmailSubject = message.Subject,
            SourceEmailBodyText = message.BodyText,
            SourceEmailBodyHtml = message.BodyHtml,
        };

        return new EmailExtractionInput(requestBody, null);
    }

    private async Task<IReadOnlyCollection<EmailAttachment>> GetProcessableAttachmentsAsync(
        Guid emailMessageId,
        CancellationToken cancellationToken
    )
    {
        var attachments = await dbContext.EmailAttachments
            .Where(attachment =>
                attachment.EmailMessageId == emailMessageId
                && !attachment.IsDeleted
                && attachment.SizeBytes > 0)
            .OrderBy(attachment => attachment.CreatedAtUtc)
            .ToListAsync(cancellationToken);

        return attachments
            .Where(EmailAttachmentExtractionPolicy.IsSupported)
            .ToArray();
    }

    private static bool RequiresAiForComplexPricingEmail(
        EmailMessage message,
        EmailContentSourceType sourceType,
        ExtractPricingDataResponse deterministicResponse
    )
    {
        if (sourceType != EmailContentSourceType.Body)
        {
            return false;
        }

        // Known deterministic body parsers already expand grouped routes and
        // validate every row through the normal extraction pipeline. Do not send
        // a complete NAC/FAK matrix back to a local model, because the AI result
        // could truncate or replace dozens of valid route combinations.
        if (HasCompleteDeterministicEmailMatrix(deterministicResponse))
        {
            return false;
        }

        var body = string.Join(
            "\n",
            new[] { message.Subject, message.BodyText, message.BodyHtml }
                .Where(value => !string.IsNullOrWhiteSpace(value))
        );
        if (string.IsNullOrWhiteSpace(body))
        {
            return false;
        }

        var hasParallelAmountsAndCarriers =
            System.Text.RegularExpressions.Regex.IsMatch(
                body,
                @"(?:USD|EUR|CRC|\$|€|₡)\s*\d[\d,.]*\s*/\s*\d[\d,.]*",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase
            )
            && System.Text.RegularExpressions.Regex.IsMatch(
                body,
                @"\bCarrier\s+[A-Z0-9 .&'-]+\s*/\s*[A-Z0-9 .&'-]+",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase
            );
        var hasGroupedRoutes = System.Text.RegularExpressions.Regex.IsMatch(
            body,
            @"\bPOL\s*:\s*[^\r\n]+/[^\r\n]+",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase
        ) && System.Text.RegularExpressions.Regex.IsMatch(
            body,
            @"\bPOD\s*:\s*[^\r\n]+/[^\r\n]+",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase
        );
        var hasScopedCommercialGroups =
            body.Contains("Below the details", StringComparison.OrdinalIgnoreCase)
            && body.Contains("COMM:", StringComparison.OrdinalIgnoreCase);
        var hasArbitraryCharges = System.Text.RegularExpressions.Regex.IsMatch(
            body,
            @"\(\s*\+?\s*arb\s+(?:USD|EUR|CRC)?\s*\d+",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase
        );
        var deterministicContainsGroupedValues = deterministicResponse.Rows.Any(row =>
            ContainsGroupedValue(row.OriginPort)
            || ContainsGroupedValue(row.PortOfExit)
            || ContainsGroupedValue(row.DestinationPort)
            || ContainsGroupedValue(row.Carrier)
        );

        return deterministicContainsGroupedValues
            || (hasParallelAmountsAndCarriers && hasGroupedRoutes)
            || (hasGroupedRoutes && hasScopedCommercialGroups)
            || hasArbitraryCharges;
    }


    internal static bool HasCompleteDeterministicEmailMatrix(
        ExtractPricingDataResponse response
    )
    {
        if (response.Rows.Count == 0)
        {
            return false;
        }

        return response.Rows.All(row =>
            row.SourceSheetName
                is "EMAIL NAC Narrative"
                    or "EMAIL FCL Matrix"
                    or "EMAIL FCL Cell Stream"
            && !string.IsNullOrWhiteSpace(row.OriginPort)
            && !string.IsNullOrWhiteSpace(row.PortOfExit)
            && !string.IsNullOrWhiteSpace(row.ContainerType)
            && !string.IsNullOrWhiteSpace(row.Carrier)
            && !string.IsNullOrWhiteSpace(row.Currency)
            && row.ValidFrom.HasValue
            && row.ValidTo.HasValue
            && row.OceanFreight.HasValue
        );
    }

    private static bool ContainsGroupedValue(string? value)
    {
        return !string.IsNullOrWhiteSpace(value)
            && (value.Contains('/') || value.Contains(';') || value.Contains('|'));
    }

    private static string BuildPayloadUrl(Guid requestId)
    {
        return $"/api/internal/data-extraction/ai-email-requests/{requestId}";
    }

    private static bool ReadBoolean(string? value, bool fallback)
    {
        return bool.TryParse(value, out var parsed) ? parsed : fallback;
    }

    private static int ReadPositiveInt(string? value, int fallback)
    {
        return int.TryParse(value, out var parsed) && parsed > 0 ? parsed : fallback;
    }

    private static decimal ReadPercentage(string? value, decimal fallback)
    {
        return decimal.TryParse(
            value,
            System.Globalization.NumberStyles.Number,
            System.Globalization.CultureInfo.InvariantCulture,
            out var parsed
        )
            ? Math.Clamp(parsed, 0m, 100m)
            : Math.Clamp(fallback, 0m, 100m);
    }

    private static string Limit(string value, int maximumLength)
    {
        return value.Length <= maximumLength ? value : value[..maximumLength];
    }

    private sealed record EmailExtractionInput(
        ExtractionDataRequest Request,
        EmailAttachment? Attachment
    );
}
