using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Dns.Server.Core.Events;
using Ninlil.Dns.Server.Core.Events.Broker;

// Define our namespace.
namespace Ninlil.Dns.Server.Notifications;

/// <summary>
///     Delivers events from <see cref="NotificationDeliverySubscriber{TEvent}" /> to enabled
///     channels and resumes saved payloads for <see cref="NotificationDeliveryRetrySweepService" />.
///     Senders run concurrently. Repository access stays sequential because the scope shares
///     one unit of work. Each batch commits once, so a crash can repeat a pending delivery.
/// </summary>
public sealed class NotificationDeliveryService(
    INotificationChannelRepository channelRepository,
    INotificationDeliveryRepository deliveryRepository,
    IUnitOfWork unitOfWork,
    IEnumerable<INotificationChannelSender> senders,
    IOptionsMonitor<NotificationDeliveryOptions> options,
    ILogger<NotificationDeliveryService> logger
)
{
    private const int MaxConcurrentAttempts = 16;
    private readonly Dictionary<NotificationChannelKindEnum, INotificationChannelSender> byKind =
        senders.ToDictionary(sender => sender.Kind);

    /// <summary>
    ///     Sends one synthetic event directly, including for a disabled channel. A test has
    ///     no history entry and never schedules a retry.
    /// </summary>
    public async Task<DeliveryAttemptOutcome> SendTestAsync(
        NotificationChannelEntity channel,
        CancellationToken stoppingToken
    )
    {
        stoppingToken.ThrowIfCancellationRequested();
        string eventTypeName = channel.EventTypeNames.FirstOrDefault() ?? "DnsZoneChanged";
        if (
            !byKind.ContainsKey(channel.Kind)
            || !NotificationEventCatalog.IsDeliverable(eventTypeName)
        )
            return new(
                false,
                null,
                "Unsupported notification channel or event type.",
                IsPermanent: true
            );

        IDnsServerEvent sample = NotificationTemplateRenderer.CreateTestEvent(eventTypeName);
        var result = await RenderAndSendAsync(channel, sample, eventTypeName, stoppingToken);
        return result.Outcome;
    }

    /// <summary>Renders and records one delivery per matching channel, including failed attempts.</summary>
    public async Task DeliverAsync(IDnsServerEvent domainEvent, CancellationToken stoppingToken)
    {
        string eventTypeName = DnsServerEventTypeRegistry.GetName(domainEvent);
        IReadOnlyList<NotificationChannelEntity> enabled = await channelRepository.ListEnabledAsync(
            stoppingToken
        );
        NotificationChannelEntity[] matching =
        [
            .. enabled.Where(channel =>
                byKind.ContainsKey(channel.Kind)
                && channel.EventTypeNames.Contains(eventTypeName, StringComparer.Ordinal)
            ),
        ];
        if (matching.Length == 0)
            return;

        NotificationDeliveryEntity[] deliveries = new NotificationDeliveryEntity[matching.Length];
        await Parallel.ForEachAsync(
            Enumerable.Range(0, matching.Length),
            BatchOptions(stoppingToken),
            async (index, token) =>
            {
                NotificationChannelEntity channel = matching[index];
                var result = await RenderAndSendAsync(channel, domainEvent, eventTypeName, token);
                NotificationDeliveryEntity delivery = new()
                {
                    Id = Guid.NewGuid(),
                    CreatedAtUtc = DateTimeOffset.UtcNow,
                    ChannelId = channel.Id,
                    ChannelName = channel.Name,
                    ChannelKind = channel.Kind,
                    EventTypeName = eventTypeName,
                    Payload = result.Payload,
                    MaxAttempts = AttemptLimit(channel.Kind, channel.MaxDeliveryAttempts),
                };
                ApplyOutcome(delivery, result.Outcome, channel.Name);
                deliveries[index] = delivery;
            }
        );

        foreach (NotificationDeliveryEntity delivery in deliveries)
            await deliveryRepository.AddAsync(delivery, stoppingToken);
        await unitOfWork.SaveChangesAsync(stoppingToken);
    }

    /// <summary>Resumes one saved delivery with the same rules as the periodic sweep.</summary>
    public async Task ResumeAttemptAsync(
        NotificationDeliveryEntity attempt,
        CancellationToken stoppingToken
    ) => await ResumeDueAsync([attempt], stoppingToken);

    /// <summary>
    ///     Loads current destinations once per channel. Disabled channels keep their remaining
    ///     attempts. A change of kind makes the saved payload incompatible with its destination.
    /// </summary>
    /// <returns>The number of deliveries handed to senders.</returns>
    public async Task<int> ResumeDueAsync(
        IReadOnlyList<NotificationDeliveryEntity> due,
        CancellationToken stoppingToken
    )
    {
        if (due.Count == 0)
            return 0;

        Dictionary<Guid, NotificationChannelEntity> channels = [];
        foreach (Guid id in due.Select(attempt => attempt.ChannelId).Distinct())
            channels[id] = await channelRepository.GetByIdAsync(id, stoppingToken);

        List<(NotificationDeliveryEntity Attempt, NotificationChannelEntity Channel)> ready = [];
        foreach (NotificationDeliveryEntity attempt in due)
        {
            NotificationChannelEntity channel = channels[attempt.ChannelId];
            attempt.MaxAttempts = AttemptLimit(attempt.ChannelKind, attempt.MaxAttempts);
            if (
                channel is null
                || channel.Kind != attempt.ChannelKind
                || !byKind.ContainsKey(attempt.ChannelKind)
                || attempt.AttemptCount >= attempt.MaxAttempts
            )
            {
                attempt.Status = NotificationDeliveryStatusEnum.DeadLettered;
                attempt.LastErrorMessage =
                    channel is null ? "The target channel no longer exists."
                    : attempt.AttemptCount >= attempt.MaxAttempts
                        ? "The delivery has reached its attempt limit."
                    : "The target channel no longer supports this delivery kind.";
                attempt.NextRetryDueUtc = null;
                attempt.CompletedAtUtc = DateTimeOffset.UtcNow;
                logger.LogWarning(
                    "Dead-lettering notification {AttemptId} for '{Name}' ({Reason}).",
                    attempt.Id,
                    attempt.ChannelName,
                    attempt.LastErrorMessage
                );
            }
            else if (channel.IsDisabled)
                attempt.NextRetryDueUtc = DateTimeOffset.UtcNow.Add(
                    options.CurrentValue.SweepInterval
                );
            else
                ready.Add((attempt, channel));
        }

        DeliveryAttemptOutcome[] outcomes = new DeliveryAttemptOutcome[ready.Count];
        await Parallel.ForEachAsync(
            Enumerable.Range(0, ready.Count),
            BatchOptions(stoppingToken),
            async (index, token) =>
            {
                var (attempt, channel) = ready[index];
                outcomes[index] = await SendOnceAsync(channel, attempt.Payload, token);
            }
        );
        for (int index = 0; index < ready.Count; index++)
            ApplyOutcome(ready[index].Attempt, outcomes[index], ready[index].Channel.Name);

        foreach (NotificationDeliveryEntity attempt in due)
            deliveryRepository.Update(attempt);
        await unitOfWork.SaveChangesAsync(stoppingToken);
        return ready.Count;
    }

    private static int AttemptLimit(NotificationChannelKindEnum kind, int configured) =>
        kind == NotificationChannelKindEnum.Email
            ? Math.Clamp(configured, 1, 2)
            : Math.Max(1, configured);

    private static ParallelOptions BatchOptions(CancellationToken stoppingToken) =>
        new() { MaxDegreeOfParallelism = MaxConcurrentAttempts, CancellationToken = stoppingToken };

    private async Task<(string Payload, DeliveryAttemptOutcome Outcome)> RenderAndSendAsync(
        NotificationChannelEntity channel,
        IDnsServerEvent domainEvent,
        string eventTypeName,
        CancellationToken stoppingToken
    )
    {
        string payload;
        try
        {
            payload = byKind[channel.Kind].Render(channel, domainEvent, eventTypeName);
        }
        catch (Exception) when (!stoppingToken.IsCancellationRequested)
        {
            // A broken template must not lose other channels' results. There is no payload to retry.
            return (
                string.Empty,
                new(
                    false,
                    null,
                    "The notification template could not be rendered.",
                    IsPermanent: true
                )
            );
        }
        return (payload, await SendOnceAsync(channel, payload, stoppingToken));
    }

    private async Task<DeliveryAttemptOutcome> SendOnceAsync(
        NotificationChannelEntity channel,
        string payload,
        CancellationToken stoppingToken
    )
    {
        try
        {
            return await byKind[channel.Kind].SendAsync(channel, payload, stoppingToken);
        }
        catch (Exception) when (!stoppingToken.IsCancellationRequested)
        {
            // A sender exception can include credentials. Keep it out of history and logs.
            return new(false, null, "The notification sender failed unexpectedly.");
        }
    }

    /// <summary>
    ///     This method sets the <see cref="NotificationDeliveryEntity.Status" />,
    ///     <see cref="NotificationDeliveryEntity.NextRetryDueUtc" /> and
    ///     <see cref="NotificationDeliveryEntity.CompletedAtUtc" /> of
    ///     <paramref name="attempt" /> from an attempt's outcome and logs it. Both
    ///     <see cref="DeliverAsync" /> and <see cref="ResumeDueAsync" /> use it, so they agree on
    ///     when a delivery has succeeded or run out of attempts. A permanent failure (see
    ///     <see cref="DeliveryAttemptOutcome.IsPermanent" />) dead-letters the delivery at once,
    ///     whatever its attempt count, because no retry can succeed.
    /// </summary>
    private void ApplyOutcome(
        NotificationDeliveryEntity attempt,
        DeliveryAttemptOutcome outcome,
        string channelName
    )
    {
        attempt.AttemptCount++;
        attempt.LastAttemptedAtUtc = DateTimeOffset.UtcNow;
        attempt.LastHttpStatusCode = outcome.StatusCode;
        attempt.LastErrorMessage = outcome.ErrorMessage;

        if (outcome.Success)
        {
            attempt.Status = NotificationDeliveryStatusEnum.Succeeded;
            attempt.NextRetryDueUtc = null;
            attempt.CompletedAtUtc = DateTimeOffset.UtcNow;

            logger.LogInformation(
                "Delivered notification to channel '{Name}' (attempt {Attempt}/{MaxAttempts}), status {StatusCode}.",
                channelName,
                attempt.AttemptCount,
                attempt.MaxAttempts,
                outcome.StatusCode
            );
            return;
        }

        if (!outcome.IsPermanent && attempt.AttemptCount < attempt.MaxAttempts)
        {
            attempt.Status = NotificationDeliveryStatusEnum.Pending;
            attempt.NextRetryDueUtc = DateTimeOffset.UtcNow.Add(
                ComputeBackoffDelay(attempt.AttemptCount)
            );

            logger.LogWarning(
                "Notification channel '{Name}' delivery attempt {Attempt}/{MaxAttempts} failed ({Reason}). Next retry due {NextRetryDueUtc:O}.",
                channelName,
                attempt.AttemptCount,
                attempt.MaxAttempts,
                outcome.ErrorMessage,
                attempt.NextRetryDueUtc
            );
            return;
        }

        attempt.Status = NotificationDeliveryStatusEnum.DeadLettered;
        attempt.NextRetryDueUtc = null;
        attempt.CompletedAtUtc = DateTimeOffset.UtcNow;

        if (outcome.IsPermanent)
        {
            logger.LogError(
                "Dead-lettering notification to channel '{Name}' delivery at attempt {Attempt}: {Reason}",
                channelName,
                attempt.AttemptCount,
                outcome.ErrorMessage
            );
            return;
        }

        logger.LogError(
            "Giving up on notification to channel '{Name}' after {MaxAttempts} delivery attempts ({Reason}).",
            channelName,
            attempt.MaxAttempts,
            outcome.ErrorMessage
        );
    }

    /// <summary>
    ///     This method computes the backoff before the attempt after
    ///     <paramref name="completedAttemptNumber" />: <see cref="NotificationDeliveryOptions.InitialRetryDelay" />
    ///     doubled after each failed attempt, capped at
    ///     <see cref="NotificationDeliveryOptions.MaxRetryDelay" />.
    /// </summary>
    private TimeSpan ComputeBackoffDelay(int completedAttemptNumber)
    {
        NotificationDeliveryOptions deliveryOptions = options.CurrentValue;
        double multiplier = Math.Pow(2, completedAttemptNumber - 1);
        double candidateMilliseconds =
            deliveryOptions.InitialRetryDelay.TotalMilliseconds * multiplier;

        double cappedMilliseconds = Math.Min(
            candidateMilliseconds,
            deliveryOptions.MaxRetryDelay.TotalMilliseconds
        );

        return TimeSpan.FromMilliseconds(cappedMilliseconds);
    }
}
