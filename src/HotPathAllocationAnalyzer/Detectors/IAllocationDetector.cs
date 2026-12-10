using System.Collections.Generic;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;

namespace HotPathAllocationAnalyzer.Detectors;

/// <summary>A single allocation found by a detector.</summary>
internal sealed class AllocationFinding
{
    public AllocationFinding(
        DiagnosticDescriptor descriptor,
        Location location,
        string kind,
        object?[] arguments,
        ImmutableDictionary<string, string?>? properties = null)
    {
        Descriptor = descriptor;
        Location = location;
        Kind = kind;
        Arguments = arguments;
        Properties = properties;
    }

    /// <summary>Rule that describes the allocation kind.</summary>
    public DiagnosticDescriptor Descriptor { get; }

    /// <summary>Where the allocation happens.</summary>
    public Location Location { get; }

    /// <summary>Short allocation kind used in transitive call chain messages.</summary>
    public string Kind { get; }

    /// <summary>Message arguments for <see cref="Descriptor"/>.</summary>
    public object?[] Arguments { get; }

    /// <summary>Extra data for code fixes.</summary>
    public ImmutableDictionary<string, string?>? Properties { get; }

    public Diagnostic ToDiagnostic() => Diagnostic.Create(Descriptor, Location, Properties, Arguments);
}

/// <summary>Analyzer options that change which operations are reported as allocations.</summary>
internal readonly struct DetectionOptions
{
    public DetectionOptions(bool enumHasFlagAllocates)
    {
        EnumHasFlagAllocates = enumHasFlagAllocates;
    }

    /// <summary>True when <c>Enum.HasFlag</c> is reported; false (default) treats it as non-allocating.</summary>
    public bool EnumHasFlagAllocates { get; }
}

/// <summary>
/// Inspects one operation and yields the hidden heap allocations it causes. Detectors are stateless and are
/// reused both for direct [HotPath] analysis and for the transitive call walker.
/// </summary>
internal interface IAllocationDetector
{
    /// <summary>Operation kinds this detector wants to see.</summary>
    ImmutableArray<OperationKind> Kinds { get; }

    /// <summary>Returns the allocations caused by <paramref name="operation"/>.</summary>
    IEnumerable<AllocationFinding> Detect(IOperation operation, DetectionOptions options);
}
