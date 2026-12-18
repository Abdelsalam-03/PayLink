using System.Collections.Concurrent;
using System.Linq.Expressions;
using System.Reflection;

namespace PayLink.Testing;

/// <summary>Provides explicitly configured test responses to a public module interface.</summary>
public sealed class ContractFake<TContract> where TContract : class
{
    private readonly ContractProxy proxy;

    public ContractFake()
    {
        Api = DispatchProxy.Create<TContract, ContractProxy>();
        proxy = (ContractProxy)(object)Api;
    }

    public TContract Api { get; }

    public void Respond<TResult>(Expression<Func<TContract, Task<TResult>>> operation, TResult response) =>
        Handle(operation, _ => Task.FromResult(response));

    public void Handle<TResult>(
        Expression<Func<TContract, Task<TResult>>> operation,
        Func<Invocation, Task<TResult>> handler)
    {
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(handler);
        if (operation.Body is not MethodCallExpression call || call.Object != operation.Parameters[0])
        {
            throw new ArgumentException("Select a method directly on the contract interface.", nameof(operation));
        }

        proxy.Responses[call.Method] = arguments => handler(new Invocation(arguments));
    }

    public sealed class Invocation
    {
        private readonly object?[] arguments;

        internal Invocation(object?[] arguments) => this.arguments = arguments;

        public T Argument<T>(int position) => (T)arguments[position]!;
    }

    public class ContractProxy : DispatchProxy
    {
        internal ConcurrentDictionary<MethodInfo, Func<object?[], object>> Responses { get; } = new();

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod is null || !Responses.TryGetValue(targetMethod, out var respond))
            {
                throw new InvalidOperationException(
                    $"No test response configured for {typeof(TContract).Name}.{targetMethod?.Name}.");
            }

            return respond(args ?? []);
        }
    }
}
