// Define our namespace.
namespace Ninlil.Dns.Data.Abstractions.Enum;

/// <summary>Combines measurements from nodes that write to one database.</summary>
public enum MetricAggregateEnum
{
    /// <summary>Adds counters from all selected nodes.</summary>
    Sum,

    /// <summary>Selects the largest gauge value in each bucket.</summary>
    Max,
}
