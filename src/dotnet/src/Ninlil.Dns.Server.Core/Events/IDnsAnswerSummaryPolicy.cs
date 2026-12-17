// Define our namespace.
namespace Ninlil.Dns.Server.Core.Events;

/// <summary>
///     Lets an active query log request answer text at publication time without the core
///     pipeline depending on the storage subscriber. Without a policy no text is built.
/// </summary>
public interface IDnsAnswerSummaryPolicy
{
    /// <summary>Whether the current logging settings allow the answer text to be recorded.</summary>
    bool Enabled { get; }
}
