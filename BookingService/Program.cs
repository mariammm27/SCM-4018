using Microsoft.AspNetCore.Authorization;
using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Grpc.Core;
using TicketContracts;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddOpenApi();
builder.AddScmAuth();
builder.AddScmSoap();
builder.Services.AddGrpcClient<Tickets.TicketsClient>(o =>
    o.Address = new Uri(builder.Configuration["TicketService:Url"] ?? "http://localhost:5002"));

var app = builder.Build();
app.UseWebSockets();
app.UseScmSoap();
app.UseAuthentication();
app.UseAuthorization();
app.MapOpenApi().AllowAnonymous();

var bookings = new ConcurrentDictionary<string, Booking>();
var gate = new SemaphoreSlim(1, 1);
const int MaxSeats = 3;

// ---- WebSocket state (Task 4) ----
// resourceId -> the set of connections subscribed to it
var subscriptions = new ConcurrentDictionary<string, ConcurrentDictionary<WebSocket, byte>>();
// one lock per connection: a WebSocket must not send two messages at the same moment
var sendLocks = new ConcurrentDictionary<WebSocket, SemaphoreSlim>();
var knownResources = new HashSet<string> { "4018-R1", "4018-R2", "4018-R3" };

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

// ---- WebSocket helpers (Task 4) ----

// Send one JSON message to one client.
async Task SendAsync(WebSocket socket, object message)
{
    if (!sendLocks.TryGetValue(socket, out var sendLock)) return;
    var bytes = JsonSerializer.SerializeToUtf8Bytes(message, JsonSerializerOptions.Web);
    await sendLock.WaitAsync();
    try
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        await socket.SendAsync(bytes, WebSocketMessageType.Text, true, cts.Token);
    }
    finally { sendLock.Release(); }
}

// Tell everyone subscribed to this booking's resource what just happened.
async Task Notify(string eventType, Booking booking, long remaining)
{
    if (!subscriptions.TryGetValue(booking.ResourceId, out var sockets)) return;
    var evt = new
    {
        type = "event",
        eventType,                       // created | updated | cancelled
        transactionId = booking.Id,
        resourceId = booking.ResourceId,
        remaining
    };
    foreach (var socket in sockets.Keys)
    {
        try { await SendAsync(socket, evt); }
        catch { sockets.TryRemove(socket, out _); }   // dead connection: forget it
    }
}

// Read messages from one connected client until it disconnects.
async Task HandleClient(WebSocket socket)
{
    sendLocks[socket] = new SemaphoreSlim(1, 1);
    var buffer = new byte[4096];
    try
    {
        while (socket.State == WebSocketState.Open)
        {
            var result = await socket.ReceiveAsync(buffer, CancellationToken.None);
            if (result.MessageType == WebSocketMessageType.Close)
            {
                await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None);
                break;
            }

            var text = Encoding.UTF8.GetString(buffer, 0, result.Count);
            WsMessage? msg = null;
            try { msg = JsonSerializer.Deserialize<WsMessage>(text, JsonSerializerOptions.Web); }
            catch (JsonException) { }

            if (msg is null)
            {
                await SendAsync(socket, new { type = "error", message = "Invalid JSON" });
                continue;
            }
            if (msg.Action != "subscribe")
            {
                await SendAsync(socket, new { type = "error", message = "Unknown action. Use {\"action\":\"subscribe\",\"resourceId\":\"...\"}" });
                continue;
            }
            if (msg.ResourceId is null || !knownResources.Contains(msg.ResourceId))
            {
                await SendAsync(socket, new { type = "error", message = "Unknown resourceId" });
                continue;
            }

            subscriptions.GetOrAdd(msg.ResourceId, _ => new()).TryAdd(socket, 0);
            await SendAsync(socket, new { type = "ack", action = "subscribe", resourceId = msg.ResourceId });
        }
    }
    catch (WebSocketException) { }   // client vanished without saying goodbye
    finally
    {
        foreach (var set in subscriptions.Values) set.TryRemove(socket, out _);
        sendLocks.TryRemove(socket, out _);
    }
}

// The WebSocket endpoint. RequireAuthorization() means the JWT is checked during the handshake.
app.Map("/ws", async (HttpContext ctx) =>
{
    if (!ctx.WebSockets.IsWebSocketRequest) { ctx.Response.StatusCode = 400; return; }
    using var socket = await ctx.WebSockets.AcceptWebSocketAsync();
    await HandleClient(socket);
}).RequireAuthorization();

// ---- REST endpoints ----

app.MapPost("/api/bookings", (BookingInput input, Tickets.TicketsClient tickets) => Safely(async () =>
{
    if (Validate(input) is { } error) return error;
    var id = Guid.NewGuid().ToString("N");
    var reply = await tickets.ReserveAsync(
        new SeatRequest { BookingId = id, ResourceId = input.ResourceId, Seats = input.Seats }, deadline: Deadline());
    var booking = new Booking(id, input.ResourceId!, input.Seats, "Active");
    bookings[id] = booking;
    await Notify("created", booking, reply.Remaining);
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
    await Notify("updated", booking, reply.Remaining);
    return Results.Ok(new { booking, reply.Remaining });
}));

app.MapDelete("/api/bookings/{id}", [Authorize(Roles = "admin")] (string id, Tickets.TicketsClient tickets) => Safely(async () =>
{
    if (!bookings.TryGetValue(id, out var old)) return Results.NotFound();
    if (old.Status != "Active") return Results.Conflict("Already cancelled");
    var reply = await tickets.ReleaseAsync(new BookingRequest { BookingId = id }, deadline: Deadline());
    var booking = old with { Status = "Cancelled" };
    bookings[id] = booking;
    await Notify("cancelled", booking, reply.Remaining);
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
record WsMessage(string? Action, string? ResourceId);
