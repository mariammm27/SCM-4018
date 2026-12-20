using Microsoft.AspNetCore.Authorization;
using System.Collections.Concurrent;
using Grpc.Core;
using TicketContracts;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddOpenApi();
builder.AddScmAuth();
builder.Services.AddGrpcClient<Tickets.TicketsClient>(o =>
    o.Address = new Uri(builder.Configuration["TicketService:Url"] ?? "http://localhost:5002"));

var app = builder.Build();
app.UseAuthentication();
app.UseAuthorization();
app.MapOpenApi().AllowAnonymous();

var bookings = new ConcurrentDictionary<string, Booking>();
var gate = new SemaphoreSlim(1, 1);
const int MaxSeats = 3;

DateTime Deadline() => DateTime.UtcNow.AddSeconds(3);

async Task<IResult> Safely(Func<Task<IResult>> action)
{
    await gate.WaitAsync();
    try { return await action(); }
    catch (RpcException e)
    {
        var code = e.StatusCode switch
        {
            StatusCode.NotFound => 404,
            StatusCode.InvalidArgument => 400,
            StatusCode.ResourceExhausted or StatusCode.FailedPrecondition or StatusCode.AlreadyExists => 409,
            _ => 503
        };
        return Results.Problem(e.Status.Detail, statusCode: code);
    }
    finally { gate.Release(); }
}

IResult? Validate(BookingInput input) =>
    string.IsNullOrWhiteSpace(input.ResourceId) || input.Seats < 1 || input.Seats > MaxSeats
        ? Results.Problem($"resourceId is required and seats must be 1 to {MaxSeats}", statusCode: 400)
        : null;

app.MapPost("/api/bookings", (BookingInput input, Tickets.TicketsClient tickets) => Safely(async () =>
{
    if (Validate(input) is { } error) return error;
    var id = Guid.NewGuid().ToString("N");
    var reply = await tickets.ReserveAsync(
        new SeatRequest { BookingId = id, ResourceId = input.ResourceId, Seats = input.Seats }, deadline: Deadline());
    var booking = new Booking(id, input.ResourceId!, input.Seats, "Active");
    bookings[id] = booking;
    return Results.Created($"/api/bookings/{id}", new { booking, reply.Remaining });
}));

app.MapGet("/api/bookings/{id}", (string id) =>
    bookings.TryGetValue(id, out var b) ? Results.Ok(b) : Results.NotFound());

app.MapPut("/api/bookings/{id}", [Authorize(Roles = "admin")] (string id, BookingInput input, Tickets.TicketsClient tickets) => Safely(async () =>
{
    if (!bookings.TryGetValue(id, out var old)) return Results.NotFound();
    if (old.Status != "Active") return Results.Conflict("Booking is cancelled");
    if (Validate(input) is { } error) return error;
    var reply = await tickets.AdjustAsync(
        new SeatRequest { BookingId = id, ResourceId = input.ResourceId, Seats = input.Seats }, deadline: Deadline());
    var booking = new Booking(id, input.ResourceId!, input.Seats, "Active");
    bookings[id] = booking;
    return Results.Ok(new { booking, reply.Remaining });
}));

app.MapDelete("/api/bookings/{id}", [Authorize(Roles = "admin")] (string id, Tickets.TicketsClient tickets) => Safely(async () =>
{
    if (!bookings.TryGetValue(id, out var old)) return Results.NotFound();
    if (old.Status != "Active") return Results.Conflict("Already cancelled");
    var reply = await tickets.ReleaseAsync(new BookingRequest { BookingId = id }, deadline: Deadline());
    var booking = old with { Status = "Cancelled" };
    bookings[id] = booking;
    return Results.Ok(new { booking, reply.Remaining });
}));

app.MapPost("/api/reset", [Authorize(Roles = "admin")] (Tickets.TicketsClient tickets) => Safely(async () =>
{
    await tickets.ResetAsync(new ResetRequest(), deadline: Deadline());
    bookings.Clear();
    return Results.NoContent();
}));

app.Run();

record BookingInput(string? ResourceId, int Seats);
record Booking(string Id, string ResourceId, int Seats, string Status);
