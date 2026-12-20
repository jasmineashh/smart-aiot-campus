using System.Security.Cryptography;

namespace Campus.Api.Services;

public sealed record ParkingCaptureDevice(string Id, Guid ZoneId, string Direction);
public sealed record CaptureSession(Guid SessionId, int NextSequence, int ExpiresAfterSeconds);
public sealed record AccessFrameResult(string Status, int Observations, Guid? EventId = null,
    bool GateActuationEnabled = false);
public sealed record ParkingAccessEvent(Guid Id, string DeviceId, Guid ZoneId, string Direction,
    Guid? VehicleId, string Status, DateTimeOffset CreatedAt, DateTimeOffset? ReviewedAt,
    string? ReviewerId, bool GateActuationEnabled = false);
public sealed record ParkingAccessSnapshot(ParkingAccessEvent[] Events, int SimulatedInsideCount,
    bool Persistent = false, bool GateActuationEnabled = false);

public sealed class AccessWorkflowException(int status, string code) : Exception(code)
{
    public int Status { get; } = status;
    public string Code { get; } = code;
}

// Single-process, bounded simulation. No physical presence/occupancy claim or actuation.
public sealed class ParkingAccessWorkflow(TimeProvider clock)
{
    private readonly object sync = new();
    private readonly Dictionary<string, Session> sessions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> digests = new(StringComparer.Ordinal);
    private readonly Dictionary<Guid, EventState> events = new();
    private readonly Dictionary<Guid, Guid> simulatedInside = new();
    private const int MaxDevices = 32, MaxDigests = 8192, MaxEvents = 500, MaxInside = 500;
    private const int SessionSeconds = 60, ReviewSeconds = 30, ReplaySeconds = 300;

    private sealed class Session(ParkingCaptureDevice device, long start)
    {
        public Guid Id { get; } = Guid.NewGuid();
        public ParkingCaptureDevice Device { get; } = device;
        public long Start { get; } = start;
        public long Last;
        public int Sequence, Count;
        public bool Busy, Finished;
        public string? Registration;
        public double[]? Box;
        public void Reset() { Registration = null; Box = null; Count = 0; }
    }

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
        foreach (var key in sessions.Where(kv => !kv.Value.Busy && Age(kv.Value.Start) >= SessionSeconds)
            .Select(kv => kv.Key).ToArray()) sessions.Remove(key);
        foreach (var e in events.Values)
            if ((e.Value.Status == "AwaitingReview" || e.Value.Status == "Confirming") && Age(e.Timestamp) >= ReviewSeconds)
            {
                e.Value = e.Value with { Status = "ReviewExpired" };
                e.Registration = null;
                e.OwnerId = null;
            }
    }

    public CaptureSession Open(ParkingCaptureDevice device)
    {
        lock (sync)
        {
            Prune();
            if (device.ZoneId == Guid.Empty || device.Direction is not ("Entry" or "Exit"))
                throw new AccessWorkflowException(400, "invalid_device");
            if (sessions.TryGetValue(device.Id, out var previous) && (!previous.Finished || previous.Busy))
                throw new AccessWorkflowException(409, "session_already_active");
            if (!sessions.ContainsKey(device.Id) && sessions.Count >= MaxDevices)
                throw new AccessWorkflowException(503, "session_capacity");
            var session = new Session(device, clock.GetTimestamp());
            sessions[device.Id] = session;
            return new(session.Id, 1, SessionSeconds);
        }
    }

    public async Task<AccessFrameResult> ObserveAsync(ParkingCaptureDevice device, Guid sessionId,
        int sequence, byte[] image, Func<CancellationToken, Task<LprFrame>> recognize,
        IParkingAccessPolicy policy, CancellationToken ct)
    {
        if (image.Length == 0 || image.Length > ParkingLprClient.MaxImageBytes)
            throw new AccessWorkflowException(400, "invalid_image");
        var digest = Convert.ToHexString(SHA256.HashData(image));
        Session s;
        long received;
        lock (sync)
        {
            Prune();
            if (!sessions.TryGetValue(device.Id, out var found) || found.Id != sessionId ||
                found.Device != device || found.Finished || Age(found.Start) >= SessionSeconds)
                throw new AccessWorkflowException(409, "invalid_or_expired_session");
            s = found;
            if (s.Busy) throw new AccessWorkflowException(409, "frame_in_progress");
            if (sequence != s.Sequence + 1 || sequence > 300)
            {
                s.Reset();
                throw new AccessWorkflowException(409, "invalid_sequence");
            }
            s.Sequence = sequence;
            received = clock.GetTimestamp();
            if (digests.ContainsKey(digest))
            {
                s.Reset();
                throw new AccessWorkflowException(409, "replayed_frame");
            }
            if (digests.Count >= MaxDigests)
            {
                s.Reset();
                throw new AccessWorkflowException(503, "replay_cache_capacity");
            }
            digests[digest] = received;
            s.Busy = true;
        }

        try
        {
            LprFrame frame = await recognize(ct);
            string? candidate;
            lock (sync)
            {
                if (Age(s.Start) >= SessionSeconds || Age(received) > 1)
                {
                    s.Reset();
                    return new("ReviewStaleFrame", 0);
                }
                if (frame.AuthorizationEnabled || frame.Version != 1 || frame.DetectedPlates != frame.Registrations.Length)
                {
                    s.Reset();
                    return new("ReviewMalformedFrame", 0);
                }
                if (frame.DetectedPlates != 1)
                {
                    s.Reset();
                    return new(frame.DetectedPlates == 0 ? "NoPlate" : "ReviewMultiplePlates", 0);
                }
                var plate = frame.Registrations[0];
                candidate = plate.Registration;
                if (plate.Status != "Candidate" || !plate.ValidFormat || string.IsNullOrEmpty(candidate) ||
                    LicensePlateService.NormalizePlate(candidate) != candidate ||
                    candidate.Split(' ')[0].Any(c => !"ابجدرسصطعفقلمنهوي".Contains(c)) ||
                    candidate.Split(' ')[1].Contains('0') ||
                    !double.IsFinite(plate.PlateConfidence) || !double.IsFinite(plate.MinCharacterConfidence) ||
                    plate.PlateConfidence < .8029 || plate.PlateConfidence > 1 ||
                    plate.MinCharacterConfidence < .5999 || plate.MinCharacterConfidence > 1 || !ValidBox(plate.DetectorBox))
                {
                    s.Reset();
                    return new("ReviewInvalidCandidate", 0);
                }
                if (s.Count > 0 && (clock.GetElapsedTime(s.Last, received).TotalSeconds > 1 ||
                    clock.GetElapsedTime(s.Last, received).TotalSeconds < .10 ||
                    s.Registration != candidate || IoU(s.Box!, plate.DetectorBox) < .30))
                    s.Reset();
                s.Registration = candidate;
                s.Box = plate.DetectorBox.ToArray();
                s.Last = received;
                s.Count++;
                if (s.Count < 3) return new("Collecting", s.Count);
                // One terminal evidence episode per server-issued session.
                s.Finished = true;
            }
            AccessEligibility eligibility;
            try { eligibility = await policy.EvaluateAsync(candidate!, device.ZoneId, ct); }
            catch (OperationCanceledException) { throw; }
            catch { eligibility = new("ReviewPolicyUnavailable"); }
            lock (sync)
            {
                if (Age(received) > 3 || Age(s.Start) >= SessionSeconds)
                    eligibility = new("ReviewStaleDecision");
                var result = Record(device, eligibility, candidate!);
                s.Reset();
                return result;
            }
        }
        catch
        {
            lock (sync) { s.Reset(); s.Finished = true; }
            throw;
        }
        finally { lock (sync) s.Busy = false; }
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
                simulatedInside.Count);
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
            return Finish(e, e.Value.Direction == "Entry" ? "SimulatedEntryConfirmed" : "SimulatedExitConfirmed", adminId);
        }
    }

    private ParkingAccessEvent Finish(EventState e, string status, string adminId)
    {
        e.Registration = null;
        e.OwnerId = null;
        e.Value = e.Value with { Status = status, ReviewedAt = clock.GetUtcNow(), ReviewerId = adminId };
        return e.Value;
    }

    private static bool ValidBox(double[] b) => b.Length == 4 && b.All(double.IsFinite) &&
        b.All(x => x >= 0 && x <= 4096) && b[2] > b[0] && b[3] > b[1];

    private static double IoU(double[] a, double[] b)
    {
        double intersection = Math.Max(0, Math.Min(a[2], b[2])-Math.Max(a[0], b[0])) *
            Math.Max(0, Math.Min(a[3], b[3])-Math.Max(a[1], b[1]));
        double union = (a[2]-a[0])*(a[3]-a[1])+(b[2]-b[0])*(b[3]-b[1])-intersection;
        return union > 0 ? intersection/union : 0;
    }
}
