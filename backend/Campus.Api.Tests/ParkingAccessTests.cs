using Campus.Api.Services;
using Campus.Api.Controllers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using System.Net;

namespace Campus.Api.Tests;

public sealed class ParkingAccessTests
{
    private static readonly Guid VehicleId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Zone = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly ParkingCaptureDevice Entry = new("entry", Zone, "Entry");
    private static readonly ParkingCaptureDevice Exit = new("exit", Zone, "Exit");

    private sealed class Clock : TimeProvider
    {
        private long ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => ticks;
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch.AddTicks(ticks);
        public void Advance(double seconds) => ticks += (long)(seconds * TimeSpan.TicksPerSecond);
    }

    private sealed class Policy : IParkingAccessPolicy
    {
        public AccessEligibility Current = new("Eligible", VehicleId, "owner-1");
        public bool Admin = true;
        public bool Fail = false;
        public Task<AccessEligibility> EvaluateAsync(string registration, Guid zoneId, CancellationToken ct)
        {
            if (Fail) throw new InvalidOperationException("private");
            return Task.FromResult(Current);
        }
        public Task<bool> IsActiveAdministratorAsync(string userId, CancellationToken ct) => Task.FromResult(Admin);
    }

    private static LprFrame Frame(string registration = "اب 123", double[]? box = null) =>
        new(1, 1, [new LprPlate("Candidate", registration, true, box ?? [0,0,20,10], .95, .8)], 12, false);
    private static LprFrame NoPlate => new(1,0,[],12,false);

    private static VehicleAccessRecord Approved => new(VehicleId,"ا ب ١٢٣","اب 123",true,"Approved",true,true,"owner-1");

    [Fact]
    public void CanonicalApprovedVehicleEligible() =>
        Assert.Equal(new AccessEligibility("Eligible", VehicleId, "owner-1"),
            EfParkingAccessPolicy.EvaluateRecords("اب 123",true,"Public",[Approved]));

    [Theory]
    [InlineData("Pending", false)]
    [InlineData("Rejected", false)]
    [InlineData("Approved", false)]
    [InlineData("Pending", true)]
    public void ApprovalRequiresBothFields(string status, bool approved) =>
        Assert.Equal("DeniedUnapproved", EfParkingAccessPolicy.EvaluateRecords("اب 123",true,"Public",
            [Approved with { ApprovalStatus = status, Approved = approved }]).Status);

    [Fact]
    public void UnknownInactiveAndRestrictedFailClosed()
    {
        Assert.Equal("DeniedUnregistered", EfParkingAccessPolicy.EvaluateRecords("اب 123",true,"Public",[]).Status);
        Assert.Equal("DeniedInactiveZone", EfParkingAccessPolicy.EvaluateRecords("اب 123",false,"Public",[Approved]).Status);
        Assert.Equal("ReviewZonePolicy", EfParkingAccessPolicy.EvaluateRecords("اب 123",true,"Residential",[Approved]).Status);
        Assert.Equal("ReviewZonePolicy", EfParkingAccessPolicy.EvaluateRecords("اب 123",true,"Staff",[Approved]).Status);
        Assert.Equal("DeniedInactiveOrIneligibleOwner", EfParkingAccessPolicy.EvaluateRecords("اب 123",true,"Public",[Approved with { OwnerActive = false }]).Status);
        Assert.Equal("DeniedInactiveOrIneligibleOwner", EfParkingAccessPolicy.EvaluateRecords("اب 123",true,"Public",[Approved with { OwnerRoleEligible = false }]).Status);
    }

    [Fact]
    public void LegacyAndConflictsReview()
    {
        Assert.Equal("ReviewInconsistentRegistration", EfParkingAccessPolicy.EvaluateRecords("اب 123",true,"Public",
            [Approved with { NormalizedPlate = null }]).Status);
        Assert.Equal("ReviewConflictingVehicles", EfParkingAccessPolicy.EvaluateRecords("اب 123",true,"Public",
            [Approved,Approved with { Id = Guid.NewGuid(), NormalizedPlate = "اب 124" }]).Status);
        Assert.Equal("ReviewCatalogCapacity", EfParkingAccessPolicy.EvaluateRecords("اب 123",true,"Public",[Approved],true).Status);
    }

    private static async Task<AccessFrameResult> Send(ParkingAccessWorkflow workflow, Clock clock, Policy policy,
        ParkingCaptureDevice device, CaptureSession session, int seq, byte tag, LprFrame? frame = null)
    {
        clock.Advance(.2);
        return await workflow.ObserveAsync(device, session.SessionId, seq, [tag],
            _ => Task.FromResult(frame ?? Frame()), policy, default);
    }

    private static async Task<AccessFrameResult> Stable(ParkingAccessWorkflow workflow, Clock clock, Policy policy,
        ParkingCaptureDevice device, byte first)
    {
        var session = workflow.Open(device);
        Assert.Equal("Collecting", (await Send(workflow,clock,policy,device,session,1,first)).Status);
        Assert.Equal("Collecting", (await Send(workflow,clock,policy,device,session,2,(byte)(first+1))).Status);
        return await Send(workflow,clock,policy,device,session,3,(byte)(first+2));
    }

    [Fact]
    public async Task EntryExitRequiresAdminAndFreshPolicy()
    {
        var clock = new Clock(); var policy = new Policy(); var workflow = new ParkingAccessWorkflow(clock,new TestParkingAccessJournal(clock));
        var result = await Stable(workflow,clock,policy,Entry,1);
        Assert.Equal("AwaitingReview", result.Status);
        Assert.False(result.GateActuationEnabled);
        Assert.Equal(0, (await workflow.SnapshotAsync(default)).ActiveVisitCount);
        policy.Admin = false;
        Assert.Equal(401,(await Assert.ThrowsAsync<AccessWorkflowException>(() =>
            workflow.ReviewAsync(result.EventId!.Value,"admin",true,policy,default))).Status);
        policy.Admin = true;
        var entered = await workflow.ReviewAsync(result.EventId!.Value,"admin",true,policy,default);
        Assert.Equal("EntryConfirmed",entered.Status);
        Assert.False(entered.GateActuationEnabled);
        Assert.Equal(1,(await workflow.SnapshotAsync(default)).ActiveVisitCount);
        Assert.Equal(409,(await Assert.ThrowsAsync<AccessWorkflowException>(() =>
            workflow.ReviewAsync(entered.Id,"admin",true,policy,default))).Status);
        var duplicate = await Stable(workflow,clock,policy,Entry,11);
        Assert.Equal("ReviewEntryExitConflict",duplicate.Status);
        var exit = await Stable(workflow,clock,policy,Exit,21);
        Assert.Equal("AwaitingReview",exit.Status);
        Assert.Equal("ExitConfirmed",(await workflow.ReviewAsync(exit.EventId!.Value,"admin",true,policy,default)).Status);
        Assert.Equal(0,(await workflow.SnapshotAsync(default)).ActiveVisitCount);
    }

    [Fact]
    public async Task ExitWithoutEntryRequiresReview()
    {
        var clock = new Clock(); var workflow = new ParkingAccessWorkflow(clock,new TestParkingAccessJournal(clock));
        Assert.Equal("ReviewEntryExitConflict",(await Stable(workflow,clock,new Policy(),Exit,1)).Status);
    }

    [Fact]
    public async Task PolicyRevocationBeforeConfirmationDenies()
    {
        var clock = new Clock(); var policy = new Policy(); var workflow = new ParkingAccessWorkflow(clock,new TestParkingAccessJournal(clock));
        var result = await Stable(workflow,clock,policy,Entry,1);
        policy.Current = new("DeniedUnapproved");
        Assert.Equal("DeniedPolicyChanged",(await workflow.ReviewAsync(result.EventId!.Value,"admin",true,policy,default)).Status);
        Assert.Equal(0,(await workflow.SnapshotAsync(default)).ActiveVisitCount);
    }

    [Fact]
    public async Task OwnershipChangeBeforeConfirmationDenies()
    {
        var clock = new Clock(); var policy = new Policy(); var workflow = new ParkingAccessWorkflow(clock,new TestParkingAccessJournal(clock));
        var result = await Stable(workflow,clock,policy,Entry,1);
        policy.Current = new("Eligible",VehicleId,"different-owner");
        Assert.Equal("DeniedPolicyChanged",(await workflow.ReviewAsync(result.EventId!.Value,"admin",true,policy,default)).Status);
        Assert.Equal(0,(await workflow.SnapshotAsync(default)).ActiveVisitCount);
    }

    [Fact]
    public async Task ExpiredEventCannotConfirm()
    {
        var clock = new Clock(); var policy = new Policy(); var workflow = new ParkingAccessWorkflow(clock,new TestParkingAccessJournal(clock));
        var result = await Stable(workflow,clock,policy,Entry,1);
        clock.Advance(31);
        Assert.Equal(409,(await Assert.ThrowsAsync<AccessWorkflowException>(() =>
            workflow.ReviewAsync(result.EventId!.Value,"admin",true,policy,default))).Status);
        Assert.Equal("ReviewExpired",(await workflow.SnapshotAsync(default)).Events.Single().Status);
    }

    [Fact]
    public async Task PolicyUnavailableDoesNotAuthorize()
    {
        var clock = new Clock(); var policy = new Policy { Fail = true }; var workflow = new ParkingAccessWorkflow(clock,new TestParkingAccessJournal(clock));
        Assert.Equal("ReviewPolicyUnavailable",(await Stable(workflow,clock,policy,Entry,1)).Status);
        Assert.Equal(0,(await workflow.SnapshotAsync(default)).ActiveVisitCount);
    }

    [Fact]
    public async Task AdministratorRejectsWithoutChangingLedger()
    {
        var clock = new Clock(); var policy = new Policy(); var workflow = new ParkingAccessWorkflow(clock,new TestParkingAccessJournal(clock));
        var result = await Stable(workflow,clock,policy,Entry,1);
        Assert.Equal("RejectedByAdministrator",(await workflow.ReviewAsync(result.EventId!.Value,"admin",false,policy,default)).Status);
        Assert.Equal(0,(await workflow.SnapshotAsync(default)).ActiveVisitCount);
    }

    [Fact]
    public async Task RepeatedBytesAndSequenceRejected()
    {
        var clock = new Clock(); var policy = new Policy(); var workflow = new ParkingAccessWorkflow(clock,new TestParkingAccessJournal(clock));
        var session = workflow.Open(Entry);
        await Send(workflow,clock,policy,Entry,session,1,1);
        Assert.Equal("replayed_frame",(await Assert.ThrowsAsync<AccessWorkflowException>(() =>
            Send(workflow,clock,policy,Entry,session,2,1))).Code);
        Assert.Equal("invalid_sequence",(await Assert.ThrowsAsync<AccessWorkflowException>(() =>
            Send(workflow,clock,policy,Entry,session,2,2))).Code);
        Assert.Equal(1,(await Send(workflow,clock,policy,Entry,session,3,3)).Observations);
    }

    [Fact]
    public async Task SessionCannotCrossDeviceAndReplaysCrossSessions()
    {
        var clock = new Clock(); var policy = new Policy(); var workflow = new ParkingAccessWorkflow(clock,new TestParkingAccessJournal(clock));
        var session = workflow.Open(Entry);
        Assert.Equal("invalid_or_expired_session",(await Assert.ThrowsAsync<AccessWorkflowException>(() =>
            Send(workflow,clock,policy,Exit,session,1,1))).Code);
        await Send(workflow,clock,policy,Entry,session,1,1);
        clock.Advance(61);
        var next = workflow.Open(Entry);
        Assert.Equal("replayed_frame",(await Assert.ThrowsAsync<AccessWorkflowException>(() =>
            Send(workflow,clock,policy,Entry,next,1,1))).Code);
    }

    [Fact]
    public async Task InterruptedEvidenceDoesNotAccumulate()
    {
        var clock = new Clock(); var policy = new Policy(); var workflow = new ParkingAccessWorkflow(clock,new TestParkingAccessJournal(clock));
        var session = workflow.Open(Entry);
        await Send(workflow,clock,policy,Entry,session,1,1);
        Assert.Equal("NoPlate",(await Send(workflow,clock,policy,Entry,session,2,2,NoPlate)).Status);
        Assert.Equal(1,(await Send(workflow,clock,policy,Entry,session,3,3)).Observations);
        Assert.Equal(1,(await Send(workflow,clock,policy,Entry,session,4,4,Frame("اب 124"))).Observations);
        Assert.Equal(1,(await Send(workflow,clock,policy,Entry,session,5,5,Frame("اب 124",[100,0,120,10]))).Observations);
        clock.Advance(2);
        Assert.Equal(1,(await Send(workflow,clock,policy,Entry,session,6,6,Frame("اب 124",[100,0,120,10]))).Observations);
    }

    [Fact]
    public async Task StaleResultAndMultiplePlatesReview()
    {
        var clock = new Clock(); var policy = new Policy(); var workflow = new ParkingAccessWorkflow(clock,new TestParkingAccessJournal(clock));
        var session = workflow.Open(Entry);
        var r = await workflow.ObserveAsync(Entry,session.SessionId,1,[1],_ =>
        { clock.Advance(1.1); return Task.FromResult(Frame()); },policy,default);
        Assert.Equal("ReviewStaleFrame",r.Status);
        var multi = Frame() with { DetectedPlates = 2, Registrations = [Frame().Registrations[0],Frame().Registrations[0]] };
        Assert.Equal("ReviewMultiplePlates",(await Send(workflow,clock,policy,Entry,session,2,2,multi)).Status);
    }

    [Fact]
    public async Task ConcurrentFrameRejectedAndFailureClosesSession()
    {
        var clock = new Clock(); var policy = new Policy(); var workflow = new ParkingAccessWorkflow(clock,new TestParkingAccessJournal(clock));
        var session = workflow.Open(Entry);
        var pending = new TaskCompletionSource<LprFrame>(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = workflow.ObserveAsync(Entry,session.SessionId,1,[1],_ => pending.Task,policy,default);
        Assert.Equal("frame_in_progress",(await Assert.ThrowsAsync<AccessWorkflowException>(() =>
            Send(workflow,clock,policy,Entry,session,2,2))).Code);
        pending.SetException(new LprRequestException(503,"recognizer_unavailable"));
        await Assert.ThrowsAsync<LprRequestException>(() => first);
        Assert.Equal("invalid_or_expired_session",(await Assert.ThrowsAsync<AccessWorkflowException>(() =>
            Send(workflow,clock,policy,Entry,session,2,2))).Code);
    }

    [Fact]
    public void DeviceCredentialRequiredAndAdminRoleEnforced()
    {
        var secret = new string('d',64);
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?> {
            ["ParkingAccess:Enabled"]="true", ["ParkingAccess:Devices:entry:Key"]=secret,
            ["ParkingAccess:Devices:entry:ZoneId"]=Zone.ToString(),
            ["ParkingAccess:Devices:entry:Direction"]="Entry",
            ["ParkingLpr:ServiceKey"]=new string('s',64)
        }).Build();
        using var client = new HttpClient();
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Loopback;
        var clock = new Clock();
        var workflow = new ParkingAccessWorkflow(clock,new TestParkingAccessJournal(clock));
        var controller = new ParkingAccessController(workflow,new ParkingLprClient(client,config),new Policy(),config)
            { ControllerContext = new ControllerContext { HttpContext = context } };
        Assert.Equal(401,Assert.IsType<ObjectResult>(controller.Open("entry")).StatusCode);
        context.Request.Headers["X-Parking-Device-Key"]=secret;
        Assert.IsType<OkObjectResult>(controller.Open("entry"));
        context.Connection.RemoteIpAddress=IPAddress.Parse("192.0.2.1");
        Assert.Equal(403,Assert.IsType<ObjectResult>(controller.Open("entry")).StatusCode);
        Assert.Equal("Admin", typeof(ParkingAccessAdminController).GetCustomAttributes(typeof(AuthorizeAttribute),false)
            .Cast<AuthorizeAttribute>().Single().Roles);
    }
}
