using System.Collections.Concurrent;

namespace Commerce.Ordering;

public sealed class InMemoryOrderStore
{
    private readonly ConcurrentDictionary<string, Order> orders = new(StringComparer.Ordinal);

    public Order GetOrAdd(string requestId) =>
        orders.GetOrAdd(requestId, id => new Order(Guid.NewGuid(), id));

    public Order? Find(string requestId) => orders.GetValueOrDefault(requestId);
}
