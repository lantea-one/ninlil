using System.Collections.Concurrent;
using Microsoft.Extensions.Options;
using Ninlil.Common.Extension.Enum;
using Ninlil.Common.Extension.Type;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Data.Abstractions.Enum;
using Ninlil.Dns.Server.Core.Events;
using Ninlil.Dns.Server.QueryLog;

// Define our namespace.
namespace Ninlil.Dns.Server.Statistics;

/// <summary>
///     Collects DNS answers in memory. A drain swaps the active batch and waits for deliveries
///     that already entered it, so one answer's counters reach storage in the same batch.
/// </summary>
internal sealed class DnsStatisticsAccumulator(IOptions<StatisticsOptions> options)
{
    private static readonly Dictionary<DnsResourceRecordTypeEnum, string> TypeNames = System
        .Enum.GetValues<DnsResourceRecordTypeEnum>()
        .Distinct()
        .ToDictionary(
            type => type,
            type =>
                $"qtype.{type.ToDescription(GetEnumDescriptionsTypeExtension.DefaultAttributeChecks)}"
        );

    private static readonly Dictionary<DnsResponseCodeEnum, string> CodeNames = System
        .Enum.GetValues<DnsResponseCodeEnum>()
        .Distinct()
        .ToDictionary(
            code => code,
            code =>
                $"rcode.{code.ToDescription(GetEnumDescriptionsTypeExtension.DefaultAttributeChecks)}"
        );

    private static readonly Dictionary<DnsAnswerSourceEnum, string> SourceNames = System
        .Enum.GetValues<DnsAnswerSourceEnum>()
        .Distinct()
        .ToDictionary(
            source => source,
            source =>
                $"source.{source.ToDescription(GetEnumDescriptionsTypeExtension.DefaultAttributeChecks)}"
        );

    // Admissions outlive drains so a frequently flushed hour still has one limit per key kind.
    private readonly RecentHours<HourAdmissions> admissions = new();
    private Accumulation active = new();

    /// <summary>
    ///     Records an answer under the privacy level in effect at event delivery.
    /// </summary>
    public void Record(DnsQueryAnsweredEvent answer, QueryLogPrivacyLevelEnum privacyLevel)
    {
        DateTimeOffset minute = Align(answer.OccurredAtUtc, TimeSpan.TicksPerMinute);
        DateTimeOffset hour = Align(answer.OccurredAtUtc, TimeSpan.TicksPerHour);
        Accumulation batch = Enter();
        try
        {
            HourAdmissions keys = admissions.GetOrAdd(hour);
            if (keys == null)
            {
                Interlocked.Increment(ref batch.LateAnswers);
                return;
            }

            HourCounts counts = batch.Hours.GetOrAdd(hour);
            if (counts == null)
                return;

            bool blocked = answer.AnswerSource == DnsAnswerSourceEnum.Blocked;
            CounterSet<string> counters = counts.Minutes.GetOrAdd(minute, static _ => new());
            counters.Add("queries.total", 1);
            if (blocked)
                counters.Add("queries.blocked", 1);
            if (answer.AnswerSource == DnsAnswerSourceEnum.Cache)
                counters.Add("queries.cached", 1);
            if (answer.ResponseCode == DnsResponseCodeEnum.NxDomain)
                counters.Add("queries.nxdomain", 1);
            if (answer.ResponseCode == DnsResponseCodeEnum.ServerFailure)
                counters.Add("queries.servfail", 1);

            if (answer.ElapsedMicroseconds > 0)
            {
                counters.Add("latency.sum.us", answer.ElapsedMicroseconds);
                counters.Add("latency.count", 1);
                if (!string.IsNullOrWhiteSpace(answer.Upstream))
                    counts
                        .Upstreams.GetOrAdd((minute, answer.Upstream), static _ => new())
                        .Record(answer.ElapsedMicroseconds);
            }

            counts.Mix.Add(
                answer.QueriedType is { } type
                    ? TypeNames.GetValueOrDefault(type, "qtype.OTHER")
                    : "qtype.OTHER",
                1
            );
            counts.Mix.Add(CodeNames.GetValueOrDefault(answer.ResponseCode, "rcode.OTHER"), 1);
            counts.Mix.Add(SourceNames.GetValueOrDefault(answer.AnswerSource, "source.Other"), 1);

            if (
                privacyLevel < QueryLogPrivacyLevelEnum.DomainRedacted
                && !string.IsNullOrEmpty(answer.QueriedName)
            )
            {
                string domain = answer.QueriedName.ToLowerInvariant();
                RecordTop(DnsQueryTopKindEnum.Domain, domain);
                if (blocked)
                    RecordTop(DnsQueryTopKindEnum.BlockedDomain, domain);
            }

            if (QueryLogPrivacy.ClientKey(answer.RemoteAddress, privacyLevel) is { } client)
                RecordTop(DnsQueryTopKindEnum.Client, client);

            void RecordTop(DnsQueryTopKindEnum kind, string key) =>
                counts.TopItems.Add((kind, keys.Admit(kind, key, options.Value.MaxKeysPerHour)), 1);
        }
        finally
        {
            Interlocked.Decrement(ref batch.Writers);
        }
    }

    /// <summary>
    ///     Hands the completed data to the writer as independent minute and hour increments.
    /// </summary>
    public async ValueTask<DnsStatisticsBatch> DrainAsync()
    {
        Accumulation detached = Interlocked.Exchange(ref active, new Accumulation());
        while (Volatile.Read(ref detached.Writers) != 0)
            await Task.Yield();

        List<StatisticsCounter> metrics = [];
        List<StatisticsTopCount> topItems = [];
        foreach ((DateTimeOffset hour, HourCounts counts) in detached.Hours.Values)
        {
            Dictionary<string, long> hourCounters = new(StringComparer.Ordinal);
            foreach ((DateTimeOffset minute, CounterSet<string> counters) in counts.Minutes)
            {
                foreach ((string name, long value) in counters.Values)
                    AddMinute(minute, name, value);
            }

            foreach (
                ((DateTimeOffset minute, string label), UpstreamCount counter) in counts.Upstreams
            )
            {
                AddMinute(minute, $"upstream.{label}.latency.sum.us", counter.Sum);
                AddMinute(minute, $"upstream.{label}.count", counter.Count);
            }

            foreach ((string name, long value) in counts.Mix.Values)
                hourCounters.Add(name, value);
            foreach ((string name, long value) in hourCounters)
                metrics.Add(new(hour, 3600, name, value));
            foreach (((DnsQueryTopKindEnum kind, string key), long count) in counts.TopItems.Values)
                topItems.Add(new(hour, kind, key, count));

            void AddMinute(DateTimeOffset minute, string name, long value)
            {
                metrics.Add(new(minute, 60, name, value));
                hourCounters[name] = hourCounters.GetValueOrDefault(name) + value;
            }
        }

        return new(metrics, topItems, detached.Hours.Discarded + detached.LateAnswers);
    }

    internal static DateTimeOffset Align(DateTimeOffset utc, long ticksPerBucket) =>
        new(utc.UtcTicks - utc.UtcTicks % ticksPerBucket, TimeSpan.Zero);

    private Accumulation Enter()
    {
        while (true)
        {
            Accumulation batch = Volatile.Read(ref active);
            Interlocked.Increment(ref batch.Writers);
            // A drain can swap the batch while this writer is claiming it.
            if (ReferenceEquals(batch, Volatile.Read(ref active)))
                return batch;

            Interlocked.Decrement(ref batch.Writers);
        }
    }

    /// <summary>
    ///     Holds counts and the leases of deliveries still writing them.
    /// </summary>
    private sealed class Accumulation
    {
        public readonly RecentHours<HourCounts> Hours = new();
        public long LateAnswers;
        public int Writers;
    }

    /// <summary>
    ///     Holds minute counters and the hourly dimensions for one answer window.
    /// </summary>
    private sealed class HourCounts
    {
        public readonly ConcurrentDictionary<DateTimeOffset, CounterSet<string>> Minutes = new();
        public readonly ConcurrentDictionary<(DateTimeOffset, string), UpstreamCount> Upstreams =
            new();
        public readonly CounterSet<string> Mix = new();
        public readonly CounterSet<(DnsQueryTopKindEnum, string)> TopItems = new();
    }

    /// <summary>
    ///     Retains the most recent UTC hour and its predecessor, keeping memory bounded while
    ///     the database is slow and allowing an answer to arrive across an hour boundary.
    /// </summary>
    private sealed class RecentHours<T>
        where T : class, new()
    {
        private readonly ConcurrentDictionary<DateTimeOffset, T> hours = new();
        private readonly object gate = new();
        private DateTimeOffset latest;
        public long Discarded;

        public IEnumerable<KeyValuePair<DateTimeOffset, T>> Values => hours;

        public T GetOrAdd(DateTimeOffset hour)
        {
            if (hours.TryGetValue(hour, out T value))
                return value;

            lock (gate)
            {
                if (hour > latest)
                {
                    latest = hour;
                    foreach (DateTimeOffset previous in hours.Keys)
                    {
                        if (
                            latest - previous > TimeSpan.FromHours(1)
                            && hours.TryRemove(previous, out _)
                        )
                            Discarded++;
                    }
                }
                else if (latest - hour > TimeSpan.FromHours(1))
                {
                    Discarded++;
                    return null;
                }

                return hours.GetOrAdd(hour, static _ => new());
            }
        }
    }

    /// <summary>
    ///     Reserves at most the configured number of keys for each top-item kind during an hour.
    /// </summary>
    private sealed class HourAdmissions
    {
        private readonly object gate = new();
        private readonly HashSet<string>[] keys =
        [
            new(StringComparer.Ordinal),
            new(StringComparer.Ordinal),
            new(StringComparer.Ordinal),
        ];

        public string Admit(DnsQueryTopKindEnum kind, string key, int limit)
        {
            // DNS presentation escapes can expand a valid wire name beyond the storage key limit.
            if (key.Length > 255)
                return StatisticsDimensions.TopOverflowKey;

            HashSet<string> set = keys[(int)kind];
            lock (gate)
            {
                if (set.Count < limit)
                {
                    set.Add(key);
                    return key;
                }

                return set.Contains(key) ? key : StatisticsDimensions.TopOverflowKey;
            }
        }
    }

    /// <summary>
    ///     Uses atomic increments on existing counters while deliveries share a live batch.
    /// </summary>
    private sealed class CounterSet<TKey>
        where TKey : notnull
    {
        private readonly ConcurrentDictionary<TKey, Counter> counters = new();

        public IEnumerable<KeyValuePair<TKey, long>> Values =>
            counters.Select(item => KeyValuePair.Create(item.Key, item.Value.Value));

        public void Add(TKey key, long delta)
        {
            Counter counter = counters.GetOrAdd(key, static _ => new());
            Interlocked.Add(ref counter.Value, delta);
        }
    }

    /// <summary>
    ///     Stores a mutable count shared by deliveries of the same dimension.
    /// </summary>
    private sealed class Counter
    {
        public long Value;
    }

    /// <summary>
    ///     Keeps the numerator and denominator for an upstream's mean.
    /// </summary>
    private sealed class UpstreamCount
    {
        public long Sum;
        public long Count;

        public void Record(long elapsedMicroseconds)
        {
            Interlocked.Add(ref Sum, elapsedMicroseconds);
            Interlocked.Increment(ref Count);
        }
    }
}
