using Commerce.Inventory;

namespace Commerce.Ordering;

public static class OrderEndpoints
{
    public static async Task<IResult> SubmitAsync(OrderRequest request, PlaceOrder placeOrder, CancellationToken ct)
    {
        try
        {
            var result = await placeOrder.ExecuteAsync(request, ct);
            return result.Reservation.Status switch
            {
                ReservationStatus.Reserved => Results.Ok(result),
                ReservationStatus.UnknownSku or ReservationStatus.InvalidRequest => Results.BadRequest(result),
                ReservationStatus.InsufficientStock or ReservationStatus.RequestConflict => Results.Conflict(result),
                _ => throw new InvalidOperationException("Unexpected reservation status.")
            };
        }
        catch (Exception error) when (error is HttpRequestException or System.Text.Json.JsonException ||
            error is OperationCanceledException && !ct.IsCancellationRequested)
        {
            // A transport failure could mean Inventory committed and the reply was lost.
            return Results.Problem("Retry the same request ID and items.",
                statusCode: StatusCodes.Status503ServiceUnavailable,
                title: "Inventory outcome unknown");
        }
    }

    public static IResult Find(string requestId, InMemoryOrderStore store) =>
        store.Find(requestId) is { } order ? Results.Ok(order) : Results.NotFound();
}
