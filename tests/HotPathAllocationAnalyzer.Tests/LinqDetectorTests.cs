using static HotPathAllocationAnalyzer.Tests.AnalyzerVerifier;

namespace HotPathAllocationAnalyzer.Tests;

public class LinqDetectorTests
{
    [Fact]
    public async Task Linq_Chain_ReportsEachCallAtItsMemberName()
    {
        const string source = """
            using System.Linq;
            using HotPathAllocation;

            public class Subject
            {
                [HotPath]
                public int[] Run(int[] a) => a.Where(x => x > 0).Select(x => x * 2).ToArray();
            }
            """;

        Assert.Equal(["Where", "Select", "ToArray"], await Hpa004SpanTextsAsync(source));
    }

    [Fact]
    public async Task Linq_StaticCall_ReportsAtMethodName()
    {
        const string source = """
            using System.Collections.Generic;
            using System.Linq;
            using HotPathAllocation;

            public class Subject
            {
                [HotPath]
                public IEnumerable<int> Run() => Enumerable.Range(0, 3);
            }
            """;

        Assert.Equal(["Range"], await Hpa004SpanTextsAsync(source));
    }

    [Fact]
    public async Task Linq_UsingStatic_ReportsAtIdentifier()
    {
        const string source = """
            using System.Collections.Generic;
            using static System.Linq.Enumerable;
            using HotPathAllocation;

            public class Subject
            {
                [HotPath]
                public IEnumerable<int> Run() => Range(0, 3);
            }
            """;

        Assert.Equal(["Range"], await Hpa004SpanTextsAsync(source));
    }

    [Fact]
    public async Task Linq_UserDefinedEnumerableClass_IsClean()
    {
        const string source = """
            using HotPathAllocation;

            namespace Mine
            {
                public static class Enumerable
                {
                    public static int Sum(int[] a) => 0;
                }
            }

            public class Subject
            {
                [HotPath]
                public int Run(int[] a) => Mine.Enumerable.Sum(a);
            }
            """;

        var diagnostics = await AnalyzeAsync(source);

        Assert.DoesNotContain(diagnostics, d => d.Id == "HPA004");
    }

    [Fact]
    public async Task Linq_QuerySyntax_StillReported()
    {
        const string source = """
            using System.Collections.Generic;
            using System.Linq;
            using HotPathAllocation;

            public class Subject
            {
                [HotPath]
                public IEnumerable<int> Run(int[] a) => from x in a select x * 2;
            }
            """;

        var spans = await Hpa004SpanTextsAsync(source);

        Assert.Single(spans);
    }

    private static async Task<string[]> Hpa004SpanTextsAsync(string source)
    {
        var diagnostics = await AnalyzeAsync(source);
        return diagnostics
            .Where(d => d.Id == "HPA004")
            .OrderBy(d => d.Location.SourceSpan.Start)
            .Select(d => source.Substring(d.Location.SourceSpan.Start, d.Location.SourceSpan.Length))
            .ToArray();
    }
}
