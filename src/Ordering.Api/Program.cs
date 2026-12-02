using Commerce.Inventory;
using Commerce.Ordering;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddHttpClient<IInventory, InventoryHttpClient>(client =>
{
    client.BaseAddress = new Uri(builder.Configuration["InventoryUrl"] ?? "http://localhost:5101");
    client.Timeout = TimeSpan.FromSeconds(3);
});
builder.Services.AddSingleton<InMemoryOrderStore>();
builder.Services.AddScoped<PlaceOrder>();

var app = builder.Build();
app.MapPost("/orders", OrderEndpoints.SubmitAsync);
app.MapGet("/orders/by-request/{requestId}", OrderEndpoints.Find);
app.Run();
