using System.Globalization;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Configuration;
using Ninlil.Dns.Data.Abstractions.Exceptions;
using Ninlil.Dns.Server.Authoritative.Options;

// Define our namespace.
namespace Ninlil.Dns.Server.Authoritative.Health;

/// <summary>
///     Reads the operator's startup list of literal endpoints once. Each source supplies a
///     complete list so a higher-priority override cannot inherit destinations or ports.
/// </summary>
internal static class RecordHealthConfiguration
{
    private const string Path = AuthoritativeServerOptions.SectionName + ":HealthChecks";
    private const int MaximumEndpoints = 32;

    /// <summary>Returns the unique endpoints configured by the highest-priority source.</summary>
    /// <exception cref="DatabaseStartupRefusedException">The endpoint list is invalid.</exception>
    internal static IReadOnlyList<IPEndPoint> Read(IConfiguration configuration)
    {
        if (configuration is not IConfigurationRoot root)
        {
            if (configuration.GetSection(Path).Exists())
                throw Invalid("supply the configuration root so Ninlil can read the complete list");
            return [];
        }

        foreach (IConfigurationProvider source in root.Providers.Reverse())
        {
            string[] keys = source
                .GetChildKeys([], Path)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            if (source.TryGet(Path, out string value))
            {
                if (value == string.Empty && keys.Length == 0)
                    return [];
                throw Invalid("specify a list of address and port objects or an empty array");
            }
            if (keys.Length == 0)
                continue;
            if (keys.Length > MaximumEndpoints)
                throw Invalid($"specify at most {MaximumEndpoints} endpoints");

            HashSet<IPAddress> addresses = [];
            List<IPEndPoint> endpoints = new(keys.Length);
            for (int index = 0; index < keys.Length; index++)
            {
                string indexKey = index.ToString(CultureInfo.InvariantCulture);
                if (!keys.Contains(indexKey, StringComparer.Ordinal))
                    throw Invalid("specify a list with consecutive indices starting at zero");

                string path = ConfigurationPath.Combine(Path, indexKey);
                IPEndPoint endpoint = ReadEndpoint(source, path);
                if (!addresses.Add(endpoint.Address))
                    throw Invalid($"entry {indexKey} repeats an address");
                endpoints.Add(endpoint);
            }
            return endpoints;
        }
        return [];
    }

    private static IPEndPoint ReadEndpoint(IConfigurationProvider source, string path)
    {
        string[] fields = source
            .GetChildKeys([], path)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (source.TryGet(path, out _) || fields.Length != 2)
            throw Invalid($"{path} must contain Address and Port");

        string addressKey = ConfigurationPath.Combine(path, "Address");
        if (
            !source.TryGet(addressKey, out string literal)
            || literal is null
            || literal.Contains('%')
            || !IPAddress.TryParse(literal, out IPAddress address)
            || !IsUnicastLiteral(literal, address)
            || source.GetChildKeys([], addressKey).Any()
        )
            throw Invalid($"{addressKey} must be a literal unicast IPv4 or unscoped IPv6 address");

        string portKey = ConfigurationPath.Combine(path, "Port");
        if (
            !source.TryGet(portKey, out string text)
            || !int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int port)
            || port is < 1 or > 65535
            || source.GetChildKeys([], portKey).Any()
        )
            throw Invalid($"{portKey} must be an integer from 1 to 65535");

        return new IPEndPoint(address, port);
    }

    private static bool IsUnicastLiteral(string literal, IPAddress address)
    {
        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            // TryParse also accepts numeric forms such as 127.1 and 0x7f000001.
            byte firstOctet = address.GetAddressBytes()[0];
            return literal == address.ToString() && firstOctet is > 0 and < 224;
        }

        return literal.Contains(':')
            && !literal.StartsWith('[')
            && !address.Equals(IPAddress.IPv6Any)
            && !address.IsIPv4MappedToIPv6
            && !address.IsIPv6Multicast
            && !address.IsIPv6LinkLocal;
    }

    private static DatabaseStartupRefusedException Invalid(string reason) =>
        new($"Invalid {Path}. {reason}.");
}
