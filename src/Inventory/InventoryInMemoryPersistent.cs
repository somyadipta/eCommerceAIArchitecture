namespace Commerce.Inventory;

public interface IInventoryRepository
{
    ReservationResult Reserve(string requestId, IReadOnlyList<Item> normalizedItems);
    IReadOnlyDictionary<string, int> GetStockSnapshot();
}

public sealed class InventoryInMemoryPersistent : IInventoryRepository
{
    private readonly object gate = new();
    private readonly Dictionary<string, int> stock;
    private readonly Dictionary<string, (Item[] Items, ReservationResult Result)> requests =
        new(StringComparer.Ordinal);

    public InventoryInMemoryPersistent(IReadOnlyDictionary<string, int> availableStock)
    {
        stock = new Dictionary<string, int>(availableStock, StringComparer.Ordinal);
    }

    public IReadOnlyDictionary<string, int> GetStockSnapshot()
    {
        lock (gate)
        {
            return new Dictionary<string, int>(stock, stock.Comparer);
        }
    }

    public ReservationResult Reserve(string requestId, IReadOnlyList<Item> normalizedItems)
    {
        // The repository owns the atomic boundary for stock and replay records.
        var normalized = normalizedItems.ToArray();
        lock (gate)
        {
            if (requests.TryGetValue(requestId, out var previous))
            {
                return normalized.SequenceEqual(previous.Items)
                    ? previous.Result
                    : new(ReservationStatus.RequestConflict, "This request ID already has different items.");
            }

            var result = CheckStock(normalized);
            if (result.Status == ReservationStatus.Reserved)
            {
                foreach (var item in normalized)
                    stock[item.Sku] -= item.Quantity;
            }

            requests.Add(requestId, (normalized, result));
            return result;
        }
    }

    private ReservationResult CheckStock(IEnumerable<Item> items)
    {
        foreach (var item in items)
        {
            if (!stock.TryGetValue(item.Sku, out var available))
                return new(ReservationStatus.UnknownSku, $"Unknown SKU {item.Sku}.");
            if (available < item.Quantity)
                return new(ReservationStatus.InsufficientStock, $"Insufficient stock for {item.Sku}.");
        }

        return new(ReservationStatus.Reserved, "Inventory reserved.");
    }
}

