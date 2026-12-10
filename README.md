# hot-path-allocation-analyzer

A Roslyn analyzer that flags hidden heap allocations - closures, boxing, params arrays, LINQ, string
interpolation, boxed enumerators and async state machines - **only inside methods you mark `[HotPath]`**.

It is meant for code where a single GC pause is a bug: audio callbacks, game loops, packet handlers and
other low-latency services. The rest of your codebase stays untouched and warning-free.

## Why

General-purpose allocation analyzers report every allocation everywhere, so they get switched off within a day.
Most code does not care; the 2% that runs a thousand times per second does. This analyzer is silent until you
opt a member in, and then it is strict about it.

## Features

| Rule   | Allocation                                                                 | Code fix                      |
|--------|----------------------------------------------------------------------------|-------------------------------|
| HPA001 | Lambda capturing locals / `this`; delegate from method group               | static lambda (method groups) |
| HPA002 | Boxing: value type to `object` / interface / `Enum`; object members on structs | generic constraint instead of interface |
| HPA003 | Implicit `params T[]` array                                                | span-based overload           |
| HPA004 | `System.Linq.Enumerable` calls (method and query syntax)                   |                               |
| HPA005 | String interpolation to `string`, non-constant concatenation               |                               |
| HPA006 | `foreach` whose `GetEnumerator` returns a reference type (boxed enumerator)|                               |
| HPA007 | `async` methods, local functions and lambdas (state machine / task)        |                               |
| HPA008 | Call to an unannotated method that allocates (transitive mode), with the call chain |                      |

Every message names the allocation kind and a short hint on how to remove it. Things that look like allocations
but are not - static lambdas, `params ReadOnlySpan<T>`, interpolation into `Span<char>.TryWrite`, `foreach` over
arrays, spans and `List<T>`, constant strings - are not reported.

## Installation

The analyzer is not published to NuGet yet. Reference the projects directly:

```xml
<ItemGroup>
  <ProjectReference Include="path/to/src/HotPathAllocationAnalyzer.Attributes/HotPathAllocationAnalyzer.Attributes.csproj" />
  <ProjectReference Include="path/to/src/HotPathAllocationAnalyzer/HotPathAllocationAnalyzer.csproj"
                    OutputItemType="Analyzer" ReferenceOutputAssembly="false" />
</ItemGroup>
```

`HotPathAllocation.Attributes` targets `netstandard2.0`. The analyzer matches the attributes by name
(`HotPathAttribute`, `NoAllocAttribute`), so you can also declare your own copies in any namespace.

## Quick start

```csharp
using HotPathAllocation;

public sealed class VolumeProvider(ISampleProvider source) : ISampleProvider
{
    public float Volume { get; set; } = 1f;

    [HotPath]
    public int Read(float[] buffer, int offset, int count)
    {
        var read = source.Read(buffer, offset, count);
        var loud = buffer.Count(s => s > Volume);   // HPA004 (LINQ) + HPA001 (captures 'this')
        Log($"{loud} loud samples");                 // HPA005 (interpolation)
        return read;
    }
}
```

`[HotPath]` can be placed on methods, constructors, properties, classes and structs (all members).
`[NoAlloc]` is the strict form: it always follows calls transitively.

### Configuration (`.editorconfig`)

```ini
[*.cs]
# Severity per rule
dotnet_diagnostic.HPA004.severity = error
dotnet_diagnostic.HPA007.severity = suggestion

# Follow calls into unannotated methods of the same compilation (HPA008)
hot_path_allocation.transitive = true
hot_path_allocation.max_depth = 4
```

Transitive mode reports, at the call site in the hot path, the first allocation reachable through the call graph:

```
HPA008: Hot path calls 'Engine.Step' which allocates (LINQ) via Engine.Tick -> Engine.Step -> Engine.Helper
```

Methods that carry `[HotPath]` themselves are not followed - they are analyzed on their own.

## Repository layout

- `src/HotPathAllocationAnalyzer.Attributes` - `[HotPath]`, `[NoAlloc]` (netstandard2.0)
- `src/HotPathAllocationAnalyzer` - `AllocationAnalyzer`, detectors under `Detectors/`, transitive walker
- `src/HotPathAllocationAnalyzer.CodeFixes` - static lambda, span overload and generic constraint fixes
- `samples/AudioLoopSample` - NAudio-style `ISampleProvider.Read` loop: a clean effect chain and a naive provider that triggers the rules
- `benchmarks/HotPathAllocationAnalyzer.Benchmarks` - BenchmarkDotNet sanity check that flagged patterns allocate and the fixes do not (manual: `dotnet run -c Release --project benchmarks/HotPathAllocationAnalyzer.Benchmarks`)
- `tests/HotPathAllocationAnalyzer.Tests` - in-memory Roslyn tests for every rule, the code fixes and `.editorconfig` handling

```bash
dotnet build
dotnet test
dotnet run --project samples/AudioLoopSample
```

## Scope

Out of scope: runtime allocation profiling, predicting JIT escape analysis / stack allocation, and inspecting IL of
referenced assemblies (transitive mode stays within the current compilation).

## Roadmap

- v0.1 - rules HPA001-HPA008, transitive mode, three code fixes, audio sample
- v0.2 - NuGet packaging (analyzer + attributes in one package), `foreach` over interface-constrained generics,
  implicit `ToString()` and `Enum.HasFlag` / `GetHashCode` heuristics, configurable allow-lists of known
  non-allocating APIs, more code fixes (cached delegates, `for` loop instead of LINQ)
- v0.3 - `[HotPath]` propagation across assemblies via generated metadata, SARIF baseline support

## License

MIT - see [LICENSE](LICENSE).
