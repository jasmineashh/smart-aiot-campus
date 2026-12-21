using System.Security.Cryptography;

namespace Campus.Api.Services;

public sealed record ParkingCaptureDevice(string Id, Guid ZoneId, string Direction);
public sealed record CaptureSession(Guid SessionId, int NextSequence, int ExpiresAfterSeconds);
public sealed record AccessFrameResult(string Status, int Observations, Guid? EventId = null,
    bool GateActuationEnabled = false);
public sealed record ParkingAccessEvent(Guid Id, string DeviceId, Guid ZoneId, string Direction,
    Guid? VehicleId, string Status, DateTimeOffset CreatedAt, DateTimeOffset? ReviewedAt,
    string? ReviewerId, bool GateActuationEnabled = false, string? PendingRegistration = null);
public sealed record ParkingZoneVisitCount(Guid ZoneId, int ActiveVisits);
public sealed record ParkingAccessSnapshot(ParkingAccessEvent[] Events, int ActiveVisitCount,
    bool Persistent = true, bool GateActuationEnabled = false, ParkingZoneVisitCount[]? ZoneVisits = null);

public sealed class AccessWorkflowException(int status, string code) : Exception(code)
{
    public int Status { get; } = status;
    public string Code { get; } = code;
}

// Capture consensus is transient; decisions, replay receipts and visits live in PostgreSQL.
public sealed class ParkingAccessWorkflow(TimeProvider clock, IParkingAccessJournal journal)
{
    private readonly object sync = new();
    private readonly Dictionary<string, Session> sessions = new(StringComparer.Ordinal);
    private const int MaxDevices = 32;
    private const int SessionSeconds = 60;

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

    private double Age(long t) => clock.GetElapsedTime(t, clock.GetTimestamp()).TotalSeconds;

    private void Prune()
    {
        foreach (var key in sessions.Where(kv => !kv.Value.Busy && Age(kv.Value.Start) >= SessionSeconds)
            .Select(kv => kv.Key).ToArray()) sessions.Remove(key);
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
            s.Busy = true;
        }

        try
        {
            if (!await journal.ReserveDigestAsync(digest, ct))
            {
                lock(sync) s.Reset();
                // Sequence is consumed; a future distinct frame can start fresh evidence.
                throw new AccessWorkflowException(409, "replayed_frame");
            }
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
                s.Reset();
            }
            return await journal.RecordAsync(device, eligibility, candidate!, ct);
        }
        catch (AccessWorkflowException e) when (e.Code == "replayed_frame")
        {
            throw;
        }
        catch
        {
            lock (sync) { s.Reset(); s.Finished = true; }
            throw;
        }
        finally { lock (sync) s.Busy = false; }
    }

    public Task<ParkingAccessSnapshot> SnapshotAsync(CancellationToken ct) => journal.SnapshotAsync(ct);

    public Task<ParkingAccessEvent> ReviewAsync(Guid eventId, string adminId, bool confirm,
        IParkingAccessPolicy policy, CancellationToken ct) => journal.ReviewAsync(eventId, adminId, confirm, policy, ct);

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
