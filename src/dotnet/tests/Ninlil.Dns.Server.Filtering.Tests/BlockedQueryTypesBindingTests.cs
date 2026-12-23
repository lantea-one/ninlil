using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Server.Filtering.Extension;

// Define our namespace.
namespace Ninlil.Dns.Server.Filtering.Tests;

/// <summary>
///     Binds the filter options from a base JSON file and a higher-priority runtime file.
///     Replacing a list must also remove trailing types supplied by the base file.
/// </summary>
public sealed class BlockedQueryTypesBindingTests
{
    /// <summary>Only a runtime file that omits the list inherits the base selection.</summary>
    [Theory]
    [InlineData("{}", "AAAA,HTTPS")]
    [InlineData("""{"BlockedQueryTypes":["MX"]}""", "MX")]
    [InlineData("""{"BlockedQueryTypes":[]}""", "")]
    [InlineData("""{"BlockedQueryTypes":["AAAA","aaaa","A,MX","28","AXFR","Txt"]}""", "AAAA,TXT")]
    public void BlockedQueryTypes_WithLayeredFiles_UseOnlyTheHighestDefinedList(
        string patch,
        string expected
    )
    {
        using MemoryStream defaults = new(
            Encoding.UTF8.GetBytes(
                """{"DnsServer":{"Filtering":{"Enable":true,"BlockedQueryTypes":["AAAA","HTTPS"]}}}"""
            )
        );
        using MemoryStream runtime = new(
            Encoding.UTF8.GetBytes("{\"DnsServer\":{\"Filtering\":" + patch + "}}")
        );
        using ConfigurationManager configuration = new();
        configuration.AddJsonStream(defaults).AddJsonStream(runtime);
        ServiceCollection services = new();
        services.AddNinlilDnsServerFiltering(configuration);
        using ServiceProvider provider = services.BuildServiceProvider();
        DnsFilterOptions settings = provider
            .GetRequiredService<IOptionsMonitor<DnsFilterOptions>>()
            .CurrentValue;
        Assert.True(settings.Enable);
        Assert.Equal(
            expected
                .Split(',', StringSplitOptions.RemoveEmptyEntries)
                .Select(name => Enum.Parse<DnsResourceRecordTypeEnum>(name, true)),
            settings.BlockedQueryTypes
        );
    }
}
