using System;

namespace HotPathAllocation;

/// <summary>
/// Marks a method, constructor, property, or every member of a type as allocation-sensitive.
/// HotPathAllocationAnalyzer reports hidden heap allocations only inside members carrying this attribute.
/// </summary>
[AttributeUsage(
    AttributeTargets.Method | AttributeTargets.Constructor | AttributeTargets.Property |
    AttributeTargets.Class | AttributeTargets.Struct,
    Inherited = false,
    AllowMultiple = false)]
[System.Diagnostics.Conditional("HOT_PATH_ALLOCATION_ATTRIBUTES")]
public sealed class HotPathAttribute : Attribute
{
}
