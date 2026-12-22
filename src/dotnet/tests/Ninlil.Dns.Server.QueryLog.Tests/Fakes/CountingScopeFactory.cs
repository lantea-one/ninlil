using Microsoft.Extensions.DependencyInjection;
using Ninlil.Dns.Data.Abstractions.Repository;

// Define our namespace.
namespace Ninlil.Dns.Server.QueryLog.Tests.Fakes;

/// <summary>
///     This class wraps an <see cref="IServiceScopeFactory" /> so that the
///     <see cref="IUnitOfWork" /> of every scope it creates counts its
///     <see cref="IUnitOfWork.SaveChangesAsync" /> calls in <see cref="SaveChangesCount" />, then
///     saves through the real unit of work. The writer tests use it to show how many batches were
///     saved.
/// </summary>
/// <param name="inner">The factory that creates the real scopes.</param>
public sealed class CountingScopeFactory(IServiceScopeFactory inner) : IServiceScopeFactory
{
    private int _saveChangesCount;

    /// <summary>
    ///     This property contains how many saves went through scopes of this factory.
    /// </summary>
    public int SaveChangesCount => Volatile.Read(ref _saveChangesCount);

    /// <inheritdoc />
    public IServiceScope CreateScope() => new CountingScope(inner.CreateAsyncScope(), this);

    /// <summary>
    ///     Owns an inner scope and substitutes a provider that counts database saves.
    /// </summary>
    private sealed class CountingScope(AsyncServiceScope inner, CountingScopeFactory owner)
        : IServiceScope,
            IAsyncDisposable
    {
        /// <summary>Routes service lookups through the unit-of-work counter.</summary>
        public IServiceProvider ServiceProvider { get; } =
            new CountingProvider(inner.ServiceProvider, owner);

        /// <summary>Disposes the wrapped scope synchronously.</summary>
        public void Dispose() => inner.Dispose();

        /// <summary>Asynchronously disposes the wrapped scope.</summary>
        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }

    /// <summary>
    ///     Intercepts unit-of-work resolution while delegating all other services to the wrapped
    ///     provider.
    /// </summary>
    private sealed class CountingProvider(IServiceProvider inner, CountingScopeFactory owner)
        : IServiceProvider
    {
        /// <summary>
        ///     Wraps resolved units of work so their save calls increment the fixture counter.
        /// </summary>
        public object GetService(Type serviceType) =>
            serviceType == typeof(IUnitOfWork)
                ? new CountingUnitOfWork(inner.GetRequiredService<IUnitOfWork>(), owner)
                : inner.GetService(serviceType);
    }

    /// <summary>
    ///     Records persistence calls and delegates them to the real scoped unit of work.
    /// </summary>
    private sealed class CountingUnitOfWork(IUnitOfWork inner, CountingScopeFactory owner)
        : IUnitOfWork
    {
        /// <summary>Counts the invocation and saves the underlying changes.</summary>
        public Task<int> SaveChangesAsync(CancellationToken stoppingToken = default)
        {
            Interlocked.Increment(ref owner._saveChangesCount);
            return inner.SaveChangesAsync(stoppingToken);
        }
    }
}
