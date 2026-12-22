using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Dns.Server.Tsig.Options;

// Define our namespace.
namespace Ninlil.Dns.Server.Tsig.Tests;

/// <summary>
///     This class checks that a change to <see cref="TsigServiceOptions" /> reaches
///     <see cref="TsigService.SignAsync" /> on the next call, without a restart. It writes the
///     setting through <see cref="Server.Presets.PresetConfigurationFileApplier" /> (what
///     <c>Ninlil.Web.Controllers.TsigSettingsController.Patch</c> calls) into a JSON file loaded
///     with reload-on-change, and uses an in-memory key repository.
///     <see cref="TsigService" /> must read its options through
///     <see cref="IOptionsMonitor{TOptions}" />; an <see cref="IOptions{TOptions}" /> value is
///     cached for the life of the process, even for a scoped service.
/// </summary>
public sealed class TsigServiceHotReloadTests
{
    /// <summary>
    ///     Serves one fixed TSIG key so the reload test exercises options changes independently of
    ///     storage.
    /// </summary>
    private sealed class SingleKeyTsigKeyRepository(TsigKeyEntity key) : ITsigKeyRepository
    {
        /// <summary>Returns the fixture key when its name matches exactly.</summary>
        public Task<TsigKeyEntity> FindByNameAsync(
            string name,
            CancellationToken stoppingToken = default
        ) => Task.FromResult(name == key.Name ? key : null);

        /// <summary>
        ///     Rejects lookups by ID because the fixture loads keys by name or as a snapshot.
        /// </summary>
        public Task<TsigKeyEntity> GetByIdAsync(
            Guid id,
            CancellationToken stoppingToken = default
        ) => throw new NotSupportedException();

        /// <summary>Returns the single fixture key for cache warming.</summary>
        public Task<IReadOnlyList<TsigKeyEntity>> ListAsync(
            System.Linq.Expressions.Expression<Func<TsigKeyEntity, bool>> predicate = null,
            CancellationToken stoppingToken = default
        ) => Task.FromResult<IReadOnlyList<TsigKeyEntity>>([key]);

        /// <summary>Rejects inserting keys into the fixed fixture.</summary>
        public Task AddAsync(TsigKeyEntity entity, CancellationToken stoppingToken = default) =>
            throw new NotSupportedException();

        /// <summary>Rejects updating the fixed fixture key through the repository.</summary>
        public void Update(TsigKeyEntity entity) => throw new NotSupportedException();

        /// <summary>Rejects removing the fixed fixture key.</summary>
        public void Remove(TsigKeyEntity entity) => throw new NotSupportedException();

        /// <summary>Rejects paged searches because signing loads the snapshot directly.</summary>
        public Task<IReadOnlyList<TsigKeyEntity>> SearchAsync(
            int skip,
            int take,
            CancellationToken stoppingToken = default
        ) => throw new NotSupportedException();

        /// <summary>Rejects count requests because signing never pages the key list.</summary>
        public Task<int> CountAsync(CancellationToken stoppingToken = default) =>
            throw new NotSupportedException();

        /// <summary>
        ///     Rejects cluster invite lookups because the fixture serves an ordinary signing key.
        /// </summary>
        public Task<IReadOnlyList<TsigKeyEntity>> ListUnusedClusterInviteKeysAsync(
            CancellationToken stoppingToken = default
        ) => throw new NotSupportedException();
    }

    /// <summary>
    ///     Checks that a configuration preset update changes the Fudge field on the next signature
    ///     without rebuilding the service.
    /// </summary>
    [Fact]
    public async Task AWriteThroughPresetConfigurationFileApplier_ChangesTheFudgeTheVeryNextSignAsyncCallEmbeds_WithNoRestart()
    {
        // A directory for this test rather than the shared temp directory: the file watcher
        // behind reloadOnChange reports every change in the directory it watches, and on a busy
        // machine unrelated churn there can overflow its queue and drop the change we wait for.
        string directory = Directory
            .CreateTempSubdirectory("ninlil-dns-tsig-fudge-hot-reload-")
            .FullName;
        string path = Path.Combine(directory, "appsettings.json");

        try
        {
            // A reload-on-change JSON file source, the same kind the web host uses for its
            // configuration files.
            IConfigurationRoot configuration = new ConfigurationBuilder()
                .AddJsonFile(path, optional: true, reloadOnChange: true)
                .Build();

            ServiceCollection services = new();
            services.Configure<TsigServiceOptions>(
                configuration.GetSection(TsigServiceOptions.SectionName)
            );
            await using ServiceProvider provider = services.BuildServiceProvider();

            IOptionsMonitor<TsigServiceOptions> monitor = provider.GetRequiredService<
                IOptionsMonitor<TsigServiceOptions>
            >();

            // The file does not exist yet, so this is the compiled-in default.
            Assert.Equal((ushort)300, monitor.CurrentValue.DefaultFudgeSeconds);

            TsigSecretProtector protector = new(new EphemeralDataProtectionProvider());
            TsigKeyEntity key = new()
            {
                Name = "test-key",
                AlgorithmName = "hmac-sha256.",
                SecretEncrypted = protector.Protect(new byte[32]),
                IsDisabled = false,
            };

            using TsigKeyCacheHost keys = new(
                new SingleKeyTsigKeyRepository(key),
                TimeProvider.System
            );
            TsigService service = new(protector, monitor, keys.Cache, TimeProvider.System);

            DnsMessage before = await service.SignAsync(
                new DnsMessage { Id = 1, IsResponse = true },
                key.Name,
                1
            );
            Assert.Equal((ushort)300, before.Tsig.Fudge);

            // The same write TsigSettingsController.Patch makes.
            await Server.Presets.PresetConfigurationFileApplier.ApplyAsync(
                [
                    new Server.Presets.PresetConfigurationSetting(
                        TsigServiceOptions.SectionName,
                        nameof(TsigServiceOptions.DefaultFudgeSeconds),
                        (ushort)600
                    ),
                ],
                path
            );

            // The JSON configuration provider debounces file-change notifications by a few hundred
            // milliseconds. Wait up to ten seconds for the written value itself, not for the first
            // change notification: a notification can arrive for an earlier state of the file and
            // reload before the final content is visible.
            for (
                int attempt = 0;
                attempt < 200 && !(monitor.CurrentValue.DefaultFudgeSeconds == 600);
                attempt++
            )
                await Task.Delay(50);

            Assert.True(
                monitor.CurrentValue.DefaultFudgeSeconds == 600,
                "The configuration reload did not happen within the timeout."
            );
            Assert.Equal((ushort)600, monitor.CurrentValue.DefaultFudgeSeconds);

            // The same instance, built before the write, now signs with the new fudge, so the
            // value is re-read per call rather than captured at construction.
            DnsMessage after = await service.SignAsync(
                new DnsMessage { Id = 2, IsResponse = true },
                key.Name,
                2
            );
            Assert.Equal((ushort)600, after.Tsig.Fudge);
        }
        finally
        {
            try
            {
                Directory.Delete(directory, recursive: true);
            }
            catch (IOException)
            {
                // Best-effort cleanup; a leftover temporary directory is harmless.
            }
        }
    }
}
