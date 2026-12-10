using System;

namespace HotPathAllocation;

/// <summary>
/// Stricter form of <see cref="HotPathAttribute"/>: the member is analyzed like a hot path and,
/// in addition, every call into an unannotated method of the same compilation is followed
/// transitively, even when transitive mode is not enabled in <c>.editorconfig</c>.
/// </summary>
[AttributeUsage(
    AttributeTargets.Method | AttributeTargets.Constructor | AttributeTargets.Property |
    AttributeTargets.Class | AttributeTargets.Struct,
    Inherited = false,
    AllowMultiple = false)]
[System.Diagnostics.Conditional("HOT_PATH_ALLOCATION_ATTRIBUTES")]
public sealed class NoAllocAttribute : Attribute
{
}
