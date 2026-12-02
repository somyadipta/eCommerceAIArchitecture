using Commerce.Inventory;

internal static class ReservationTests
{
    public static int Run()
    {
        (string Name, Action Test)[] cases =
        [
            ("Successful reservation and replay", SuccessAndReplay),
            ("Unknown SKU is atomic", () => Reject(ReservationStatus.UnknownSku, [new("SKU-101", 1), new("UNKNOWN", 1)])),
            ("Zero quantity", () => Reject(ReservationStatus.InvalidRequest, [new("SKU-101", 0)])),
            ("Negative quantity", () => Reject(ReservationStatus.InvalidRequest, [new("SKU-101", -1)])),
            ("Blank SKU", () => Reject(ReservationStatus.InvalidRequest, [new(" ", 1)])),
            ("Missing items", () => Reject(ReservationStatus.InvalidRequest, null)),
            ("Empty items", () => Reject(ReservationStatus.InvalidRequest, [])),
            ("Null line", () => Reject(ReservationStatus.InvalidRequest, [null!])),
            ("Blank request ID", () => Reject(ReservationStatus.InvalidRequest, [new("SKU-101", 1)], " ")),
            ("Insufficient stock is atomic", () => Reject(ReservationStatus.InsufficientStock, [new("SKU-101", 1), new("SKU-202", 5)])),
            ("Repeated SKU exceeds stock", () => Reject(ReservationStatus.InsufficientStock, [new("SKU-101", 5), new("SKU-101", 4)])),
            ("Aggregated quantity overflow", () => Reject(ReservationStatus.InvalidRequest, [new("SKU-101", int.MaxValue), new("SKU-101", 1)])),
            ("Changed payload conflicts", ChangedPayload),
            ("Rejected outcome is replayed", RejectedReplay),
            ("Two requests race for the last unit", LastUnitRace),
            ("Concurrent duplicate deducts once", DuplicateRace)
        ];

        var failures = 0;
        foreach (var (name, test) in cases)
        {
            try
            {
                test();
                Console.WriteLine($"PASS {name}");
            }
            catch (Exception error)
            {
                failures++;
                Console.Error.WriteLine($"FAIL {name}: {error.Message}");
            }
        }

        Console.WriteLine($"{cases.Length - failures}/{cases.Length} passed.");
        return failures == 0 ? 0 : 1;
    }

    private static void SuccessAndReplay()
    {
        var ledger = DemoStock.Create();
        Item[] items = [new("SKU-101", 3), new("SKU-202", 2)];
        var first = ledger.ReserveInventory("REQ-001", items);
        Equal(ReservationStatus.Reserved, first.Status);
        Stock(ledger, 5, 2);
        Equal(first, ledger.ReserveInventory("REQ-001", items));
        Equal(first, ledger.ReserveInventory("REQ-001", [new("SKU-202", 2), new("SKU-101", 1), new("SKU-101", 2)]));
        Stock(ledger, 5, 2);
    }

    private static void ChangedPayload()
    {
        var ledger = DemoStock.Create();
        Equal(ReservationStatus.Reserved, ledger.ReserveInventory("id", [new("SKU-101", 1)]).Status);
        Equal(ReservationStatus.RequestConflict, ledger.ReserveInventory("id", [new("SKU-101", 2)]).Status);
        Stock(ledger, 7, 4);
    }

    private static void RejectedReplay()
    {
        var ledger = DemoStock.Create();
        Item[] items = [new("SKU-202", 5)];
        var first = ledger.ReserveInventory("id", items);
        Equal(ReservationStatus.InsufficientStock, first.Status);
        Equal(first, ledger.ReserveInventory("id", items));
        Equal(ReservationStatus.RequestConflict, ledger.ReserveInventory("id", [new("SKU-202", 1)]).Status);
        Stock(ledger, 8, 4);
    }

    private static void LastUnitRace()
    {
        var ledger = DemoStock.Create();
        Item[] items = [new("SKU-LAST", 1)];
        var results = Race(() => ledger.ReserveInventory("a", items), () => ledger.ReserveInventory("b", items));
        Equal(1, results.Count(result => result.Status == ReservationStatus.Reserved));
        Equal(1, results.Count(result => result.Status == ReservationStatus.InsufficientStock));
        Equal(0, ledger.GetStockSnapshot()["SKU-LAST"]);
    }

    private static void DuplicateRace()
    {
        var ledger = DemoStock.Create();
        Item[] items = [new("SKU-101", 3), new("SKU-202", 2)];
        var results = Race(() => ledger.ReserveInventory("same", items), () => ledger.ReserveInventory("same", items));
        Equal(ReservationStatus.Reserved, results[0].Status);
        Equal(results[0], results[1]);
        Stock(ledger, 5, 2);
    }

    private static ReservationResult[] Race(Func<ReservationResult> first, Func<ReservationResult> second)
    {
        using var start = new Barrier(2);

        Task<ReservationResult> Start(Func<ReservationResult> reserve) =>
            Task.Factory.StartNew(() =>
            {
                if (!start.SignalAndWait(TimeSpan.FromSeconds(10)))
                    throw new TimeoutException("Both callers did not reach the start barrier.");

                return reserve();
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

        return Task.WhenAll(Start(first), Start(second)).GetAwaiter().GetResult();
    }

    private static void Reject(ReservationStatus expected, Item[]? items, string id = "request")
    {
        var ledger = DemoStock.Create();
        var result = ledger.ReserveInventory(id, items);
        Equal(expected, result.Status);
        Equal(false, string.IsNullOrWhiteSpace(result.Message));
        Stock(ledger, 8, 4);
    }

    private static void Stock(StockLedger ledger, int first, int second)
    {
        var stock = ledger.GetStockSnapshot();
        Equal(first, stock["SKU-101"]);
        Equal(second, stock["SKU-202"]);
    }

    private static void Equal<T>(T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new InvalidOperationException($"Expected {expected}, got {actual}.");
    }
}
