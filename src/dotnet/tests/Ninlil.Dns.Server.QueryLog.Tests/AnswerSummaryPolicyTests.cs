using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Ninlil.Dns.Server.Core.Events;
using Ninlil.Dns.Server.QueryLog.Extension;

// Define our namespace.
namespace Ninlil.Dns.Server.QueryLog.Tests;

/// <summary>
///     Exercises the query log's answer-text policy through its service registration
///     and live configuration reloads without starting a database.
/// </summary>
public sealed class AnswerSummaryPolicyTests
{
    /// <summary>Without a subscriber at startup, a settings reload cannot start collecting answers.</summary>
    [Fact]
    public void Registration_LoggingDisabledAtStartup_DoesNotRequestAnswerSummaries()
    {
        IConfigurationRoot configuration = new ConfigurationBuilder()
            .AddInMemoryCollection()
            .Build();
        configuration["DnsServer:QueryLogging:Enable"] = "false";
        using ServiceProvider provider = new ServiceCollection()
            .AddNinlilDnsServerQueryLog(configuration)
            .BuildServiceProvider();
        configuration["DnsServer:QueryLogging:Enable"] = "true";
        configuration.Reload();
        Assert.Null(provider.GetService<IDnsAnswerSummaryPolicy>());
    }

    /// <summary>A subscriber requests answer text only while it can store names.</summary>
    [Fact]
    public void Enabled_LiveSettingsChange_FollowsLoggingAndNameRedaction()
    {
        IConfigurationRoot configuration = new ConfigurationBuilder()
            .AddInMemoryCollection()
            .Build();
        using ServiceProvider provider = new ServiceCollection()
            .AddNinlilDnsServerQueryLog(configuration)
            .BuildServiceProvider();
        var policy = provider.GetRequiredService<IDnsAnswerSummaryPolicy>();
        Assert.True(policy.Enabled);
        configuration["DnsServer:QueryLogging:PrivacyLevel"] = "DomainRedacted";
        configuration.Reload();
        Assert.False(policy.Enabled);
        configuration["DnsServer:QueryLogging:PrivacyLevel"] = "Full";
        configuration["DnsServer:QueryLogging:Enable"] = "false";
        configuration.Reload();
        Assert.False(policy.Enabled);
        configuration["DnsServer:QueryLogging:Enable"] = "true";
        configuration.Reload();
        Assert.True(policy.Enabled);
    }
}
