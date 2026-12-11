using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using static HotPathAllocationAnalyzer.Tests.AnalyzerVerifier;

namespace HotPathAllocationAnalyzer.Tests;

public class OptionResolutionTests
{
    private const string Chain = """
        using System.Linq;
        using HotPathAllocation;

        public class Engine
        {
            [HotPath]
            public int Tick(int[] data) => Step(data);

            private int Step(int[] data) => Helper(data) + 1;

            private static int Helper(int[] data) => data.Sum();
        }
        """;

    private const string TransitiveOn = """
        root = true

        [*.cs]
        hot_path_allocation.transitive = true
        """;

    [Theory]
    [InlineData("true")]
    [InlineData("TRUE")]
    [InlineData("True")]
    public async Task Transitive_ValueIsCaseInsensitive(string value)
    {
        var config = $"""
            root = true

            [*.cs]
            hot_path_allocation.transitive = {value}
            """;

        Assert.Equal(["HPA008"], await IdsAsync(Chain, config));
    }

    [Theory]
    [InlineData("yes")]
    [InlineData("1")]
    [InlineData("on")]
    [InlineData("")]
    public async Task Transitive_NonBooleanValues_AreOff(string value)
    {
        var config = $"""
            root = true

            [*.cs]
            hot_path_allocation.transitive = {value}
            """;

        Assert.Empty(await IdsAsync(Chain, config));
    }

    [Fact]
    public async Task Transitive_False_IsOff()
    {
        var config = """
            root = true

            [*.cs]
            hot_path_allocation.transitive = false
            """;

        Assert.Empty(await IdsAsync(Chain, config));
    }

    [Fact]
    public async Task Transitive_GlobalConfig_EnablesIt()
    {
        var document = WithGlobalConfig(CreateDocument(Chain), """
            is_global = true
            hot_path_allocation.transitive = true
            """);

        Assert.Equal(["HPA008"], (await GetDiagnosticsAsync(document)).Select(d => d.Id).ToArray());
    }

    [Fact]
    public async Task Transitive_EditorConfigOverridesGlobalConfig()
    {
        var document = WithGlobalConfig(CreateDocument(Chain, """
            root = true

            [*.cs]
            hot_path_allocation.transitive = false
            """), """
            is_global = true
            hot_path_allocation.transitive = true
            """);

        Assert.Empty(await GetDiagnosticsAsync(document));
    }

    [Fact]
    public async Task Transitive_SectionForOtherFile_DoesNotApply()
    {
        var config = """
            root = true

            [Other.cs]
            hot_path_allocation.transitive = true
            """;
        var document = CreateDocument(Chain, config, additionalSources: [("Other.cs", "public class Other { }")]);

        Assert.Empty(await GetDiagnosticsAsync(document));
    }

    [Fact]
    public async Task MaxDepth_Two_ReachesSecondLevel()
    {
        var config = TransitiveOn + "\nhot_path_allocation.max_depth = 2\n";

        var diagnostic = Assert.Single(await AnalyzeAsync(Chain, config));

        Assert.Equal("HPA008", diagnostic.Id);
        Assert.Contains("Engine.Step -> Engine.Helper", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task MaxDepth_GlobalConfig_IsHonoured()
    {
        var document = WithGlobalConfig(CreateDocument(Chain, TransitiveOn), """
            is_global = true
            hot_path_allocation.max_depth = 1
            """);

        Assert.Empty(await GetDiagnosticsAsync(document));
    }

    [Fact]
    public async Task Transitive_SeverityNoneForHpa008_SuppressesReport()
    {
        var config = TransitiveOn + "\ndotnet_diagnostic.HPA008.severity = none\n";

        Assert.Empty(await IdsAsync(Chain, config));
    }

    [Fact]
    public async Task NoAlloc_IgnoresTransitiveFalse()
    {
        var config = """
            root = true

            [*.cs]
            hot_path_allocation.transitive = false
            """;

        Assert.Equal(["HPA008"], await IdsAsync(Chain.Replace("[HotPath]", "[NoAlloc]", StringComparison.Ordinal), config));
    }

    /// <summary>
    /// Adds a <c>.globalconfig</c> document at <c>/src/.globalconfig</c> to the solution of <paramref name="document"/>
    /// and returns the refreshed document, because adding a document changes the solution snapshot.
    /// </summary>
    private static Document WithGlobalConfig(Document document, string globalConfig)
    {
        var solution = document.Project.Solution.AddAnalyzerConfigDocument(
            DocumentId.CreateNewId(document.Project.Id), ".globalconfig", SourceText.From(globalConfig), filePath: "/src/.globalconfig");

        return solution.GetDocument(document.Id)!;
    }
}
