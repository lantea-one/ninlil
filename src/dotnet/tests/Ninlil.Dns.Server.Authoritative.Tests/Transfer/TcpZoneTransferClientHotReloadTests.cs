using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Common.Wire.Records;
using Ninlil.Dns.Server.Authoritative.Transfer;
using Ninlil.Dns.Server.Tsig;

// Define our namespace.
namespace Ninlil.Dns.Server.Authoritative.Tests.Transfer;

/// <summary>
///     This class checks, with loopback UDP sockets, that a change to
///     <see cref="ZoneTransferClientOptions" /> written through
///     <see cref="Server.Presets.PresetConfigurationFileApplier" /> (what
///     <c>Ninlil.Web.Controllers.ZoneTransferClientSettingsController.Patch</c> calls) into a
///     reload-on-change JSON file changes the port the next
///     <see cref="TcpZoneTransferClient.QuerySoaSerialAsync" /> uses, without a restart.
///     <see cref="TcpZoneTransferClient.PullAsync" /> reads its port and timeouts the same way, so
///     this one check stands for both methods. An <see cref="IOptions{TOptions}" /> value would be
///     cached for the life of the process.
/// </summary>
public sealed class TcpZoneTransferClientHotReloadTests
{
    /// <summary>
    ///     Provides the hot-reload fixture's TSIG dependency without engaging signature
    ///     verification.
    /// </summary>
    private sealed class NoOpTsigService : ITsigService
    {
        /// <summary>
        ///     Passes the query through unchanged because the fixture checks endpoint selection
        ///     only.
        /// </summary>
        public Task<DnsMessage> SignAsync(
            DnsMessage message,
            string keyName,
            ushort originalId,
            CancellationToken stoppingToken = default
        ) => Task.FromResult(message);

        /// <summary>Fails if the test uses the authenticated error-response path.</summary>
        public Task<DnsMessage> SignErrorResponseAsync(
            DnsMessage response,
            DnsTsigOptions requestTsig,
            TsigVerificationResult failure,
            CancellationToken stoppingToken = default
        ) => throw new NotSupportedException();

        /// <summary>Fails if the fixture is asked to verify an incoming signed request.</summary>
        public Task<TsigVerificationResult> VerifyAsync(
            byte[] rawMessage,
            int tsigRecordStartOffset,
            DnsMessage message,
            CancellationToken stoppingToken = default
        ) => throw new NotSupportedException();

        /// <summary>
        ///     Fails if the fixture is asked to sign the opening transfer response.
        /// </summary>
        public Task<DnsMessage> SignResponseAsync(
            DnsMessage message,
            string keyName,
            ushort originalId,
            byte[] requestMac,
            CancellationToken stoppingToken = default
        ) => throw new NotSupportedException();

        /// <summary>
        ///     Fails if the fixture is asked to sign a later frame in an authenticated transfer.
        /// </summary>
        public Task<DnsMessage> SignContinuationAsync(
            DnsMessage message,
            string keyName,
            ushort originalId,
            byte[] priorMac,
            CancellationToken stoppingToken = default
        ) => throw new NotSupportedException();

        /// <summary>
        ///     Fails if verification of an authenticated opening response becomes necessary.
        /// </summary>
        public Task<TsigVerificationResult> VerifyResponseAsync(
            byte[] rawMessage,
            int tsigRecordStartOffset,
            DnsMessage message,
            byte[] requestMac,
            string expectedKeyName,
            CancellationToken stoppingToken = default
        ) => throw new NotSupportedException();

        /// <summary>Fails if verification of a signed continuation becomes necessary.</summary>
        public Task<TsigVerificationResult> VerifyContinuationAsync(
            byte[] rawMessage,
            int tsigRecordStartOffset,
            DnsMessage message,
            byte[] priorMac,
            IReadOnlyList<byte[]> unsignedMessageBytesSincePriorTsig,
            string expectedKeyName,
            CancellationToken stoppingToken = default
        ) => throw new NotSupportedException();
    }

    /// <summary>
    ///     Checks that the same client receives the second primary's serial after the live port
    ///     change.
    /// </summary>
    [Fact]
    public async Task AWriteThroughPresetConfigurationFileApplier_ChangesWhichPortTheVeryNextSoaQueryTargets_WithNoRestart()
    {
        // A directory for this test rather than the shared temp directory: the file watcher
        // behind reloadOnChange reports every change in the directory it watches, and on a busy
        // machine unrelated churn there can overflow its queue and drop the change we wait for.
        string directory = Directory
            .CreateTempSubdirectory("ninlil-dns-zone-transfer-client-primary-port-hot-reload-")
            .FullName;
        string path = Path.Combine(directory, "appsettings.json");

        using UdpClient firstPrimary = new(new IPEndPoint(IPAddress.Loopback, 0));
        using UdpClient secondPrimary = new(new IPEndPoint(IPAddress.Loopback, 0));
        int firstPort = ((IPEndPoint)firstPrimary.Client.LocalEndPoint).Port;
        int secondPort = ((IPEndPoint)secondPrimary.Client.LocalEndPoint).Port;

        try
        {
            // A reload-on-change JSON file source, the same kind the web host uses for its
            // configuration files.
            IConfigurationRoot configuration = new ConfigurationBuilder()
                .AddJsonFile(path, optional: true, reloadOnChange: true)
                .Build();

            ServiceCollection services = new();
            services.Configure<ZoneTransferClientOptions>(
                configuration.GetSection(ZoneTransferClientOptions.SectionName)
            );
            await using ServiceProvider provider = services.BuildServiceProvider();

            IOptionsMonitor<ZoneTransferClientOptions> monitor = provider.GetRequiredService<
                IOptionsMonitor<ZoneTransferClientOptions>
            >();

            await Server.Presets.PresetConfigurationFileApplier.ApplyAsync(
                [
                    new Server.Presets.PresetConfigurationSetting(
                        ZoneTransferClientOptions.SectionName,
                        nameof(ZoneTransferClientOptions.PrimaryPort),
                        firstPort
                    ),
                    new Server.Presets.PresetConfigurationSetting(
                        ZoneTransferClientOptions.SectionName,
                        nameof(ZoneTransferClientOptions.SoaQueryTimeout),
                        "00:00:05"
                    ),
                ],
                path
            );

            await WaitForReloadAsync(monitor, () => monitor.CurrentValue.PrimaryPort == firstPort);

            TcpZoneTransferClient client = new(new NoOpTsigService(), monitor);
            DnsName zoneName = DnsName.Parse("example.test.");

            Task<uint?> firstQueryTask = client.QuerySoaSerialAsync(
                IPAddress.Loopback,
                zoneName,
                null
            );
            await RespondWithSoaAsync(firstPrimary, 42);
            Assert.Equal((uint)42, await firstQueryTask);

            // The same write ZoneTransferClientSettingsController.Patch makes, pointing PrimaryPort at
            // the second listener.
            await Server.Presets.PresetConfigurationFileApplier.ApplyAsync(
                [
                    new Server.Presets.PresetConfigurationSetting(
                        ZoneTransferClientOptions.SectionName,
                        nameof(ZoneTransferClientOptions.PrimaryPort),
                        secondPort
                    ),
                ],
                path
            );

            // Poll the value itself rather than trusting one OnChange: a late notification from the
            // first write can fire first.
            await WaitForReloadAsync(monitor, () => monitor.CurrentValue.PrimaryPort == secondPort);

            // The same client, built before the write, now uses the second listener, so the port is
            // re-read per call.
            Task<uint?> secondQueryTask = client.QuerySoaSerialAsync(
                IPAddress.Loopback,
                zoneName,
                null
            );
            await RespondWithSoaAsync(secondPrimary, 43);
            Assert.Equal((uint)43, await secondQueryTask);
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

    /// <summary>
    ///     The JSON provider debounces file-change notifications, so wait for the reload event
    ///     rather than a fixed delay.
    /// </summary>
    private static async Task WaitForReloadAsync(
        IOptionsMonitor<ZoneTransferClientOptions> monitor,
        Func<bool> condition
    )
    {
        CancellationTokenSource cts = new(TimeSpan.FromSeconds(10));
        while (!condition() && !cts.IsCancellationRequested)
            await Task.Delay(50);

        Assert.True(condition(), "The configuration reload did not happen within the timeout.");
    }

    /// <summary>
    ///     This method waits for an SOA query datagram on the given loopback listener and answers
    ///     it with a matching SOA record, the way a real primary would.
    /// </summary>
    private static async Task RespondWithSoaAsync(UdpClient listener, uint serial)
    {
        UdpReceiveResult received = await listener
            .ReceiveAsync()
            .WaitAsync(TimeSpan.FromSeconds(10));
        DnsMessage request = DnsMessageReader.Read(received.Buffer);
        DnsQuestion question = request.Questions[0];

        DnsMessage response = new()
        {
            Id = request.Id,
            IsResponse = true,
            Opcode = DnsOpcodeEnum.Query,
            ResponseCode = DnsResponseCodeEnum.NoError,
            Questions = { question },
            Answers =
            {
                new DnsResourceRecord(
                    question.Name,
                    DnsResourceRecordTypeEnum.Soa,
                    DnsClassEnum.Internet,
                    3600,
                    DnsRecordDataCodecRegistry.Encode(
                        DnsResourceRecordTypeEnum.Soa,
                        new SoaRecordData(DnsName.Root, DnsName.Root, serial, 0, 0, 0, 0)
                    )
                ),
            },
        };

        byte[] responseBytes = DnsMessageWriter.Write(response);
        await listener.SendAsync(responseBytes, received.RemoteEndPoint);
    }
}
