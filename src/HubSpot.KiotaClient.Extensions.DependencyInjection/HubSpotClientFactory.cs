using System.Collections.Concurrent;
using System.Linq.Expressions;
using Microsoft.Kiota.Abstractions;

namespace DamianH.HubSpot.KiotaClient.Extensions.DependencyInjection;

/// <summary>
/// Default <see cref="IHubSpotClientFactory"/> implementation that constructs generated
/// HubSpot Kiota API clients via cached compiled constructor delegates.
/// </summary>
public sealed class HubSpotClientFactory(IRequestAdapter requestAdapter) : IHubSpotClientFactory
{
    private static readonly ConcurrentDictionary<Type, Func<IRequestAdapter, BaseRequestBuilder>> s_constructors = new();

    /// <inheritdoc />
    public IRequestAdapter RequestAdapter { get; } = requestAdapter ?? throw new ArgumentNullException(nameof(requestAdapter));

    /// <inheritdoc />
    public TClient Create<TClient>() where TClient : BaseRequestBuilder
    {
        var ctor = s_constructors.GetOrAdd(typeof(TClient), static type => BuildConstructor(type));
        return (TClient)ctor(RequestAdapter);
    }

    private static Func<IRequestAdapter, BaseRequestBuilder> BuildConstructor(Type clientType)
    {
        var ctorInfo = clientType.GetConstructor([typeof(IRequestAdapter)])
            ?? throw new InvalidOperationException(
                $"HubSpot API client type '{clientType.FullName}' does not expose a public constructor accepting {nameof(IRequestAdapter)}.");

        var adapterParam = Expression.Parameter(typeof(IRequestAdapter), "requestAdapter");
        var newExpr = Expression.New(ctorInfo, adapterParam);
        var castExpr = Expression.Convert(newExpr, typeof(BaseRequestBuilder));
        return Expression.Lambda<Func<IRequestAdapter, BaseRequestBuilder>>(castExpr, adapterParam).Compile();
    }
}
