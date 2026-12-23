using System.Text;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;

// Define our namespace.
namespace Ninlil.Dns.Server.Forwarding.Caching;

/// <summary>
///     Restores fresh local answers before listeners start and saves them once listeners stop.
///     The host's data protection provider protects query names, subnets, upstream credentials
///     and validation results together. No snapshot operation contacts the shared cache.
/// </summary>
/// <param name="dataDirectory">The host's private data directory.</param>
/// <param name="cache">This node's forwarding cache.</param>
/// <param name="options">The current opt-in and cache entry limit.</param>
/// <param name="protection">The host's persistent key ring.</param>
/// <param name="logger">Reports failures without including cache contents.</param>
public sealed class ForwardedCacheSnapshot(
    string dataDirectory,
    ForwardedResponseCache cache,
    IOptionsMonitor<ForwardingOptions> options,
    IDataProtectionProvider protection,
    ILogger<ForwardedCacheSnapshot> logger
) : IHostedLifecycleService
{
    // Bound startup I/O and the memory needed to authenticate the complete file.
    internal const int MaximumBytes = 16 * 1024 * 1024;
    private readonly string path = Path.Combine(dataDirectory, "forwarded-cache.bin");
    private readonly IDataProtector protector = protection.CreateProtector(
        "Ninlil.ForwardedCache.v1"
    );

    /// <inheritdoc />
    public Task StartingAsync(CancellationToken stoppingToken)
    {
        try
        {
            if (!File.Exists(path))
                return Task.CompletedTask;

            // Consume the checkpoint even if caching was switched off. A crash after an
            // operator flush must not resurrect a snapshot from the preceding clean stop.
            using FileStream file = new(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.None,
                4096,
                FileOptions.DeleteOnClose
            );
            ForwardingOptions current = options.CurrentValue;
            if (!current.EnableCache || !current.PersistCache)
                return Task.CompletedTask;
            if (file.Length is <= 0 or > MaximumBytes)
                throw new InvalidDataException();

            byte[] protectedBytes = new byte[(int)file.Length];
            file.ReadExactly(protectedBytes);
            using MemoryStream stream = new(protector.Unprotect(protectedBytes), writable: false);
            using BinaryReader reader = new(stream, Encoding.UTF8);
            int remaining = current.MaxCacheEntries;
            while (stream.Position < stream.Length && remaining > 0)
            {
                stoppingToken.ThrowIfCancellationRequested();
                ForwardedResponseCacheKey key = ReadKey(reader);
                int length = reader.ReadInt32();
                if (
                    length is <= 0 or > SharedForwardedAnswer.MaximumLength
                    || length > stream.Length - stream.Position
                )
                    throw new InvalidDataException();
                byte[] bytes = reader.ReadBytes(length);
                ForwardedResponseCacheEntry entry = SharedForwardedAnswer.Decode(
                    bytes,
                    key,
                    cache.UtcNow
                );
                if (entry is null)
                    continue;
                cache.Restore(key, entry);
                remaining--;
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning(
                "Cannot restore forwarded answers ({Reason}). Continuing startup.",
                exception.GetType().Name
            );
        }
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StoppedAsync(CancellationToken stoppingToken)
    {
        string temporary = path + "." + Guid.NewGuid().ToString("N");
        try
        {
            ForwardingOptions current = options.CurrentValue;
            if (!current.EnableCache || !current.PersistCache || current.MaxCacheEntries <= 0)
                return Task.CompletedTask;

            using MemoryStream stream = new();
            using BinaryWriter writer = new(stream, Encoding.UTF8, leaveOpen: true);
            foreach (var (key, entry) in cache.FreshEntries().Take(current.MaxCacheEntries))
            {
                stoppingToken.ThrowIfCancellationRequested();
                byte[] value = entry.Encode();
                if (value is null)
                    continue;
                long start = stream.Position;
                WriteKey(writer, key);
                writer.Write(value.Length);
                writer.Write(value);
                // Leave room for the data protection envelope.
                if (stream.Length > MaximumBytes - 4096)
                {
                    stream.SetLength(start);
                    break;
                }
            }
            if (stream.Length == 0)
                return Task.CompletedTask;

            byte[] bytes = protector.Protect(stream.ToArray());
            if (bytes.Length > MaximumBytes)
                throw new InvalidDataException();
            FileStreamOptions settings = new()
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None,
            };
            if (!OperatingSystem.IsWindows())
                settings.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using (FileStream file = new(temporary, settings))
            {
                file.Write(bytes);
                file.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite: true);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning(
                "Cannot save forwarded answers ({Reason}). Continuing shutdown.",
                exception.GetType().Name
            );
            try
            {
                File.Delete(temporary);
            }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning("Cannot remove the incomplete forwarding cache snapshot.");
            }
        }
        return Task.CompletedTask;
    }

    private static void WriteKey(BinaryWriter writer, ForwardedResponseCacheKey key)
    {
        writer.Write(key.Name.ToString());
        writer.Write((ushort)key.Type);
        writer.Write((ushort)key.Class);
        writer.Write(key.DnssecOk);
        writer.Write(key.CheckingDisabled);
        writer.Write(key.RecursionDesired);
        writer.Write(key.HasEdns);
        writer.Write(key.Validated);
        writer.Write(key.UpstreamSet);
        writer.Write(key.ClientSubnet is not null);
        if (key.ClientSubnet is not null)
            writer.Write(key.ClientSubnet);
        writer.Write(key.ValidationPolicy is not null);
        if (key.ValidationPolicy is not null)
            writer.Write(key.ValidationPolicy);
    }

    private static ForwardedResponseCacheKey ReadKey(BinaryReader reader) =>
        new ForwardedResponseCacheKey(
            DnsName.Parse(reader.ReadString()),
            (DnsResourceRecordTypeEnum)reader.ReadUInt16(),
            (DnsClassEnum)reader.ReadUInt16(),
            reader.ReadBoolean(),
            reader.ReadBoolean(),
            reader.ReadBoolean(),
            reader.ReadBoolean(),
            reader.ReadBoolean(),
            reader.ReadString(),
            reader.ReadBoolean() ? reader.ReadString() : null
        )
        {
            ValidationPolicy = reader.ReadBoolean() ? reader.ReadString() : null,
        };

    /// <inheritdoc />
    public Task StartAsync(CancellationToken stoppingToken) => Task.CompletedTask;

    /// <inheritdoc />
    public Task StartedAsync(CancellationToken stoppingToken) => Task.CompletedTask;

    /// <inheritdoc />
    public Task StoppingAsync(CancellationToken stoppingToken) => Task.CompletedTask;

    /// <inheritdoc />
    public Task StopAsync(CancellationToken stoppingToken) => Task.CompletedTask;
}
