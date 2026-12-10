using System.Collections.Generic;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace HotPathAllocationAnalyzer.Detectors;

/// <summary>
/// HPA007: async methods, async local functions and async lambdas. Their state machine is moved to the heap
/// whenever an await completes asynchronously, and Task-returning methods also allocate the task.
/// Methods with an explicit <c>[AsyncMethodBuilder]</c> (for example a pooling builder) are skipped.
/// </summary>
internal sealed class AsyncStateMachineDetector : IAllocationDetector
{
    public ImmutableArray<OperationKind> Kinds { get; } =
        ImmutableArray.Create(OperationKind.MethodBody, OperationKind.LocalFunction, OperationKind.AnonymousFunction);

    public IEnumerable<AllocationFinding> Detect(IOperation operation, DetectionOptions options)
    {
        IMethodSymbol? method = operation switch
        {
            IMethodBodyOperation body => operation.SemanticModel?.GetDeclaredSymbol(body.Syntax) as IMethodSymbol,
            ILocalFunctionOperation local => local.Symbol,
            IAnonymousFunctionOperation lambda => lambda.Symbol,
            _ => null,
        };

        if (method is not { IsAsync: true } || HasCustomBuilder(method))
        {
            yield break;
        }

        var location = operation.Syntax switch
        {
            MethodDeclarationSyntax declaration => declaration.Identifier.GetLocation(),
            LocalFunctionStatementSyntax local => local.Identifier.GetLocation(),
            AnonymousFunctionExpressionSyntax lambda => lambda.AsyncKeyword.GetLocation(),
            _ => operation.Syntax.GetLocation(),
        };

        var returnType = method.ReturnType;
        var hint = returnType.Name switch
        {
            "ValueTask" => "ValueTask still boxes the state machine on asynchronous completion; add [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder))]",
            "Task" => "return ValueTask with a pooling builder, or keep the synchronous path out of the async method",
            _ when method.ReturnsVoid => "async void allocates and cannot be awaited; restructure as a synchronous callback",
            _ => "keep async code outside the hot path",
        };

        var name = method.MethodKind == MethodKind.AnonymousFunction ? "lambda" : method.Name;
        yield return new AllocationFinding(Descriptors.AsyncStateMachine, location, "async state machine", [name, hint]);
    }

    private static bool HasCustomBuilder(IMethodSymbol method)
    {
        foreach (var attribute in method.GetAttributes())
        {
            if (attribute.AttributeClass?.Name == "AsyncMethodBuilderAttribute")
            {
                return true;
            }
        }

        return false;
    }
}
