using Commerce.Inventory;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddSingleton<IInventoryRepository>(_ => DemoStock.CreateRepository());
builder.Services.AddSingleton<IInventory, StockLedger>();

var app = builder.Build();
app.MapPost("/reservations", async (ReservationRequest request, IInventory inventory, CancellationToken ct) =>
{
    // A valid HTTP exchange returns a typed business outcome, including rejections.
    return Results.Ok(await inventory.ReserveAsync(request, ct));
});
app.Run();
