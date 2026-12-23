using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Microsoft.Data.Sqlite;

// Define our namespace.
namespace Ninlil.Web.Tests;

/// <summary>
///     Exercises the exit codes and operator diagnostics for startup failures in a child
///     process running the built <c>Ninlil.Web.dll</c>. The child uses separate storage and
///     settings so it can fail startup without interrupting the shared Web test host.
/// </summary>
[Collection(WebTestCollection.Name)]
public sealed class StartupRefusalProcessTests : IDisposable
{
    private const string ConnectionSecret = "startup-fixture-secret";

    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        $"ninlil-startup-refusal-{Guid.NewGuid():N}"
    );

    /// <summary>
    ///     This constructor creates the temporary directory the child process works in.
    /// </summary>
    public StartupRefusalProcessTests() => Directory.CreateDirectory(_directory);

    /// <summary>
    ///     This method deletes the temporary directory.
    /// </summary>
    public void Dispose()
    {
        TemporaryFiles.DeleteDirectory(_directory);
    }

    /// <summary>A relative state location could select a different identity after a service restart.</summary>
    [Fact]
    public async Task Startup_WithARelativeDataDirectory_RefusesBeforeTouchingStorage()
    {
        string databasePath = Path.Combine(_directory, "unused.sqlite3");
        (int exitCode, string text) = await RunUntilExitAsync(
            databasePath,
            new Dictionary<string, string> { ["NINLIL_DATA_DIRECTORY"] = "relative-data" }
        );
        Assert.Equal(78, exitCode);
        Assert.Contains("NINLIL_DATA_DIRECTORY", text);
        Assert.False(File.Exists(databasePath));
    }

    /// <summary>
    ///     A SQLite database whose history holds a migration from a newer version stops the
    ///     process with exit code 78 and a message naming the unknown migration.
    /// </summary>
    [Fact]
    public async Task Startup_WithAMigrationFromANewerVersion_ExitsWith78AndPrintsTheReason()
    {
        string databasePath = CreateDatabaseFromNewerVersion();

        (int exitCode, string text) = await RunUntilExitAsync(
            databasePath,
            new Dictionary<string, string>()
        );
        Assert.True(exitCode == 78, $"Exit code {exitCode}. Output: {text}");
        Assert.Contains("20991231000000_FromTheFuture", text);
        Assert.Contains("upgraded by a newer Ninlil version", text);
    }

    /// <summary>
    ///     A read replica connection string on SQLite (which has no replica) stops the process
    ///     with exit code 78 before the database is touched, and the message names the setting
    ///     without printing the connection string.
    /// </summary>
    [Fact]
    public async Task Startup_WithAReplicaConnectionStringOnSqlite_ExitsWith78WithoutTheSecret()
    {
        (int exitCode, string text) = await RunUntilExitAsync(
            Path.Combine(_directory, "unused.sqlite3"),
            new Dictionary<string, string>
            {
                ["NINLIL_STORAGE_READ_REPLICA_CONNECTION_STRING"] =
                    "Host=replica;Password=hunter2-secret",
            }
        );

        Assert.True(exitCode == 78, $"Exit code {exitCode}. Output: {text}");
        Assert.Contains("Storage:ReadReplica:ConnectionString", text);
        Assert.DoesNotContain("hunter2", text);
    }

    /// <summary>
    ///     A key ring certificate file that does not exist stops the process with exit code 78
    ///     and a message that names the setting, instead of starting with unencrypted keys.
    /// </summary>
    [Fact]
    public async Task Startup_WithAMissingKeyRingCertificate_ExitsWith78NamingTheSetting()
    {
        (int exitCode, string text) = await RunUntilExitAsync(
            Path.Combine(_directory, "unused.sqlite3"),
            new Dictionary<string, string>
            {
                ["NINLIL_DATA_PROTECTION_CERTIFICATE_PATH"] = Path.Combine(
                    _directory,
                    "missing.pfx"
                ),
            }
        );

        Assert.True(exitCode == 78, $"Exit code {exitCode}. Output: {text}");
        Assert.Contains("DataProtection:CertificatePath", text);
    }

    /// <summary>
    ///     A key ring certificate with the wrong password stops the process with exit code 78,
    ///     names both settings and prints neither password.
    /// </summary>
    [Fact]
    public async Task Startup_WithAWrongKeyRingCertificatePassword_ExitsWith78WithoutThePassword()
    {
        string pfx = Path.Combine(_directory, "ring.pfx");
        Fakes.KeyRingTestCertificates.WriteRsaPfx(pfx, "correct-horse");

        (int exitCode, string text) = await RunUntilExitAsync(
            Path.Combine(_directory, "unused.sqlite3"),
            new Dictionary<string, string>
            {
                ["NINLIL_DATA_PROTECTION_CERTIFICATE_PATH"] = pfx,
                ["NINLIL_DATA_PROTECTION_CERTIFICATE_PASSWORD"] = "battery-staple",
            }
        );

        Assert.True(exitCode == 78, $"Exit code {exitCode}. Output: {text}");
        Assert.Contains("DataProtection:CertificatePassword", text);
        Assert.DoesNotContain("battery-staple", text);
        Assert.DoesNotContain("correct-horse", text);
    }

    /// <summary>
    ///     A configured web PFX that cannot be loaded refuses startup before the web host binds.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Startup_WithAnUnloadableWebCertificate_ExitsWith78WithoutThePassword(
        bool hasCertificate
    )
    {
        string pfx = Path.Combine(_directory, "web.pfx");
        if (hasCertificate)
            Fakes.KeyRingTestCertificates.WriteRsaPfx(pfx, "correct-horse");

        (int exitCode, string text) = await RunUntilExitAsync(
            Path.Combine(_directory, "unused.sqlite3"),
            new Dictionary<string, string>
            {
                ["NINLIL_DNS_SERVER_WEB_CERTIFICATE_PFX_PATH"] = pfx,
                ["NINLIL_DNS_SERVER_WEB_CERTIFICATE_PFX_PASSWORD"] = "battery-staple",
            }
        );

        Assert.True(exitCode == 78, $"Exit code {exitCode}. Output: {text}");
        Assert.Contains("Startup refused:", text);
        Assert.Contains("NINLIL_DNS_SERVER_WEB_CERTIFICATE_PFX_PATH", text);
        Assert.Contains("NINLIL_DNS_SERVER_WEB_CERTIFICATE_PFX_PASSWORD", text);
        Assert.Contains(pfx, text);
        Assert.DoesNotContain("battery-staple", text);
        Assert.DoesNotContain("correct-horse", text);
        Assert.DoesNotContain("Unhandled exception", text);
        Assert.DoesNotContain("   at ", text);
    }

    /// <summary>
    ///     A malformed web PFX setting can contain secrets or break the log line.
    /// </summary>
    [Theory]
    [InlineData("https://operator:path-secret-canary@example.invalid/web.pfx")]
    [InlineData("https:operator:path-secret-canary@example.invalid/web.pfx")]
    [InlineData("path-secret-canary")]
    [InlineData("path-secret-canary.pfx")]
    [InlineData("web.pfx\npath-secret-canary")]
    public async Task Startup_WithUnsafeWebCertificatePath_ExitsWith78WithoutLoggingTheValue(
        string configuredPath
    )
    {
        (int exitCode, string text) = await RunUntilExitAsync(
            Path.Combine(_directory, "unused.sqlite3"),
            new Dictionary<string, string>
            {
                ["NINLIL_DNS_SERVER_WEB_CERTIFICATE_PFX_PATH"] = configuredPath,
            }
        );

        Assert.True(exitCode == 78, $"Exit code {exitCode}. Output: {text}");
        Assert.Contains("Startup refused:", text);
        Assert.Contains("NINLIL_DNS_SERVER_WEB_CERTIFICATE_PFX_PATH", text);
        Assert.DoesNotContain("path-secret-canary", text);
        Assert.DoesNotContain("Unhandled exception", text);
        Assert.DoesNotContain("   at ", text);
    }

    /// <summary>
    ///     The certificate loader still accepts a path whose colon is valid on the local
    ///     filesystem. A database refusal proves startup passed certificate loading.
    /// </summary>
    [Fact]
    public async Task Startup_WithAFileSystemSpecificWebCertificatePath_ContinuesToDatabaseCheck()
    {
        bool windows = OperatingSystem.IsWindows();
        string fileName = windows ? "web.pfx" : "tenant:web.pfx";
        string configuredPath = windows ? $"{_directory[0]}:{fileName}" : fileName;
        string path = Path.Combine(_directory, fileName);
        // Startup stops before a TLS handshake. A public-only PFX avoids persisting a test
        // private key in the Windows certificate store.
        Fakes.KeyRingTestCertificates.WritePublicOnlyPfx(path);
        try
        {
            (int exitCode, string text) = await RunUntilExitAsync(
                CreateDatabaseFromNewerVersion(),
                new Dictionary<string, string>
                {
                    ["NINLIL_DNS_SERVER_WEB_CERTIFICATE_PFX_PATH"] = configuredPath,
                }
            );

            Assert.True(exitCode == 78, $"Exit code {exitCode}. Output: {text}");
            Assert.Contains("upgraded by a newer Ninlil version", text);
            Assert.DoesNotContain("web certificate", text);
        }
        finally
        {
            if (OperatingSystem.IsWindows())
                RemovePublicCertificateFromStore(path);
        }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void RemovePublicCertificateFromStore(string path)
    {
        using X509Certificate2 certificate = X509CertificateLoader.LoadPkcs12FromFile(path, null);
        using X509Store store = new(StoreName.My, StoreLocation.CurrentUser);
        try
        {
            store.Open(OpenFlags.ReadWrite);
        }
        catch (Exception exception)
            when (exception is CryptographicException or UnauthorizedAccessException)
        {
            // The loader falls back to an in-memory certificate if the store cannot be opened.
            return;
        }

        foreach (
            X509Certificate2 entry in store.Certificates.Find(
                X509FindType.FindByThumbprint,
                certificate.Thumbprint,
                validOnly: false
            )
        )
        {
            using (entry)
                store.Remove(entry);
        }
    }

    private string CreateDatabaseFromNewerVersion()
    {
        string databasePath = Path.Combine(_directory, "future.sqlite3");
        using (SqliteConnection connection = new($"Data Source={databasePath};Pooling=False"))
        {
            connection.Open();
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText =
                "CREATE TABLE \"__EFMigrationsHistory\" (\"MigrationId\" TEXT NOT NULL "
                + "PRIMARY KEY, \"ProductVersion\" TEXT NOT NULL); "
                + "INSERT INTO \"__EFMigrationsHistory\" VALUES "
                + "('20991231000000_FromTheFuture', '99.0.0');";
            command.ExecuteNonQuery();
        }
        return databasePath;
    }

    /// <summary>
    ///     An unreachable server produces a retryable exit code without disclosing credentials.
    /// </summary>
    [Theory]
    [InlineData("PostgreSql")]
    [InlineData("MySql")]
    [InlineData("SqlServer")]
    [InlineData("MongoDb")]
    public async Task Startup_WithAnUnreachableDatabaseServer_ExitsWith1WithoutTheSecret(
        string engine
    )
    {
        using Socket socket = ReserveClosedPort();
        int port = ((IPEndPoint)socket.LocalEndPoint).Port;

        string connectionString = engine switch
        {
            "PostgreSql" =>
                $"Host=127.0.0.1;Port={port};Database=ninlil;Username=fixture;Password={ConnectionSecret};Timeout=2;Pooling=False",
            "MySql" =>
                $"Server=127.0.0.1;Port={port};Database=ninlil;User ID=fixture;Password={ConnectionSecret};Connection Timeout=2;Pooling=False",
            "SqlServer" =>
                $"Server=tcp:127.0.0.1,{port};Database=ninlil;User ID=fixture;Password={ConnectionSecret};Connect Timeout=2;Connect Retry Count=0;Pooling=False",
            "MongoDb" =>
                $"mongodb://fixture:{ConnectionSecret}@127.0.0.1:{port}/ninlil?serverSelectionTimeoutMS=2000&connectTimeoutMS=1000",
            _ => throw new ArgumentOutOfRangeException(nameof(engine)),
        };

        (int exitCode, string text) = await RunUntilExitAsync(
            Path.Combine(_directory, "unused.sqlite3"),
            new Dictionary<string, string>
            {
                ["NINLIL_STORAGE_ENGINE"] = engine,
                ["NINLIL_STORAGE_CONNECTION_STRING"] = connectionString,
            }
        );

        AssertUnavailable(exitCode, text, engine);
        Assert.DoesNotContain(ConnectionSecret, text);
    }

    /// <summary>
    ///     A PostgreSQL failover string remains retryable when none of its hosts answers.
    /// </summary>
    [Fact]
    public async Task Startup_WithAllPostgreSqlHostsUnreachable_ExitsWith1()
    {
        using Socket first = ReserveClosedPort();
        using Socket second = ReserveClosedPort();
        string hosts = $"{first.LocalEndPoint},{second.LocalEndPoint}";
        string connectionString =
            $"Host={hosts};Database=ninlil;Username=fixture;Password={ConnectionSecret};Timeout=2;Pooling=False";

        (int exitCode, string text) = await RunUntilExitAsync(
            Path.Combine(_directory, "unused.sqlite3"),
            new Dictionary<string, string>
            {
                ["NINLIL_STORAGE_ENGINE"] = "PostgreSql",
                ["NINLIL_STORAGE_CONNECTION_STRING"] = connectionString,
            }
        );

        AssertUnavailable(exitCode, text, "PostgreSql");
        Assert.DoesNotContain(ConnectionSecret, text);
    }

    private static Socket ReserveClosedPort()
    {
        // A bound TCP socket without Listen reserves the OS-assigned port but rejects connects.
        Socket socket = new(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        try
        {
            socket.ExclusiveAddressUse = true;
            socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    /// <summary>
    ///     SQLite reports an inaccessible file with the same retryable startup diagnostic.
    /// </summary>
    [Fact]
    public async Task Startup_WithAnInaccessibleSqliteFile_ExitsWith1()
    {
        (int exitCode, string text) = await RunUntilExitAsync(
            Path.Combine(_directory, "missing-parent", "ninlil.sqlite3"),
            new Dictionary<string, string>()
        );

        AssertUnavailable(exitCode, text, "Sqlite");
    }

    private static void AssertUnavailable(int exitCode, string text, string engine)
    {
        Assert.True(exitCode == 1, $"Exit code {exitCode}. Output: {text}");
        Assert.Contains($"Startup failed: {engine} storage could not be reached", text);
        Assert.Contains("NINLIL_STORAGE_CONNECTION_STRING", text);
        Assert.DoesNotContain("Unhandled exception", text);
        Assert.DoesNotContain("   at ", text);
    }

    /// <summary>
    ///     This method starts the built host as a child process on a SQLite database, waits for it
    ///     to exit and returns the exit code with everything it printed.
    /// </summary>
    /// <param name="databasePath">The SQLite file the child is pointed at.</param>
    /// <param name="extraEnvironment">Further environment variables for the child.</param>
    private async Task<(int ExitCode, string Output)> RunUntilExitAsync(
        string databasePath,
        IReadOnlyDictionary<string, string> extraEnvironment
    )
    {
        string webAssembly = Path.Combine(AppContext.BaseDirectory, "Ninlil.Web.dll");
        Assert.True(File.Exists(webAssembly), "Ninlil.Web.dll is missing from the test output.");

        ProcessStartInfo startInfo = new("dotnet")
        {
            WorkingDirectory = _directory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        startInfo.ArgumentList.Add(webAssembly);
        startInfo.ArgumentList.Add($"--contentRoot={_directory}");
        startInfo.ArgumentList.Add($"--webroot={Path.Combine(_directory, "wwwroot")}");
        // The collection fixture configures its shared host through the environment. Strip
        // those settings so the subprocess starts with only the configuration under test.
        foreach (string name in startInfo.Environment.Keys.ToArray())
            if (name.StartsWith("NINLIL_", StringComparison.OrdinalIgnoreCase))
                startInfo.Environment.Remove(name);

        startInfo.Environment["NINLIL_STORAGE_ENGINE"] = "Sqlite";
        startInfo.Environment["NINLIL_STORAGE_CONNECTION_STRING"] = $"Data Source={databasePath}";
        foreach ((string name, string value) in extraEnvironment)
            startInfo.Environment[name] = value;
        startInfo.Environment["NINLIL_JWT_SIGNING_KEY"] = Convert.ToBase64String(
            RandomNumberGenerator.GetBytes(64)
        );
        startInfo.Environment["NINLIL_CLUSTER_NODE_ID"] = Guid.NewGuid().ToString();
        // Expected failures occur before any listener starts. If a regression starts the web
        // host, the OS assigns its port and the test times out.
        startInfo.Environment["NINLIL_DNS_SERVER_WEB_HTTP_PORT"] = "0";
        startInfo.Environment["NINLIL_DNS_SERVER_WEB_HTTPS_PORT"] = "0";
        startInfo.Environment["NINLIL_DNS_SERVER_PROTOCOL_PLAIN_PORT"] = "0";
        startInfo.Environment["NINLIL_DNS_SERVER_RUNTIME_SETTINGS_CONFIGURATION_FILE_PATH"] =
            Path.Combine(_directory, "runtime.json");
        startInfo.Environment["NINLIL_DNS_SERVER_ADMIN_LOGIN_RATE_LIMIT_ENABLE"] = "false";
        startInfo.Environment["NINLIL_DNS_SERVER_MAC_VENDOR_LOOKUP_ENABLE_AUTOMATIC_REFRESH"] =
            "false";
        startInfo.Environment["NINLIL_DNS_SERVER_MAC_VENDOR_LOOKUP_DATA_FILE_PATH"] = Path.Combine(
            _directory,
            "mac-vendors.snapshot.br"
        );

        using Process process = Process.Start(startInfo);
        StringBuilder output = new();
        void Collect(object sender, DataReceivedEventArgs received)
        {
            lock (output)
                output.AppendLine(received.Data);
        }
        process.OutputDataReceived += Collect;
        process.ErrorDataReceived += Collect;
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(60));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            process.WaitForExit();
            Assert.Fail("The process did not exit within 60 seconds. Output: " + output);
        }

        // Flush the redirected streams before reading them.
        process.WaitForExit();

        string text;
        lock (output)
            text = output.ToString();
        return (process.ExitCode, text);
    }
}
