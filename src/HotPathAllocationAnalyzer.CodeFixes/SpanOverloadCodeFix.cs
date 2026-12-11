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
using Microsoft.CodeAnalysis.Formatting;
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
        var arguments = list.Arguments;
        var first = paramsArguments[0];
        var last = paramsArguments[paramsArguments.Count - 1];
        var firstIndex = arguments.IndexOf(first);
        var lastIndex = arguments.IndexOf(last);

        // Expanded params arguments are always the trailing arguments of a call, so first..last is contiguous.
        // Each expression keeps its own trivia except the outer edges, which move to the brackets.
        var elements = new List<CollectionElementSyntax>();
        var separators = new List<SyntaxToken>();
        for (var i = firstIndex; i <= lastIndex; i++)
        {
            var expression = arguments[i].Expression;
            if (i == firstIndex)
            {
                expression = expression.WithoutLeadingTrivia();
            }

            if (i == lastIndex)
            {
                expression = expression.WithoutTrailingTrivia();
            }

            elements.Add(SyntaxFactory.ExpressionElement(expression));
            if (i < lastIndex)
            {
                separators.Add(arguments.GetSeparator(i));
            }
        }

        var open = SyntaxFactory.Token(SyntaxKind.OpenBracketToken).WithLeadingTrivia(first.GetLeadingTrivia());
        var close = SyntaxFactory.Token(SyntaxKind.CloseBracketToken).WithTrailingTrivia(last.GetTrailingTrivia());
        var collection = SyntaxFactory.CollectionExpression(
            open,
            SyntaxFactory.SeparatedList<CollectionElementSyntax>(elements, separators),
            close)
            .WithAdditionalAnnotations(Formatter.Annotation);

        // Children alternate argument, separator, argument...: replace the argument nodes firstIndex..lastIndex
        // and the separators between them, keeping every other original token and node as it was.
        var children = arguments.GetWithSeparators().ToList();
        var replaced = new List<SyntaxNodeOrToken>(children.Take(2 * firstIndex));
        replaced.Add(SyntaxFactory.Argument(collection));
        replaced.AddRange(children.Skip(2 * lastIndex + 1));

        var newList = list.WithArguments(SyntaxFactory.SeparatedList<ArgumentSyntax>(replaced));
        return Task.FromResult(document.WithSyntaxRoot(root.ReplaceNode(list, newList)));
    }
}
