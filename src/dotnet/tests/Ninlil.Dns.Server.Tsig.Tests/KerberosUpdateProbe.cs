using System.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Common.Wire.Records;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Dns.Protocol.Plain;
using Ninlil.Dns.Server.Core.Extension;
using Ninlil.Dns.Server.Core.Pipeline;
using Ninlil.Dns.Server.Core.Resolution;
using Ninlil.Dns.Server.Tsig.Extension;

// Define our namespace.
namespace Ninlil.Dns.Server.Tsig.Tests;

/// <summary>
///     Runs nsupdate with the fixture's Kerberos ticket and a Ninlil TCP listener. The zone
///     resolver supplies its primary name for service discovery and refuses the authenticated
///     update. The client must be able to read that signed refusal.
/// </summary>
internal static class KerberosUpdateProbe
{
    /// <summary>Exercises TKEY negotiation and request and response signing over loopback.</summary>
    public static async Task RunAsync()
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(45));
        HostApplicationBuilder builder = Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders();
        builder.Configuration.AddInMemoryCollection(
            new Dictionary<string, string>
            {
                ["DnsServer:Tsig:Gss:Enable"] = "true",
                ["DnsServer:Tsig:Gss:ServicePrincipalName"] = "DNS/dns.ninlil.test@NINLIL.TEST",
                ["DnsServer:Tsig:Gss:KeytabPath"] = "/run/dns.keytab",
            }
        );
        builder.Services.AddSingleton<ITsigKeyRepository>(new InMemoryTsigKeyRepository([]));
        builder.Services.AddSingleton<IEntityChangeNotifier, EntityChangeNotifier>();
        builder.Services.AddNinlilDnsServerCore(builder.Configuration);
        builder.Services.AddNinlilDnsServerTsig(builder.Configuration);
        UpdateObserver observer = new();
        builder.Services.AddSingleton<IDnsQueryResolver>(observer);
        builder.Services.Configure<PlainProtocolOptions>(options =>
        {
            options.ListenAddresses = "127.0.0.1";
            options.Port = 0;
        });
        builder.Services.AddSingleton<TcpDnsListener>();
        builder.Services.AddHostedService(services =>
            services.GetRequiredService<TcpDnsListener>()
        );

        using IHost host = builder.Build();
        await host.StartAsync(timeout.Token);
        try
        {
            TcpDnsListener listener = host.Services.GetRequiredService<TcpDnsListener>();
            while (listener.BoundPort == 0)
                await Task.Delay(10, timeout.Token);
            await VerifyRetryAsync(host.Services.GetRequiredService<DnsQueryProcessingPipeline>());
            await SendUpdateAsync(listener.BoundPort, observer, timeout.Token);
        }
        finally
        {
            await host.StopAsync();
        }
    }

    private static async Task VerifyRetryAsync(DnsQueryProcessingPipeline pipeline)
    {
        using MitKerberosInitiator client = new(false, "DNS/dns.ninlil.test@NINLIL.TEST");
        DnsMessage query = GssTkeyTestClient.Tkey(DnsName.Parse("retry.test"), client.Step([]));
        // Limit the UDP envelope so the acceptor must preserve the consumed AP-REQ for TCP.
        DnsMessage udp = await GssTkeyTestClient.SendAsync(
            pipeline,
            query,
            DnsTransportProtocolEnum.Udp,
            240
        );
        if (!udp.IsTruncated || udp.Tsig is not null)
            throw new InvalidOperationException("The native TKEY reply must exercise truncation.");
        DnsMessage tcp = await GssTkeyTestClient.SendAsync(
            pipeline,
            query,
            DnsTransportProtocolEnum.Tcp
        );
        TkeyRecordData answer = (TkeyRecordData)
            new TkeyRecordDataCodec().Read(tcp.Answers.Single().Data);
        if (answer.Error != DnsResponseCodeEnum.NoError || tcp.Tsig is null)
            throw new InvalidOperationException("The TCP retry lost its Kerberos exchange.");
        client.Step(answer.KeyData);
        DnsTsigOptions signature = tcp.Tsig;
        tcp.Tsig = null;
        byte[] digest = TsigCodec.BuildDigestInput(
            TsigDigestKindEnum.Request,
            DnsMessageWriter.Write(tcp),
            signature,
            null,
            null
        );
        if (!client.Complete || !client.Verify(digest, signature.Mac))
            throw new InvalidOperationException("The TCP retry failed mutual authentication.");
    }

    private static async Task SendUpdateAsync(
        int port,
        UpdateObserver observer,
        CancellationToken stoppingToken
    )
    {
        using Process client = new()
        {
            StartInfo = new ProcessStartInfo("nsupdate")
            {
                ArgumentList = { "-g", "-v" },
                Environment = { ["LC_ALL"] = "C" },
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            },
        };
        client.Start();
        try
        {
            Task<string> readOutput = client.StandardOutput.ReadToEndAsync(stoppingToken);
            Task<string> readErrors = client.StandardError.ReadToEndAsync(stoppingToken);
            await client.StandardInput.WriteAsync(
                $"server dns.ninlil.test {port}\nzone ninlil.test.\nrealm NINLIL.TEST\nupdate add host.ninlil.test. 30 A 192.0.2.17\nsend\nanswer\n"
            );
            client.StandardInput.Close();
            await client.WaitForExitAsync(stoppingToken);
            string output = await readOutput;
            string errors = await readErrors;
            bool clientReportedOnlyRefused = errors
                .Trim()
                .Equals("update failed: REFUSED", StringComparison.OrdinalIgnoreCase);
            bool responseHasTsig = output.Contains("gss-tsig.", StringComparison.OrdinalIgnoreCase);
            // RFC 3645 §5.2 requires verifying the reply. nsupdate can print REFUSED and
            // a TSIG section after a bad MIC, but it also writes a verification error to stderr.
            if (
                observer.Principal != "tester@NINLIL.TEST"
                || client.ExitCode == 0
                || !clientReportedOnlyRefused
                || !output.Contains("status: REFUSED", StringComparison.OrdinalIgnoreCase)
                || !responseHasTsig
            )
                throw new InvalidOperationException(
                    $"The update client exited with {client.ExitCode}. Verified principal: {observer.Principal ?? "(none)"}. "
                        + $"Client reported only REFUSED: {clientReportedOnlyRefused}. Response contains gss-tsig: {responseHasTsig}."
                );
            Console.WriteLine("Authenticated DNS update verified");
        }
        finally
        {
            if (!client.HasExited)
                client.Kill(entireProcessTree: true);
        }
    }

    /// <summary>Describes the fixture's zone for discovery and records the verified UPDATE identity.</summary>
    private sealed class UpdateObserver : IDnsQueryResolver
    {
        /// <summary>Records the authenticated identity observed by the UPDATE resolver.</summary>
        public string Principal { get; private set; }

        /// <summary>
        ///     Captures the checked identity on UPDATE and builds a response for the probe client.
        /// </summary>
        public ValueTask<DnsQueryResolution> TryResolveAsync(
            DnsQueryContext context,
            CancellationToken stoppingToken = default
        )
        {
            DnsMessage request = context.Request;
            DnsQuestion question = request.Questions[0];
            DnsMessage response = new()
            {
                Id = request.Id,
                Opcode = request.Opcode,
                IsResponse = true,
                IsAuthoritativeAnswer = true,
                Questions = [.. request.Questions],
            };
            if (request.Opcode == DnsOpcodeEnum.Update)
            {
                if (context.TransactionSignature is { IsVerified: true } signature)
                    Principal = signature.Principal;
                response.ResponseCode = DnsResponseCodeEnum.Refused;
            }
            else if (question.Type == DnsResourceRecordTypeEnum.Soa)
            {
                SoaRecordData soa = new(
                    DnsName.Parse("dns.ninlil.test."),
                    DnsName.Parse("admin.ninlil.test."),
                    1,
                    60,
                    30,
                    300,
                    30
                );
                response.Answers.Add(
                    new DnsResourceRecord(
                        DnsName.Parse("ninlil.test."),
                        DnsResourceRecordTypeEnum.Soa,
                        DnsClassEnum.Internet,
                        30,
                        DnsRecordDataCodecRegistry.Encode(DnsResourceRecordTypeEnum.Soa, soa)
                    )
                );
            }
            else
                return ValueTask.FromResult(DnsQueryResolution.NotHandled);
            return ValueTask.FromResult(DnsQueryResolution.Handled(response));
        }
    }
}
