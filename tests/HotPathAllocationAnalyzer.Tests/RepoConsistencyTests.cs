using System.Reflection;
using System.Text.RegularExpressions;

namespace HotPathAllocationAnalyzer.Tests;

/// <summary>
/// Keeps Descriptors, README.md, the sample's WarningsNotAsErrors and HotPathContext option keys in step
/// when a rule or option is added.
/// </summary>
public class RepoConsistencyTests
{
    private const string SolutionFile = "hot-path-allocation-analyzer.slnx";

    // Fix kinds that some detector attaches and some code fix consumes. Adding a Fix* constant to Descriptors
    // requires adding it here, and the provider that applies it.
    private static readonly string[] s_consumedFixKeys =
    [
        nameof(Descriptors.FixStaticLambda),
        nameof(Descriptors.FixSpanOverload),
        nameof(Descriptors.FixGenericConstraint),
    ];

    [Fact]
    public void EveryDescriptorIsListedInReadmeTable()
    {
        var readme = ReadRepoFile("README.md");

        var missing = Descriptors.All.Select(d => d.Id).Where(id => !readme.Contains($"| {id}")).ToList();

        Assert.True(missing.Count == 0,
            $"README.md rule table has no row for: {string.Join(", ", missing)}. Add a '| HPAxxx |' row.");
    }

    [Fact]
    public void EveryReadmeRuleRowHasADescriptor()
    {
        var readme = ReadRepoFile("README.md");
        var descriptorIds = Descriptors.All.Select(d => d.Id).ToHashSet(StringComparer.Ordinal);

        var rowIds = Regex.Matches(readme, @"^\| (HPA\d{3}) ", RegexOptions.Multiline)
            .Select(m => m.Groups[1].Value)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        var unknown = rowIds.Where(id => !descriptorIds.Contains(id)).ToList();

        Assert.True(unknown.Count == 0,
            $"README.md rule table lists rules with no Descriptors entry: {string.Join(", ", unknown)}.");
    }

    [Fact]
    public void DescriptorIdsAreContiguousFromOne()
    {
        var ids = Descriptors.All.Select(d => d.Id).OrderBy(id => id, StringComparer.Ordinal).ToArray();
        var expected = Enumerable.Range(1, Descriptors.All.Length).Select(i => $"HPA{i:000}").ToArray();

        Assert.True(ids.SequenceEqual(expected),
            $"Descriptors.All ids must be HPA001..HPA{Descriptors.All.Length:000} without gaps; found: {string.Join(", ", ids)}.");
    }

    [Fact]
    public void SampleProjectDowngradesEveryRule()
    {
        var csproj = ReadRepoFile(Path.Combine("samples", "AudioLoopSample", "AudioLoopSample.csproj"));
        var match = Regex.Match(csproj, "<WarningsNotAsErrors>(.*?)</WarningsNotAsErrors>", RegexOptions.Singleline);

        Assert.True(match.Success,
            "samples/AudioLoopSample/AudioLoopSample.csproj has no <WarningsNotAsErrors> element.");

        var missing = Descriptors.All.Select(d => d.Id).Where(id => !match.Groups[1].Value.Contains(id)).ToList();

        Assert.True(missing.Count == 0,
            $"samples/AudioLoopSample/AudioLoopSample.csproj WarningsNotAsErrors is missing: {string.Join(", ", missing)}. " +
            "The sample builds with TreatWarningsAsErrors, so each rule must be listed there.");
    }

    [Fact]
    public void ReadmeConfigKeysMatchCode()
    {
        var readme = ReadRepoFile("README.md");

        AssertConfigKeyInReadme(readme, HotPathContext.TransitiveOption);
        AssertConfigKeyInReadme(readme, HotPathContext.MaxDepthOption);
    }

    [Fact]
    public void EveryFixKeyConstantIsHandledByAFixProvider()
    {
        var fixConstants = typeof(Descriptors)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.IsLiteral && f.FieldType == typeof(string) && f.Name.StartsWith("Fix", StringComparison.Ordinal)
                        && f.Name != nameof(Descriptors.FixKey))
            .Select(f => f.Name)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToArray();
        var expected = s_consumedFixKeys.OrderBy(n => n, StringComparer.Ordinal).ToArray();

        Assert.True(fixConstants.SequenceEqual(expected),
            $"Descriptors Fix* constants are {string.Join(", ", fixConstants)} but the test lists {string.Join(", ", expected)}. " +
            "A new Fix* constant needs a code fix provider; add it to s_consumedFixKeys once it is handled.");
    }

    private static void AssertConfigKeyInReadme(string readme, string key)
    {
        var pattern = $@"^\s*{Regex.Escape(key)}\s*=";

        Assert.True(Regex.IsMatch(readme, pattern, RegexOptions.Multiline),
            $"README.md .editorconfig block does not set '{key}'; the option constant in HotPathContext has that name.");
    }

    private static string ReadRepoFile(string relativePath) =>
        File.ReadAllText(Path.Combine(RepoRoot(), relativePath));

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, SolutionFile)))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException(
            $"Could not find '{SolutionFile}' by walking up from '{AppContext.BaseDirectory}'. Run the tests from a checkout of the repository.");
    }
}
