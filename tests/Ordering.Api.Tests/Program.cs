using System.Text.Json;
using Commerce.Inventory;
using Commerce.Ordering;
using Microsoft.AspNetCore.Http;

(string Name, Func<Task> Run)[] tests =
[
    ("Confirmation forwards the request and can be looked up", Confirmation),
    ("Overlapping retries return the same order ID", ConcurrentRetry),
    ("Invalid request maps to 400", () => Rejection(ReservationStatus.InvalidRequest, 400)),
    ("Unknown SKU maps to 400", () => Rejection(ReservationStatus.UnknownSku, 400)),
    ("Insufficient stock maps to 409", () => Rejection(ReservationStatus.InsufficientStock, 409)),
    ("Changed payload maps to 409", () => Rejection(ReservationStatus.RequestConflict, 409)),
    ("Transport failure maps to 503", () => UnknownOutcome(new HttpRequestException())),
    ("Malformed response maps to 503", () => UnknownOutcome(new JsonException())),
    ("Upstream timeout maps to 503", () => UnknownOutcome(new TaskCanceledException())),
    ("Caller cancellation propagates", CallerCancellation)
];

var failed = 0;
foreach (var (name, run) in tests)
{
    try
    {
        await run();
        Console.WriteLine($"PASS {name}");
    }
    catch (Exception error)
    {
        failed++;
        Console.Error.WriteLine($"FAIL {name}: {error.Message}");
    }
}

Console.WriteLine($"{tests.Length - failed}/{tests.Length} passed.");
return failed == 0 ? 0 : 1;

static async Task Confirmation()
{
    var request = SampleRequest();
    using var cancellation = new CancellationTokenSource();
    var store = new InMemoryOrderStore();
    var service = new PlaceOrder(new FakeInventory((sent, ct) =>
    {
        Equal(request.RequestId, sent.RequestId);
        Equal(true, request.Items!.SequenceEqual(sent.Items!));
        Equal(cancellation.Token, ct);
        return Task.FromResult(Reserved());
    }), store);

    Status(404, OrderEndpoints.Find(request.RequestId, store));
    var submitted = await OrderEndpoints.SubmitAsync(request, service, cancellation.Token);
    Status(200, submitted);
    var order = Payload<OrderResult>(submitted).Order ?? throw new InvalidOperationException("Missing confirmed order.");
    Equal(false, order.OrderId == Guid.Empty);
    Equal(request.RequestId, order.RequestId);
    var lookup = OrderEndpoints.Find(request.RequestId, store);
    Status(200, lookup);
    Equal(order, Payload<Order>(lookup));
}

static async Task ConcurrentRetry()
{
    var store = new InMemoryOrderStore();
    var pending = new TaskCompletionSource<ReservationResult>(TaskCreationOptions.RunContinuationsAsynchronously);
    var service = new PlaceOrder(new FakeInventory((_, _) => pending.Task), store);
    var request = SampleRequest();

    var first = service.ExecuteAsync(request, default);
    var second = service.ExecuteAsync(request, default);
    Equal<Order?>(null, store.Find(request.RequestId));
    pending.SetResult(Reserved());

    var results = await Task.WhenAll(first, second);
    var confirmed = results[0].Order ?? throw new InvalidOperationException("Missing confirmed order.");
    Equal(confirmed, results[1].Order);
    Equal(confirmed, store.Find(request.RequestId));
}

static async Task Rejection(ReservationStatus status, int expectedHttp)
{
    var request = SampleRequest();
    var store = new InMemoryOrderStore();
    var rejected = new ReservationResult(status, "Rejected by Inventory.");
    var service = new PlaceOrder(new FakeInventory((_, _) => Task.FromResult(rejected)), store);
    var response = await OrderEndpoints.SubmitAsync(request, service, default);

    Status(expectedHttp, response);
    Equal(rejected, Payload<OrderResult>(response).Reservation);
    Equal<Order?>(null, Payload<OrderResult>(response).Order);
    Status(404, OrderEndpoints.Find(request.RequestId, store));
}

static async Task UnknownOutcome(Exception fault)
{
    var request = SampleRequest();
    var store = new InMemoryOrderStore();
    var service = new PlaceOrder(new FakeInventory((_, _) => Task.FromException<ReservationResult>(fault)), store);

    Status(503, await OrderEndpoints.SubmitAsync(request, service, default));
    Status(404, OrderEndpoints.Find(request.RequestId, store));
}

static async Task CallerCancellation()
{
    var request = SampleRequest();
    var store = new InMemoryOrderStore();
    using var cancellation = new CancellationTokenSource();
    cancellation.Cancel();
    var service = new PlaceOrder(new FakeInventory((_, ct) => Task.FromCanceled<ReservationResult>(ct)), store);

    try
    {
        await OrderEndpoints.SubmitAsync(request, service, cancellation.Token);
    }
    catch (OperationCanceledException error) when (error.CancellationToken == cancellation.Token)
    {
        Status(404, OrderEndpoints.Find(request.RequestId, store));
        return;
    }

    throw new InvalidOperationException("Expected caller cancellation to propagate.");
}

static OrderRequest SampleRequest() => new("REQ-001", [new("SKU-101", 2)]);

static ReservationResult Reserved() => new(ReservationStatus.Reserved, "Inventory reserved.");

static void Status(int expected, IResult response) =>
    Equal<int?>(expected, ((IStatusCodeHttpResult)response).StatusCode);

static T Payload<T>(IResult response) where T : class =>
    ((IValueHttpResult)response).Value as T ?? throw new InvalidOperationException($"Missing {typeof(T).Name} payload.");

static void Equal<T>(T expected, T actual)
{
    if (!EqualityComparer<T>.Default.Equals(expected, actual))
        throw new InvalidOperationException($"Expected {expected}, got {actual}.");
}

internal sealed class FakeInventory(Func<ReservationRequest, CancellationToken, Task<ReservationResult>> reserve) : IInventory
{
    public Task<ReservationResult> ReserveAsync(ReservationRequest request, CancellationToken cancellationToken) =>
        reserve(request, cancellationToken);
}
