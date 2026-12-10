using System;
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
using Microsoft.CodeAnalysis.FindSymbols;
using Microsoft.CodeAnalysis.Operations;

namespace HotPathAllocationAnalyzer.CodeFixes;

/// <summary>
/// Fix for HPA002 when a struct is passed to an interface-typed parameter of a method declared in source: rewrites
/// <c>void Process(IFilter filter)</c> into <c>void Process&lt;TFilter&gt;(TFilter filter) where TFilter : IFilter</c>.
/// Call sites keep compiling through type inference and the struct is no longer boxed.
/// </summary>
[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(GenericConstraintCodeFix))]
[Shared]
public sealed class GenericConstraintCodeFix : CodeFixProvider
{
    public const string Title = "Use a generic constraint instead of the interface";

    public override ImmutableArray<string> FixableDiagnosticIds { get; } = ImmutableArray.Create(Descriptors.BoxingId);

    public override FixAllProvider? GetFixAllProvider() => null;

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
            if (!diagnostic.Properties.TryGetValue(Descriptors.FixKey, out var fix) || fix != Descriptors.FixGenericConstraint)
            {
                continue;
            }

            var node = root.FindNode(diagnostic.Location.SourceSpan, getInnermostNodeForTie: true);
            var parameter = FindParameter(model.GetOperation(node, context.CancellationToken));
            if (parameter?.ContainingSymbol is not IMethodSymbol callee ||
                callee.DeclaringSyntaxReferences.FirstOrDefault() is not { } reference)
            {
                continue;
            }

            var calleeDocument = context.Document.Project.Solution.GetDocument(reference.SyntaxTree);
            if (calleeDocument is null ||
                !await CanInferTypeArgumentAsync(context.Document.Project.Solution, callee, parameter, context.CancellationToken).ConfigureAwait(false))
            {
                continue;
            }

            context.RegisterCodeFix(
                CodeAction.Create(
                    Title,
                    ct => ApplyAsync(calleeDocument, reference, callee, parameter, ct),
                    equivalenceKey: nameof(GenericConstraintCodeFix)),
                diagnostic);
        }
    }

    /// <summary>
    /// The rewrite turns the parameter into a type parameter that every call site must infer. That fails for an
    /// untyped argument (null, default), for an omitted defaulted parameter, for explicit type arguments that do not
    /// list the new parameter, and for any use that is not a direct call (method group, nameof).
    /// </summary>
    private static async Task<bool> CanInferTypeArgumentAsync(Solution solution, IMethodSymbol callee, IParameterSymbol parameter, CancellationToken cancellationToken)
    {
        if (parameter.HasExplicitDefaultValue)
        {
            return false;
        }

        var references = await SymbolFinder.FindReferencesAsync(callee, solution, cancellationToken).ConfigureAwait(false);
        foreach (var referenced in references)
        {
            foreach (var location in referenced.Locations)
            {
                if (location.Document is null || !await IsInferableCallAsync(location.Document, location.Location, parameter.Ordinal, cancellationToken).ConfigureAwait(false))
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static async Task<bool> IsInferableCallAsync(Document document, Location location, int ordinal, CancellationToken cancellationToken)
    {
        var root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        var model = await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
        if (root is null || model is null)
        {
            return false;
        }

        var name = root.FindNode(location.SourceSpan, getInnermostNodeForTie: true);
        if (name is GenericNameSyntax)
        {
            return false;
        }

        var expression = name.Parent is MemberAccessExpressionSyntax access && access.Name == name ? (ExpressionSyntax)access : (ExpressionSyntax)name;
        if (expression.Parent is not InvocationExpressionSyntax invocationSyntax || invocationSyntax.Expression != expression)
        {
            return false;
        }

        if (model.GetOperation(invocationSyntax, cancellationToken) is not IInvocationOperation invocation)
        {
            return false;
        }

        var argument = invocation.Arguments.FirstOrDefault(a => a.Parameter?.Ordinal == ordinal);
        return argument is not null && model.GetTypeInfo(argument.Value.Syntax, cancellationToken).Type is not null;
    }

    private static IParameterSymbol? FindParameter(IOperation? operation)
    {
        for (var current = operation; current is not null; current = current.Parent)
        {
            if (current is IArgumentOperation argument)
            {
                return argument.Parameter;
            }

            if (current is not (IConversionOperation or IParenthesizedOperation) && current != operation)
            {
                return null;
            }
        }

        return null;
    }

    private static async Task<Solution> ApplyAsync(Document document, SyntaxReference reference, IMethodSymbol callee, IParameterSymbol parameter, CancellationToken cancellationToken)
    {
        var root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root is null ||
            await reference.GetSyntaxAsync(cancellationToken).ConfigureAwait(false) is not MethodDeclarationSyntax declaration ||
            parameter.Ordinal >= declaration.ParameterList.Parameters.Count)
        {
            return document.Project.Solution;
        }

        var parameterSyntax = declaration.ParameterList.Parameters[parameter.Ordinal];
        if (parameterSyntax.Type is null)
        {
            return document.Project.Solution;
        }

        var typeParameterName = ChooseName(callee, parameter);
        var isNullable = parameterSyntax.Type is NullableTypeSyntax;
        var interfaceType = (isNullable ? ((NullableTypeSyntax)parameterSyntax.Type).ElementType : parameterSyntax.Type).WithoutTrivia();

        // 'IFilter?' becomes 'TFilter?'; the constraint names the non-nullable interface because a nullable type cannot be a constraint.
        TypeSyntax newType = SyntaxFactory.IdentifierName(typeParameterName);
        if (isNullable)
        {
            newType = SyntaxFactory.NullableType(newType);
        }

        var newParameter = parameterSyntax.WithType(newType.WithTriviaFrom(parameterSyntax.Type));
        var newDeclaration = declaration.ReplaceNode(parameterSyntax, newParameter);

        var typeParameter = SyntaxFactory.TypeParameter(typeParameterName);
        newDeclaration = newDeclaration.TypeParameterList is null
            ? newDeclaration.WithTypeParameterList(SyntaxFactory.TypeParameterList(SyntaxFactory.SingletonSeparatedList(typeParameter)))
            : newDeclaration.AddTypeParameterListParameters(typeParameter);

        var constraint = SyntaxFactory.TypeParameterConstraintClause(SyntaxFactory.IdentifierName(typeParameterName))
            .WithConstraints(SyntaxFactory.SingletonSeparatedList<TypeParameterConstraintSyntax>(SyntaxFactory.TypeConstraint(interfaceType)))
            .NormalizeWhitespace();

        // The new clause goes after the last existing anchor (last constraint clause, else the parameter list) and takes
        // over that anchor's trailing trivia, so a '=>' or a body brace keeps its place and the signature stays on one line.
        var clauses = newDeclaration.ConstraintClauses;
        SyntaxTriviaList trailing;
        if (clauses.Count > 0)
        {
            var last = clauses[clauses.Count - 1];
            trailing = last.GetTrailingTrivia();
            clauses = clauses.Replace(last, last.WithTrailingTrivia());
        }
        else
        {
            trailing = newDeclaration.ParameterList.GetTrailingTrivia();
            newDeclaration = newDeclaration.WithParameterList(newDeclaration.ParameterList.WithTrailingTrivia());
        }

        newDeclaration = newDeclaration.WithConstraintClauses(
            clauses.Add(constraint.WithLeadingTrivia(SyntaxFactory.Space).WithTrailingTrivia(trailing)));

        return document.WithSyntaxRoot(root.ReplaceNode(declaration, newDeclaration)).Project.Solution;
    }

    private static string ChooseName(IMethodSymbol callee, IParameterSymbol parameter)
    {
        var taken = callee.TypeParameters.Select(t => t.Name)
            .Concat(callee.ContainingType.TypeParameters.Select(t => t.Name))
            .ToImmutableHashSet(StringComparer.Ordinal);

        var baseName = "T" + char.ToUpperInvariant(parameter.Name[0]) + parameter.Name.Substring(1);
        var name = baseName;
        for (var i = 2; taken.Contains(name); i++)
        {
            name = baseName + i.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        return name;
    }
}
