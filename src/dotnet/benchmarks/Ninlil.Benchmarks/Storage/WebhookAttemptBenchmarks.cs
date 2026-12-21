using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Configs;
using Microsoft.Extensions.DependencyInjection;
using Ninlil.Benchmarks.Seeding;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;

// Define our namespace.
namespace Ninlil.Benchmarks.Storage;

/// <summary>
///     This class measures the delivery-attempt page of a webhook subscription the way
///     <c>NotificationChannelsController</c> builds it: one page from <c>SearchByChannelIdAsync</c>
///     (sorted and sliced in the database) plus <c>CountByChannelIdAsync</c>.
/// </summary>
[Config(typeof(StorageConfig))]
public class WebhookAttemptBenchmarks : StorageBenchmarkBase
{
    private Guid _channelId;

    /// <inheritdoc />
    protected override async Task OnSetupAsync() =>
        _channelId = await InScopeAsync(async provider =>
            (
                await provider
                    .GetRequiredService<INotificationChannelRepository>()
                    .ListAsync(subscription =>
                        subscription.Name == BenchmarkDataSet.WebhookChannelName
                    )
            )[0].Id
        );

    private Task<int> Page(int skip) =>
        InScopeAsync(async provider =>
        {
            INotificationDeliveryRepository repository =
                provider.GetRequiredService<INotificationDeliveryRepository>();

            IReadOnlyList<NotificationDeliveryEntity> attempts =
                await repository.SearchByChannelIdAsync(_channelId, skip, 50);
            int total = await repository.CountByChannelIdAsync(_channelId);

            return attempts.Count + total;
        });

    /// <summary>The first page.</summary>
    [Benchmark]
    public Task<int> FirstPage() => Page(0);

    /// <summary>A page four fifths down the list.</summary>
    [Benchmark]
    public Task<int> DeepPage() => Page(Shape.WebhookAttempts * 4 / 5);
}
