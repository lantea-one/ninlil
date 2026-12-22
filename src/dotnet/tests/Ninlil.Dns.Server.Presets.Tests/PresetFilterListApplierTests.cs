using Ninlil.Dns.Data.Abstractions.Entity;

// Define our namespace.
namespace Ninlil.Dns.Server.Presets.Tests;

/// <summary>
///     This class tests <see cref="PresetFilterListApplier" /> with the in-memory repositories in
///     <c>InMemoryRepositories.cs</c>: default-group creation and reuse, list and assignment
///     creation, and that applying a preset again updates instead of duplicating.
/// </summary>
public class PresetFilterListApplierTests
{
    /// <summary>
    ///     Connects the subscription applier to in-memory lists, groups and assignments for
    ///     persistence assertions.
    /// </summary>
    private sealed class Fixture
    {
        /// <summary>Stores default and other client groups available during assignment.</summary>
        public readonly InMemoryDnsClientGroupRepository ClientGroups = new();

        /// <summary>Stores filter lists created or reused by the applier.</summary>
        public readonly InMemoryDnsFilterListRepository FilterLists = new();

        /// <summary>
        ///     Stores the links between the default group and configured subscription lists.
        /// </summary>
        public readonly InMemoryDnsClientGroupListAssignmentRepository Assignments = new();

        /// <summary>Records save requests made by the applier.</summary>
        public readonly InMemoryUnitOfWork UnitOfWork = new();

        /// <summary>
        ///     Exposes the applier that reads and changes the fixture's three stores.
        /// </summary>
        public readonly PresetFilterListApplier Applier;

        /// <summary>
        ///     Wires the subscription applier to the fixture's shared stores and save counter.
        /// </summary>
        public Fixture() =>
            Applier = new PresetFilterListApplier(
                ClientGroups,
                FilterLists,
                Assignments,
                UnitOfWork
            );
    }

    /// <summary>Makes no storage changes for a definition with no subscription entries.</summary>
    [Fact]
    public async Task ApplyingAPresetWithNoSubscriptionsDoesNothingAtAll()
    {
        Fixture fixture = new();

        await fixture.Applier.ApplyAsync(DnsServerPresetCatalog.Baseline);

        Assert.Empty(fixture.ClientGroups.Items);
        Assert.Empty(fixture.FilterLists.Items);
        Assert.Equal(0, fixture.UnitOfWork.SaveChangesCallCount);
    }

    /// <summary>
    ///     Creates a default group, its Protective list and their link in one save.
    /// </summary>
    [Fact]
    public async Task ApplyingProtectiveCreatesADefaultGroupOneListAndOneAssignment()
    {
        Fixture fixture = new();

        await fixture.Applier.ApplyAsync(DnsServerPresetCatalog.Protective);

        DnsClientGroupEntity defaultGroup = Assert.Single(fixture.ClientGroups.Items);
        Assert.True(defaultGroup.IsDefault);

        DnsFilterListEntity list = Assert.Single(fixture.FilterLists.Items);
        Assert.Equal("Ninlil Preset: Protective Threat Feed", list.Name);

        DnsClientGroupListAssignmentEntity assignment = Assert.Single(fixture.Assignments.Items);
        Assert.Equal(defaultGroup.Id, assignment.ClientGroupId);
        Assert.Equal(list.Id, assignment.ListId);

        Assert.Equal(1, fixture.UnitOfWork.SaveChangesCallCount);
    }

    /// <summary>Assigns both Family lists to the same default group.</summary>
    [Fact]
    public async Task ApplyingFamilyCreatesBothListsAssignedToTheSameDefaultGroup()
    {
        Fixture fixture = new();

        await fixture.Applier.ApplyAsync(DnsServerPresetCatalog.Family);

        Assert.Single(fixture.ClientGroups.Items);
        Assert.Equal(2, fixture.FilterLists.Items.Count);
        Assert.Equal(2, fixture.Assignments.Items.Count);
        Assert.All(
            fixture.Assignments.Items,
            assignment => Assert.Equal(fixture.ClientGroups.Items[0].Id, assignment.ClientGroupId)
        );
    }

    /// <summary>
    ///     Reuses existing group, list and assignment rows when a preset is applied twice.
    /// </summary>
    [Fact]
    public async Task ApplyingTheSamePresetTwiceDoesNotDuplicateAnything()
    {
        Fixture fixture = new();

        await fixture.Applier.ApplyAsync(DnsServerPresetCatalog.Protective);
        await fixture.Applier.ApplyAsync(DnsServerPresetCatalog.Protective);

        Assert.Single(fixture.ClientGroups.Items);
        Assert.Single(fixture.FilterLists.Items);
        Assert.Single(fixture.Assignments.Items);
    }

    /// <summary>Attaches the subscription to the existing default group's identifier.</summary>
    [Fact]
    public async Task ApplyingProtectiveReusesAnAlreadyExistingDefaultGroup()
    {
        Fixture fixture = new();
        DnsClientGroupEntity existingDefault = new()
        {
            Id = Guid.NewGuid(),
            Name = "Already Here",
            IsDefault = true,
        };
        fixture.ClientGroups.Items.Add(existingDefault);

        await fixture.Applier.ApplyAsync(DnsServerPresetCatalog.Protective);

        Assert.Single(fixture.ClientGroups.Items);

        DnsClientGroupListAssignmentEntity assignment = Assert.Single(fixture.Assignments.Items);
        Assert.Equal(existingDefault.Id, assignment.ClientGroupId);
    }

    /// <summary>
    ///     Restores the preset subscription URL on the same list row after a local change.
    /// </summary>
    [Fact]
    public async Task ReapplyingProtectiveAfterItsSubscriptionUrlWouldChangeUpdatesInPlace()
    {
        Fixture fixture = new();
        await fixture.Applier.ApplyAsync(DnsServerPresetCatalog.Protective);

        DnsFilterListEntity original = fixture.FilterLists.Items[0];
        original.SubscriptionUrl = "https://stale.example/old-list.txt";

        await fixture.Applier.ApplyAsync(DnsServerPresetCatalog.Protective);

        DnsFilterListEntity updated = Assert.Single(fixture.FilterLists.Items);
        Assert.Equal(
            DnsServerPresetCatalog.Protective.FilterListSubscriptions[0].SubscriptionUrl,
            updated.SubscriptionUrl
        );
    }
}
