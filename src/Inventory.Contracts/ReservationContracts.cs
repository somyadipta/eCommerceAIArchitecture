using System.Text.Json.Serialization;

namespace Commerce.Inventory;

public sealed record Item(string Sku, int Quantity);

public sealed record ReservationRequest(string RequestId, Item[]? Items);

public enum ReservationStatus { Reserved, InvalidRequest, UnknownSku, InsufficientStock, RequestConflict }

public sealed record ReservationResult(
    [property: JsonRequired] ReservationStatus Status,
    [property: JsonRequired] string Message);

public interface IInventory
{
    Task<ReservationResult> ReserveAsync(ReservationRequest request, CancellationToken cancellationToken);
}
