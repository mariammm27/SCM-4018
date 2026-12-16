using Grpc.Core;
using TicketContracts;

namespace TicketService.Services;

public class TicketsService : Tickets.TicketsBase
{
    private readonly object gate = new();
    private readonly Dictionary<string, int> seats = new();
    private readonly Dictionary<string, (string Resource, int Seats)> active = new();
    private readonly HashSet<string> used = new();

    public TicketsService() => Seed();

    private void Seed()
    {
        seats["4018-R1"] = 4038;
        seats["4018-R2"] = 4043;
        seats["4018-R3"] = 4048;
        active.Clear();
        used.Clear();
    }

    private static RpcException Fail(StatusCode code, string message) =>
        new(new Status(code, message));

    private void CheckResource(string id)
    {
        if (!seats.ContainsKey(id)) throw Fail(StatusCode.NotFound, "Unknown resource");
    }

    private Task<SeatReply> Reply(string id) =>
        Task.FromResult(new SeatReply { ResourceId = id, Remaining = seats[id] });

    public override Task<SeatReply> GetAvailability(ResourceRequest r, ServerCallContext c)
    {
        lock (gate)
        {
            CheckResource(r.ResourceId);
            return Reply(r.ResourceId);
        }
    }

    public override Task<SeatReply> Reserve(SeatRequest r, ServerCallContext c)
    {
        lock (gate)
        {
            CheckResource(r.ResourceId);
            if (r.Seats < 1 || r.BookingId == "") throw Fail(StatusCode.InvalidArgument, "Invalid request");
            if (used.Contains(r.BookingId)) throw Fail(StatusCode.AlreadyExists, "Booking id already used");
            if (r.Seats > seats[r.ResourceId]) throw Fail(StatusCode.ResourceExhausted, "Not enough seats");

            seats[r.ResourceId] -= r.Seats;
            active[r.BookingId] = (r.ResourceId, r.Seats);
            used.Add(r.BookingId);
            return Reply(r.ResourceId);
        }
    }

    public override Task<SeatReply> Adjust(SeatRequest r, ServerCallContext c)
    {
        lock (gate)
        {
            CheckResource(r.ResourceId);
            if (r.Seats < 1) throw Fail(StatusCode.InvalidArgument, "Invalid seat count");
            if (!active.TryGetValue(r.BookingId, out var old)) throw Fail(StatusCode.FailedPrecondition, "No active booking");
            var free = seats[r.ResourceId] + (old.Resource == r.ResourceId ? old.Seats : 0);
            if (r.Seats > free) throw Fail(StatusCode.ResourceExhausted, "Not enough seats");

            seats[old.Resource] += old.Seats;
            seats[r.ResourceId] -= r.Seats;
            active[r.BookingId] = (r.ResourceId, r.Seats);
            return Reply(r.ResourceId);
        }
    }

    public override Task<SeatReply> Release(BookingRequest r, ServerCallContext c)
    {
        lock (gate)
        {
            if (!active.Remove(r.BookingId, out var old)) throw Fail(StatusCode.FailedPrecondition, "Already released or unknown");
            seats[old.Resource] += old.Seats;
            return Reply(old.Resource);
        }
    }

    public override Task<ResetReply> Reset(ResetRequest r, ServerCallContext c)
    {
        lock (gate)
        {
            Seed();
            return Task.FromResult(new ResetReply());
        }
    }
}
