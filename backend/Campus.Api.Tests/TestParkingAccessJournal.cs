using Campus.Api.Services;

namespace Campus.Api.Tests;

// Test double only. Production registration is PostgreSQL, never this class.
internal sealed class TestParkingAccessJournal(TimeProvider clock) : IParkingAccessJournal
{
    private readonly object sync = new();
    private readonly Dictionary<string,long> digests = new();
    private readonly Dictionary<Guid, EventState> events = new();
    private readonly Dictionary<Guid, Guid> simulatedInside = new();
    private const int MaxEvents = 500, MaxInside = 500, ReviewSeconds = 30, ReplaySeconds = 300;

    public Task<bool> ReserveDigestAsync(string digest, CancellationToken ct)
    {
        lock(sync)
        {
            Prune();
            if(digests.ContainsKey(digest)) return Task.FromResult(false);
            digests[digest]=clock.GetTimestamp();
            return Task.FromResult(true);
        }
    }

    public Task<AccessFrameResult> RecordAsync(ParkingCaptureDevice device, AccessEligibility eligibility,
        string candidate, CancellationToken ct)
    {
        lock(sync) return Task.FromResult(Record(device,eligibility,candidate));
    }

    public Task<ParkingAccessSnapshot> SnapshotAsync(CancellationToken ct) => Task.FromResult(Snapshot());

    private sealed class EventState(ParkingAccessEvent value, string? registration, string? ownerId, long timestamp)
    {
        public ParkingAccessEvent Value = value;
        public string? Registration = registration;
        public string? OwnerId = ownerId;
        public long Timestamp = timestamp;
    }

    private double Age(long t) => clock.GetElapsedTime(t, clock.GetTimestamp()).TotalSeconds;

    private void Prune()
    {
        foreach (var key in digests.Where(kv => Age(kv.Value) >= ReplaySeconds).Select(kv => kv.Key).ToArray())
            digests.Remove(key);
        foreach (var e in events.Values)
            if ((e.Value.Status == "AwaitingReview" || e.Value.Status == "Confirming") && Age(e.Timestamp) >= ReviewSeconds)
            {
                e.Value = e.Value with { Status = "ReviewExpired" };
                e.Registration = null;
                e.OwnerId = null;
            }
    }

    private AccessFrameResult Record(ParkingCaptureDevice device, AccessEligibility eligibility, string candidate)
    {
        Prune();
        if (events.Count >= MaxEvents)
        {
            var oldest = events.Values.Where(e => e.Value.Status is not ("AwaitingReview" or "Confirming"))
                .OrderBy(e => e.Value.CreatedAt).FirstOrDefault();
            if (oldest is null) return new("ReviewEventCapacity", 3);
            events.Remove(oldest.Value.Id);
        }
        string status = eligibility.Eligible ? "AwaitingReview" : eligibility.Status;
        // Suppress duplicate pending eligibility for the same vehicle across devices.
        if (eligibility.Eligible && events.Values.Any(e => e.Value.VehicleId == eligibility.VehicleId &&
            e.Value.Status is ("AwaitingReview" or "Confirming")))
            status = "ReviewDuplicatePending";
        if (status == "AwaitingReview" && !TransitionPossible(eligibility.VehicleId!.Value, device.ZoneId, device.Direction))
            status = "ReviewEntryExitConflict";
        var value = new ParkingAccessEvent(Guid.NewGuid(), device.Id, device.ZoneId, device.Direction,
            eligibility.VehicleId, status, clock.GetUtcNow(), null, null);
        events.Add(value.Id, new EventState(value, status == "AwaitingReview" ? candidate : null, status == "AwaitingReview" ? eligibility.OwnerId : null, clock.GetTimestamp()));
        return new(status, 3, value.Id);
    }

    private bool TransitionPossible(Guid vehicleId, Guid zoneId, string direction) =>
        direction == "Entry" ? !simulatedInside.ContainsKey(vehicleId) && simulatedInside.Count < MaxInside :
            simulatedInside.TryGetValue(vehicleId, out var currentZone) && currentZone == zoneId;

    public ParkingAccessSnapshot Snapshot()
    {
        lock (sync)
        {
            Prune();
            return new(events.Values.Select(e => e.Value).OrderByDescending(e => e.CreatedAt).ToArray(),
                simulatedInside.Count, false);
        }
    }

    public async Task<ParkingAccessEvent> ReviewAsync(Guid eventId, string adminId, bool confirm,
        IParkingAccessPolicy policy, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(adminId) || !await policy.IsActiveAdministratorAsync(adminId, ct))
            throw new AccessWorkflowException(401, "administrator_required");
        EventState e;
        string registration;
        lock (sync)
        {
            Prune();
            if (!events.TryGetValue(eventId, out var found)) throw new AccessWorkflowException(404, "event_not_found");
            e = found;
            if (e.Value.Status != "AwaitingReview" || e.Registration is null)
                throw new AccessWorkflowException(409, "event_not_reviewable");
            if (!confirm) return Finish(e, "RejectedByAdministrator", adminId);
            registration = e.Registration;
            e.Value = e.Value with { Status = "Confirming" };
        }
        AccessEligibility verified;
        bool stillAdmin;
        try
        {
            verified = await policy.EvaluateAsync(registration, e.Value.ZoneId, ct);
            stillAdmin = await policy.IsActiveAdministratorAsync(adminId, ct);
        }
        catch
        {
            lock (sync)
            {
                if (e.Value.Status == "Confirming") Finish(e, "ReviewPolicyUnavailable", adminId);
            }
            throw new AccessWorkflowException(503, "policy_unavailable");
        }
        lock (sync)
        {
            Prune();
            if (e.Value.Status != "Confirming") throw new AccessWorkflowException(409, "event_expired");
            if (!stillAdmin || !verified.Eligible || verified.VehicleId != e.Value.VehicleId || verified.OwnerId != e.OwnerId)
                return Finish(e, "DeniedPolicyChanged", adminId);
            var id = verified.VehicleId!.Value;
            if (!TransitionPossible(id, e.Value.ZoneId, e.Value.Direction))
                return Finish(e, "ReviewEntryExitConflict", adminId);
            if (e.Value.Direction == "Entry") simulatedInside[id] = e.Value.ZoneId;
            else simulatedInside.Remove(id);
            return Finish(e, e.Value.Direction == "Entry" ? "EntryConfirmed" : "ExitConfirmed", adminId);
        }
    }

    private ParkingAccessEvent Finish(EventState e, string status, string adminId)
    {
        e.Registration = null;
        e.OwnerId = null;
        e.Value = e.Value with { Status = status, ReviewedAt = clock.GetUtcNow(), ReviewerId = adminId };
        return e.Value;
    }

}
