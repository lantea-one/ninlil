using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using DotNet.Testcontainers.Images;

// Define our namespace.
namespace Ninlil.Dns.Data.EngineHosts;

/// <summary>
///     Runs a private MIT KDC and a .NET client and acceptor in one network namespace.
///     The container creates all principals at startup and never exports the ticket cache or keytab.
/// </summary>
public sealed class KerberosKdcHost : IAsyncDisposable
{
    private readonly IFutureDockerImage image = new ImageFromDockerfileBuilder()
        .WithDockerfileDirectory(Path.Combine(AppContext.BaseDirectory, "Kerberos"))
        .WithDockerfile("Dockerfile")
        .Build();

    private IContainer container;

    /// <summary>
    ///     Builds the pinned test image, copies in the probe files and waits for the test user to
    ///     obtain a ticket. Loopback is enough for both sides of the exchange.
    /// </summary>
    public async Task StartAsync(
        IEnumerable<FileInfo> files,
        CancellationToken stoppingToken = default
    )
    {
        await image.CreateAsync(stoppingToken);
        ContainerBuilder builder = new ContainerBuilder(image)
            .WithNetwork("none")
            .WithWaitStrategy(
                Wait.ForUnixContainer().UntilMessageIsLogged("Kerberos client ready")
            );
        foreach (FileInfo file in files)
            builder = builder.WithResourceMapping(file, "/probe/");

        container = builder.Build();
        await container.StartAsync(stoppingToken);
    }

    /// <summary>
    ///     Starts the probe in a fresh process so the native Kerberos library sees the container's
    ///     environment before its first call.
    /// </summary>
    public Task<ExecResult> RunAsync(
        string assemblyName,
        CancellationToken stoppingToken = default
    ) =>
        container.ExecAsync(
            ["/usr/share/dotnet/dotnet", "/probe/" + assemblyName, "--kerberos-probe"],
            stoppingToken
        );

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        try
        {
            if (container is not null)
                await container.DisposeAsync();
        }
        finally
        {
            await image.DisposeAsync();
        }
    }
}
