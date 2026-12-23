using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Protocol.DnsCrypt;
using Ninlil.Dns.Server.Core.Events;
using Ninlil.Dns.Server.Core.Pipeline;
using Ninlil.Dns.Server.Core.Resolution;
using Ninlil.Dns.Server.DnsCrypt;
using Ninlil.Dns.Server.Presets;
using Ninlil.Web.Tests.Fakes;

// Define our namespace.
namespace Ninlil.Web.Tests;

/// <summary>
///     This class checks that a DNSCrypt write made the way
///     <see cref="Controllers.TransportSettingsController.PatchDnsCrypt" /> makes it, through
///     <see cref="PresetConfigurationFileApplier" />, reaches a <see cref="DnsCryptUdpListener" />
///     built before the write, without a restart, as <c>RecursiveOptionsHotReloadTests</c> does
///     for <see cref="Ninlil.Dns.Server.Recursive.RecursiveServerOptions" />. The listener is built
///     once on a minimal pipeline. With <c>Enable</c> off, starting it binds nothing and a UDP
///     query to a loopback socket that never replies gets no answer; after <c>Enable</c> and
///     <c>ProviderName</c> are written (with <c>Port</c> 0, so the operating system picks the
///     port), the same instance is started again and answers a plaintext
///     certificate-discovery query on the port it reports; after it is stopped it answers
///     nothing.
///     <para>
///         It uses its own <see cref="IConfigurationRoot" /> and <see cref="ServiceProvider" />
///         instead of <see cref="NinlilDnsWebApplicationFactory" />, whose settings file is not a
///         configuration source (see <see cref="AppearanceOptionsHotReloadTests" />), so this is the
///         reload a deployment gets, where the settings file is <c>appsettings.json</c>.
///     </para>
/// </summary>
public class TransportSettingsHotReloadTests
{
    /// <summary>
    ///     This method builds a plaintext certificate-discovery query for a given provider name.
    /// </summary>
    private static byte[] BuildDiscoveryQuery(string providerName) =>
        DnsMessageWriter.Write(
            new DnsMessage
            {
                Id = 7,
                Opcode = DnsOpcodeEnum.Query,
                Questions =
                {
                    new DnsQuestion(
                        DnsName.Parse($"2.dnscrypt-cert.{providerName}"),
                        DnsResourceRecordTypeEnum.Txt,
                        DnsClassEnum.Internet
                    ),
                },
            }
        );

    /// <summary>
    ///     This method sends a single UDP packet at <c>127.0.0.1:<paramref name="port" /></c> and
    ///     waits up to <paramref name="wait" /> (two seconds when omitted) for a reply, returning
    ///     <see langword="null" /> instead of throwing when none arrives in time.
    /// </summary>
    private static async Task<byte[]> TrySendAndReceiveAsync(
        byte[] requestBytes,
        int port,
        TimeSpan? wait = null
    )
    {
        try
        {
            using UdpClient client = new();
            client.Connect(IPAddress.Loopback, port);
            await client.SendAsync(requestBytes);

            using CancellationTokenSource timeout = new(wait ?? TimeSpan.FromSeconds(2));
            UdpReceiveResult result = await client.ReceiveAsync(timeout.Token);
            return result.Buffer;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (SocketException)
        {
            return null;
        }
    }

    /// <summary>
    ///     The listener starts disabled and answers discovery after the runtime options change on
    ///     the same hosted instance.
    /// </summary>
    [Fact]
    public async Task AWriteThroughPresetConfigurationFileApplier_MakesTheSameDnsCryptListenerInstanceGenuinelyStartAnsweringWithNoRestart()
    {
        // A directory for this test rather than the shared temp directory: the file watcher
        // behind reloadOnChange reports every change in the directory it watches, and on a busy
        // machine unrelated churn there can overflow its queue and drop the change we wait for.
        string directory = Directory
            .CreateTempSubdirectory("ninlil-dns-dnscrypt-hot-reload-")
            .FullName;
        string configPath = Path.Combine(directory, "appsettings.json");
        string certificateStatePath = Path.Combine(directory, "certificates.json");

        // A loopback socket that receives and never replies stands for "nothing answers" while
        // DNSCrypt is off. The test owns it, so no other process can take its port.
        using Socket silentSocket = new(
            AddressFamily.InterNetwork,
            SocketType.Dgram,
            ProtocolType.Udp
        );
        silentSocket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        int silentPort = ((IPEndPoint)silentSocket.LocalEndPoint).Port;
        const string providerName = "hot-reload-test.invalid.";

        try
        {
            // A reload-on-change JSON file source, the kind appsettings.json is in a deployment.
            IConfigurationRoot configuration = new ConfigurationBuilder()
                .AddJsonFile(configPath, optional: true, reloadOnChange: true)
                .Build();

            ServiceCollection services = new();
            services.Configure<DnsCryptOptions>(
                configuration.GetSection(DnsCryptOptions.SectionName)
            );
            await using ServiceProvider provider = services.BuildServiceProvider();

            IOptionsMonitor<DnsCryptOptions> monitor = provider.GetRequiredService<
                IOptionsMonitor<DnsCryptOptions>
            >();

            // The file does not exist yet, so this is the compiled-in default: DNSCrypt off.
            Assert.False(monitor.CurrentValue.Enable);

            DnsServerEventPublisher eventPublisher = new(
                Microsoft.Extensions.Options.Options.Create(new DnsServerEventPublisherOptions()),
                NullLogger<DnsServerEventPublisher>.Instance
            );
            DnsQueryDispatcher dispatcher = new([], eventPublisher);
            await using DnsQueryProcessingPipeline pipeline = new(
                dispatcher,
                new StaticOptionsMonitor<DnsQueryProcessingPipelineOptions>(
                    new DnsQueryProcessingPipelineOptions()
                ),
                NullLogger<DnsQueryProcessingPipeline>.Instance
            );
            await pipeline.StartAsync(CancellationToken.None);

            FileDnsCryptCertificateStore store = new(
                Microsoft.Extensions.Options.Options.Create(
                    new DnsCryptOptions { CertificateStateFilePath = certificateStatePath }
                ),
                NullLogger<FileDnsCryptCertificateStore>.Instance
            );

            // Constructed once, as the singleton is, and never rebuilt during the test.
            DnsCryptUdpListener listener = new(
                pipeline,
                store,
                monitor,
                NullLogger<DnsCryptUdpListener>.Instance
            );

            byte[] discoveryQuery = BuildDiscoveryQuery(providerName);

            // Enable is false, so ExecuteAsync returns at once without binding a socket. A UDP
            // query gets no reply, which is checked rather than IsListening.
            await listener.StartAsync(CancellationToken.None);
            Assert.Null(await TrySendAndReceiveAsync(discoveryQuery, silentPort));
            await listener.StopAsync(CancellationToken.None);

            // The same call TransportSettingsController.PatchDnsCrypt makes.
            await PresetConfigurationFileApplier.ApplyAsync(
                [
                    new PresetConfigurationSetting(
                        DnsCryptOptions.SectionName,
                        nameof(DnsCryptOptions.Enable),
                        true
                    ),
                    new PresetConfigurationSetting(
                        DnsCryptOptions.SectionName,
                        nameof(DnsCryptOptions.Port),
                        0
                    ),
                    new PresetConfigurationSetting(
                        DnsCryptOptions.SectionName,
                        nameof(DnsCryptOptions.ProviderName),
                        providerName
                    ),
                ],
                configPath
            );

            // The JSON configuration provider debounces file-change notifications by a few hundred
            // milliseconds. Wait up to ten seconds for the written values themselves, not for the
            // first change notification: a notification can arrive for an earlier state of the
            // file and reload before the final content is visible.
            for (
                int attempt = 0;
                attempt < 200
                    && !(
                        monitor.CurrentValue.Enable
                        && monitor.CurrentValue.Port == 0
                        && monitor.CurrentValue.ProviderName == providerName
                    );
                attempt++
            )
                await Task.Delay(50);

            Assert.True(monitor.CurrentValue.Enable);
            Assert.Equal(0, monitor.CurrentValue.Port);
            Assert.Equal(providerName, monitor.CurrentValue.ProviderName);

            // The listener built before the write now binds and answers, with no restart or new
            // instance, because DnsCryptUdpListener reads its options through IOptionsMonitor.
            await listener.StartAsync(CancellationToken.None);

            // BackgroundService.StartAsync runs ExecuteAsync, socket bind included, as a
            // continuation rather than before returning. ManagedServiceRegistration.StartAsync
            // waits on IsListening for that reason; calling the listener directly, the test polls
            // it itself.
            DateTime deadline = DateTime.UtcNow + TimeSpan.FromSeconds(2);
            while (!listener.IsListening && DateTime.UtcNow < deadline)
                await Task.Delay(TimeSpan.FromMilliseconds(10));
            Assert.True(listener.IsListening);

            // Port 0 is what the file says; the port the socket got is on the listener.
            int port = listener.BoundPort;
            Assert.NotEqual(0, port);

            try
            {
                // The first answer builds the signed certificate and warms code paths, which
                // takes longer than the short wait the "no answer" checks use when the machine
                // is busy with other test projects.
                byte[] response = await TrySendAndReceiveAsync(
                    discoveryQuery,
                    port,
                    TimeSpan.FromSeconds(30)
                );
                Assert.NotNull(response);

                DnsMessage responseMessage = DnsMessageReader.Read(response);
                Assert.True(responseMessage.IsResponse);
                Assert.Equal(7, responseMessage.Id);
            }
            finally
            {
                await listener.StopAsync(CancellationToken.None);
            }

            // A stopped listener must leave the discovery probe unanswered.
            Assert.Null(await TrySendAndReceiveAsync(discoveryQuery, port));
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
