// Define our namespace.
namespace Ninlil.Dns.Data.Abstractions.Repository;

/// <summary>Reports the total for a named counter over a time range.</summary>
/// <param name="Name">The series name.</param>
/// <param name="Value">The sum of the counter values.</param>
public sealed record MetricTotal(string Name, double Value);
