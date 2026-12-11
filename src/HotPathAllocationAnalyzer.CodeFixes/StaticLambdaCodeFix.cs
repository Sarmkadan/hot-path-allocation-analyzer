using System.Collections.Immutable;
using System.Composition;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace HotPathAllocationAnalyzer.CodeFixes;

/// <summary>
/// Fix for HPA001 on static method groups: replaces <c>Handler</c> with <c>static x =&gt; Handler(x)</c>, which the
/// compiler caches in a static field instead of allocating a delegate on every evaluation. Before C# 9, where
/// <c>static</c> anonymous functions do not exist, the <c>static</c> modifier is omitted; the compiler caches
/// non-capturing lambdas in every language version.
/// </summary>
[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(StaticLambdaCodeFix))]
[Shared]
public sealed class StaticLambdaCodeFix : CodeFixProvider
{
    public const string Title = "Use a static lambda";

    public const string CachedLambdaTitle = "Use a cached lambda";

    public override ImmutableArray<string> FixableDiagnosticIds { get; } = ImmutableArray.Create(Descriptors.ClosureId);

    public override FixAllProvider GetFixAllProvider() => WellKnownFixAllProviders.BatchFixer;

    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        var root = await context.Document.GetSyntaxRootAsync(context.CancellationToken).ConfigureAwait(false);
        if (root is null)
        {
            return;
        }

        var languageVersion = (context.Document.Project.ParseOptions as CSharpParseOptions)?.LanguageVersion.MapSpecifiedToEffectiveVersion()
            ?? LanguageVersion.Latest;
        var supportsStatic = languageVersion >= LanguageVersion.CSharp9;

        foreach (var diagnostic in context.Diagnostics)
        {
            if (!diagnostic.Properties.TryGetValue(Descriptors.FixKey, out var fix) || fix != Descriptors.FixStaticLambda ||
                !diagnostic.Properties.TryGetValue(Descriptors.DelegateParametersKey, out var parameterList) ||
                root.FindNode(diagnostic.Location.SourceSpan, getInnermostNodeForTie: true) is not ExpressionSyntax methodGroup)
            {
                continue;
            }

            var parameters = string.IsNullOrEmpty(parameterList) ? [] : parameterList!.Split(',');
            context.RegisterCodeFix(
                CodeAction.Create(
                    supportsStatic ? Title : CachedLambdaTitle,
                    ct => ApplyAsync(context.Document, root, methodGroup, parameters, supportsStatic, ct),
                    equivalenceKey: nameof(StaticLambdaCodeFix)),
                diagnostic);
        }
    }

    private static Task<Document> ApplyAsync(Document document, SyntaxNode root, ExpressionSyntax methodGroup, string[] parameters, bool supportsStatic, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var names = parameters.Select(EscapeIdentifier).ToArray();
        var lambdaParameters = names.Length == 1 ? names[0] : $"({string.Join(", ", names)})";
        var call = $"{methodGroup.WithoutTrivia()}({string.Join(", ", names)})";
        var modifier = supportsStatic ? "static " : string.Empty;
        var lambda = SyntaxFactory.ParseExpression($"{modifier}{lambdaParameters} => {call}")
            .WithTriviaFrom(methodGroup);
        return Task.FromResult(document.WithSyntaxRoot(root.ReplaceNode(methodGroup, lambda)));
    }

    // Keywords (reserved and contextual) are not valid as plain lambda parameter names; the '@' prefix makes any of them a legal identifier.
    private static string EscapeIdentifier(string name) =>
        SyntaxFacts.GetKeywordKind(name) != SyntaxKind.None || SyntaxFacts.GetContextualKeywordKind(name) != SyntaxKind.None
            ? "@" + name
            : name;
}
