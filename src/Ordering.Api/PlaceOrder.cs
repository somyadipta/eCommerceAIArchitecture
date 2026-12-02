using Commerce.Inventory;

namespace Commerce.Ordering;

public sealed record OrderRequest(string RequestId, Item[]? Items);
public sealed record Order(Guid OrderId, string RequestId);
public sealed record OrderResult(ReservationResult Reservation, Order? Order);

public sealed class PlaceOrder(IInventory inventory, InMemoryOrderStore orders)
{
    public async Task<OrderResult> ExecuteAsync(OrderRequest request, CancellationToken ct)
    {
        // The caller supplies a stable key, reused unchanged for Inventory and for retries.
        var reservation = await inventory.ReserveAsync(new(request.RequestId, request.Items), ct);
        if (reservation.Status != ReservationStatus.Reserved)
            return new(reservation, null);

        // Concurrent retries converge on the single stored order after Inventory succeeds.
        return new(reservation, orders.GetOrAdd(request.RequestId));
    }
}
