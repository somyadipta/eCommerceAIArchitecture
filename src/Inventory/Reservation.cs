namespace Commerce.Inventory;

public sealed class StockLedger : IInventory
{
    private readonly IInventoryRepository repository;

    public StockLedger(IReadOnlyDictionary<string, int> availableStock)
        : this(new InventoryInMemoryPersistent(availableStock)) { }

    public StockLedger(IInventoryRepository repository) => this.repository = repository;

    public IReadOnlyDictionary<string, int> GetStockSnapshot() => repository.GetStockSnapshot();

    public Task<ReservationResult> ReserveAsync(ReservationRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(ReserveInventory(request.RequestId, request.Items));
    }

    public ReservationResult ReserveInventory(string requestId, IReadOnlyCollection<Item>? items)
    {
        // Normalize before taking the repository lock so equivalent requests replay identically.
        if (string.IsNullOrWhiteSpace(requestId) || items is null || items.Count == 0)
            return new(ReservationStatus.InvalidRequest, "A request ID and at least one item are required.");

        var totals = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (var item in items)
        {
            if (item is null || string.IsNullOrWhiteSpace(item.Sku) || item.Quantity <= 0)
                return new(ReservationStatus.InvalidRequest, "Every item needs a SKU and a positive quantity.");

            totals.TryGetValue(item.Sku, out var quantity);
            if (item.Quantity > int.MaxValue - quantity)
                return new(ReservationStatus.InvalidRequest, "The total quantity for a SKU is too large.");

            totals[item.Sku] = quantity + item.Quantity;
        }

        var normalized = totals.Select(line => new Item(line.Key, line.Value)).ToArray();
        return repository.Reserve(requestId, normalized);
    }
}
