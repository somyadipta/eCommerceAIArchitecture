using Commerce.Inventory;

namespace Commerce.Ordering;

public sealed class InventoryHttpClient(HttpClient client) : IInventory
{
    public async Task<ReservationResult> ReserveAsync(ReservationRequest request, CancellationToken ct)
    {
        using var response = await client.PostAsJsonAsync("/reservations", request, ct);
        response.EnsureSuccessStatusCode();

        // A missing or unrecognized response is ambiguous and must never confirm an order.
        var result = await response.Content.ReadFromJsonAsync<ReservationResult>(ct);
        return result is not null && Enum.IsDefined(result.Status) && !string.IsNullOrWhiteSpace(result.Message)
            ? result
            : throw new HttpRequestException("Inventory did not return a valid outcome.");
    }
}
