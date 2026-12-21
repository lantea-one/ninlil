using Ninlil.Dns.Server.Authoritative.ZoneFiles;

// Define our namespace.
namespace Ninlil.Web.Models;

/// <summary>Supplies DNS master-file text for import or a preview of the record changes.</summary>
/// <param name="Text">The master file, up to 4 MiB of UTF-8 text.</param>
/// <param name="Origin">The starting origin. Defaults to the target zone or the first $ORIGIN for a new zone.</param>
/// <param name="Mode">Whether to add missing records or replace the zone's contents.</param>
/// <param name="DryRun">Whether to preview the changes without writing. Defaults to true.</param>
public sealed record ZoneFileImportRequest(
    string Text,
    string Origin = null,
    ZoneFileImportMode Mode = ZoneFileImportMode.Merge,
    bool DryRun = true
);
