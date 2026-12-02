namespace Commerce.Inventory;

public static class DemoStock
{
    public static StockLedger Create() => new(CreateRepository());

    public static InventoryInMemoryPersistent CreateRepository() => new(new Dictionary<string, int>(StringComparer.Ordinal)
    {
        ["SKU-101"] = 8,
        ["SKU-202"] = 4,
        ["SKU-LAST"] = 1
    });
}

