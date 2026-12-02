using Commerce.Inventory;

if (args is ["--test"])
    return ReservationTests.Run();

if (args.Length != 0)
{
    Console.Error.WriteLine("Run without arguments for the demo or with --test for the tests.");
    return 2;
}

var ledger = DemoStock.Create();
Item[] items = [new("SKU-101", 3), new("SKU-202", 2)];
ShowStock("Before");
var result = ledger.ReserveInventory("REQ-001", items);
Console.WriteLine(result);
ShowStock("After reservation");
var replay = ledger.ReserveInventory("REQ-001", items);
Console.WriteLine(replay);
ShowStock("After replay");
return result.Status == ReservationStatus.Reserved && result == replay ? 0 : 1;

void ShowStock(string label)
{
    var stock = ledger.GetStockSnapshot();
    Console.WriteLine($"{label}: SKU-101 = {stock["SKU-101"]}, SKU-202 = {stock["SKU-202"]}");
}
