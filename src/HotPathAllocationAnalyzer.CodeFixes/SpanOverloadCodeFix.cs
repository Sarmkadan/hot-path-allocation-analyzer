using System.Collections.Generic;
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
using Microsoft.CodeAnalysis.Operations;

namespace HotPathAllocationAnalyzer.CodeFixes;

/// <summary>
/// Fix for HPA003 when a <c>ReadOnlySpan&lt;T&gt;</c> overload exists: folds the expanded params arguments into a
/// collection expression, so overload resolution picks the span overload and the elements live on the stack.
/// </summary>
[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(SpanOverloadCodeFix))]
[Shared]
public sealed class SpanOverloadCodeFix : CodeFixProvider
{
    public const string Title = "Call the ReadOnlySpan overload";

    public override ImmutableArray<string> FixableDiagnosticIds { get; } = ImmutableArray.Create(Descriptors.ParamsArrayId);

    public override FixAllProvider GetFixAllProvider() => WellKnownFixAllProviders.BatchFixer;

    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        var root = await context.Document.GetSyntaxRootAsync(context.CancellationToken).ConfigureAwait(false);
        var model = await context.Document.GetSemanticModelAsync(context.CancellationToken).ConfigureAwait(false);
        if (root is null || model is null)
        {
            return;
        }

        foreach (var diagnostic in context.Diagnostics)
        {
            if (!diagnostic.Properties.TryGetValue(Descriptors.FixKey, out var fix) || fix != Descriptors.FixSpanOverload)
            {
                continue;
            }

            var node = root.FindNode(diagnostic.Location.SourceSpan, getInnermostNodeForTie: true);
            var paramsArguments = FindParamsArguments(model.GetOperation(node, context.CancellationToken));
            if (paramsArguments is null || paramsArguments.Count == 0 ||
                paramsArguments.Any(a => a.NameColon is not null) ||
                paramsArguments[0].Parent is not ArgumentListSyntax argumentList)
            {
                continue;
            }

            context.RegisterCodeFix(
                CodeAction.Create(
                    Title,
                    ct => ApplyAsync(context.Document, root, argumentList, paramsArguments, ct),
                    equivalenceKey: nameof(SpanOverloadCodeFix)),
                diagnostic);
        }
    }

    private static List<ArgumentSyntax>? FindParamsArguments(IOperation? operation)
    {
        var arguments = operation switch
        {
            IInvocationOperation invocation => invocation.Arguments,
            IObjectCreationOperation creation => creation.Arguments,
            _ => ImmutableArray<IArgumentOperation>.Empty,
        };

        var paramsArgument = arguments.FirstOrDefault(a => a.ArgumentKind == ArgumentKind.ParamArray);
        if (paramsArgument?.Value is not IArrayCreationOperation { Initializer: { } initializer })
        {
            return null;
        }

        return initializer.ElementValues
            .Select(e => e.Syntax.FirstAncestorOrSelf<ArgumentSyntax>())
            .OfType<ArgumentSyntax>()
            .ToList();
    }

    private static Task<Document> ApplyAsync(Document document, SyntaxNode root, ArgumentListSyntax list, List<ArgumentSyntax> paramsArguments, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var elements = string.Join(", ", paramsArguments.Select(a => a.Expression.WithoutTrivia().ToString()));
        var collection = SyntaxFactory.Argument(SyntaxFactory.ParseExpression($"[{elements}]"));

        var kept = list.Arguments.Where(a => !paramsArguments.Contains(a)).ToList();
        kept.Add(collection);
        var newList = list.WithArguments(SyntaxFactory.SeparatedList(kept));
        return Task.FromResult(document.WithSyntaxRoot(root.ReplaceNode(list, newList)));
    }
}
