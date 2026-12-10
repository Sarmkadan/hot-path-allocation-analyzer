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
/// compiler caches in a static field instead of allocating a delegate on every evaluation.
/// </summary>
[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(StaticLambdaCodeFix))]
[Shared]
public sealed class StaticLambdaCodeFix : CodeFixProvider
{
    public const string Title = "Use a static lambda";

    public override ImmutableArray<string> FixableDiagnosticIds { get; } = ImmutableArray.Create(Descriptors.ClosureId);

    public override FixAllProvider GetFixAllProvider() => WellKnownFixAllProviders.BatchFixer;

    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        var root = await context.Document.GetSyntaxRootAsync(context.CancellationToken).ConfigureAwait(false);
        if (root is null)
        {
            return;
        }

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
                    Title,
                    ct => ApplyAsync(context.Document, root, methodGroup, parameters, ct),
                    equivalenceKey: nameof(StaticLambdaCodeFix)),
                diagnostic);
        }
    }

    private static Task<Document> ApplyAsync(Document document, SyntaxNode root, ExpressionSyntax methodGroup, string[] parameters, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var lambdaParameters = parameters.Length == 1 ? parameters[0] : $"({string.Join(", ", parameters)})";
        var call = $"{methodGroup.WithoutTrivia()}({string.Join(", ", parameters)})";
        var lambda = SyntaxFactory.ParseExpression($"static {lambdaParameters} => {call}")
            .WithTriviaFrom(methodGroup);
        return Task.FromResult(document.WithSyntaxRoot(root.ReplaceNode(methodGroup, lambda)));
    }
}
