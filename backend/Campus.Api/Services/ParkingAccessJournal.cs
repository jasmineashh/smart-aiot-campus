using Campus.Api.Data;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;
using System.Data;

namespace Campus.Api.Services;

public interface IParkingAccessJournal
{
    Task<bool> ReserveDigestAsync(string digest, CancellationToken ct);
    Task<AccessFrameResult> RecordAsync(ParkingCaptureDevice device, AccessEligibility eligibility,
        string candidate, CancellationToken ct);
    Task<ParkingAccessSnapshot> SnapshotAsync(CancellationToken ct);
    Task<ParkingAccessEvent> ReviewAsync(Guid eventId, string adminId, bool confirm,
        IParkingAccessPolicy policy, CancellationToken ct);
}

// Scoped operations use PostgreSQL as the authoritative journal. No fallback to memory on DB errors.
public sealed class PostgresParkingAccessJournal(IConfiguration config) : IParkingAccessJournal
{
    private string ConnectionString => config.GetConnectionString("CampusDatabase") ??
        throw new AccessWorkflowException(503,"database_not_configured");

    private static NpgsqlCommand Cmd(NpgsqlConnection conn, NpgsqlTransaction? tx, string sql,
        params (string Name, NpgsqlDbType Type, object? Value)[] parameters)
    {
        var cmd = new NpgsqlCommand(sql,conn,tx) { CommandTimeout = 5 };
        foreach (var p in parameters) cmd.Parameters.Add(p.Name,p.Type).Value=p.Value??DBNull.Value;
        return cmd;
    }

    private static async Task<T> Guard<T>(Func<Task<T>> run)
    {
        try { return await run(); }
        catch (PostgresException e) when (e.SqlState is "40001" or "23505" or "40P01")
        { throw new AccessWorkflowException(409,"concurrent_access_change"); }
        catch (NpgsqlException) { throw new AccessWorkflowException(503,"parking_database_unavailable"); }
        catch (TimeoutException) { throw new AccessWorkflowException(503,"parking_database_timeout"); }
    }

    private async Task<NpgsqlConnection> Open(CancellationToken ct)
    {
        var conn=new NpgsqlConnection(ConnectionString);
        try { await conn.OpenAsync(ct); return conn; }
        catch { await conn.DisposeAsync(); throw; }
    }

    public Task<bool> ReserveDigestAsync(string digest,CancellationToken ct) => Guard(async () =>
    {
        await using var conn=await Open(ct);
        await using var tx=await conn.BeginTransactionAsync(ct);
        await using (var clean=Cmd(conn,tx,"DELETE FROM parking_access.frame_receipts WHERE expires_at <= now()"))
            await clean.ExecuteNonQueryAsync(ct);
        await using var insert=Cmd(conn,tx,"""
            INSERT INTO parking_access.frame_receipts(digest,expires_at) VALUES(@digest,now()+interval '5 minutes')
            ON CONFLICT(digest) DO NOTHING RETURNING digest
            """,("digest",NpgsqlDbType.Char,digest));
        bool inserted=await insert.ExecuteScalarAsync(ct) is not null;
        await tx.CommitAsync(ct);
        return inserted;
    });

    private static async Task Expire(NpgsqlConnection conn,NpgsqlTransaction tx,CancellationToken ct)
    {
        await using var cmd=Cmd(conn,tx,"""
            UPDATE parking_access.events SET status='ReviewExpired',pending_registration=NULL,pending_owner_id=NULL
            WHERE status='AwaitingReview' AND review_until<=now()
            """);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static async Task<bool> TransitionPossible(NpgsqlConnection conn,NpgsqlTransaction tx,
        Guid vehicle,Guid zone,string direction,CancellationToken ct)
    {
        await using var cmd=Cmd(conn,tx,"SELECT zone_id FROM parking_access.visits WHERE vehicle_id=@vehicle AND exited_at IS NULL",
            ("vehicle",NpgsqlDbType.Uuid,vehicle));
        var value=await cmd.ExecuteScalarAsync(ct);
        return direction=="Entry" ? value is null : value is Guid g && g==zone;
    }

    public Task<AccessFrameResult> RecordAsync(ParkingCaptureDevice device,AccessEligibility eligibility,
        string candidate,CancellationToken ct) => Guard(async () =>
    {
        await using var conn=await Open(ct);
        await using var tx=await conn.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        await Expire(conn,tx,ct);
        string status=eligibility.Eligible?"AwaitingReview":eligibility.Status;
        if (eligibility.Eligible)
        {
            await using var pending=Cmd(conn,tx,"SELECT EXISTS(SELECT 1 FROM parking_access.events WHERE vehicle_id=@v AND status='AwaitingReview')",
                ("v",NpgsqlDbType.Uuid,eligibility.VehicleId));
            if ((bool)(await pending.ExecuteScalarAsync(ct))!) status="ReviewDuplicatePending";
            else if (!await TransitionPossible(conn,tx,eligibility.VehicleId!.Value,device.ZoneId,device.Direction,ct))
                status="ReviewEntryExitConflict";
        }
        Guid id=Guid.NewGuid();
        await using var insert=Cmd(conn,tx,"""
            INSERT INTO parking_access.events(id,device_id,zone_id,direction,vehicle_id,status,created_at,review_until,pending_registration,pending_owner_id)
            VALUES(@id,@device,@zone,@direction,@vehicle,@status,now(),now()+interval '30 seconds',@registration,@owner)
            """,("id",NpgsqlDbType.Uuid,id),("device",NpgsqlDbType.Varchar,device.Id),
            ("zone",NpgsqlDbType.Uuid,device.ZoneId),("direction",NpgsqlDbType.Varchar,device.Direction),
            ("vehicle",NpgsqlDbType.Uuid,eligibility.VehicleId),("status",NpgsqlDbType.Varchar,status),
            ("registration",NpgsqlDbType.Varchar,status=="AwaitingReview"?candidate:null),
            ("owner",NpgsqlDbType.Text,status=="AwaitingReview"?eligibility.OwnerId:null));
        await insert.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
        return new AccessFrameResult(status,3,id);
    });

    private static ParkingAccessEvent ReadEvent(NpgsqlDataReader r) => new(r.GetGuid(0),r.GetString(1),r.GetGuid(2),
        r.GetString(3),r.IsDBNull(4)?null:r.GetGuid(4),r.GetString(5),
        r.GetFieldValue<DateTimeOffset>(6),r.IsDBNull(7)?null:r.GetFieldValue<DateTimeOffset>(7),
        r.IsDBNull(8)?null:r.GetString(8));

    public Task<ParkingAccessSnapshot> SnapshotAsync(CancellationToken ct) => Guard(async () =>
    {
        await using var conn=await Open(ct);
        await using var tx=await conn.BeginTransactionAsync(IsolationLevel.RepeatableRead,ct);
        var events=new List<ParkingAccessEvent>();
        await using (var cmd=Cmd(conn,tx,"""
            SELECT id,device_id,zone_id,direction,vehicle_id,
              CASE WHEN status='AwaitingReview' AND review_until<=now() THEN 'ReviewExpired' ELSE status END,
              created_at,reviewed_at,reviewer_id,
              CASE WHEN status='AwaitingReview' AND review_until>now() THEN pending_registration ELSE NULL END
            FROM parking_access.events ORDER BY created_at DESC,id DESC LIMIT 500
            """))
        await using (var r=await cmd.ExecuteReaderAsync(ct))
            while(await r.ReadAsync(ct)) events.Add(ReadEvent(r) with { PendingRegistration = r.IsDBNull(9) ? null : r.GetString(9) });
        var zones = new List<ParkingZoneVisitCount>();
        await using (var count=Cmd(conn,tx,"SELECT zone_id,count(*) FROM parking_access.visits WHERE exited_at IS NULL GROUP BY zone_id ORDER BY zone_id"))
        await using (var r=await count.ExecuteReaderAsync(ct))
            while(await r.ReadAsync(ct)) zones.Add(new(r.GetGuid(0),Convert.ToInt32(r.GetInt64(1))));
        int inside = zones.Sum(z => z.ActiveVisits);
        await tx.CommitAsync(ct);
        return new ParkingAccessSnapshot(events.ToArray(),inside,true,false,zones.ToArray());
    });

    public Task<ParkingAccessEvent> ReviewAsync(Guid eventId,string adminId,bool confirm,
        IParkingAccessPolicy policy,CancellationToken ct) => Guard(async () =>
    {
        await using var conn=await Open(ct);
        await using var tx=await conn.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        // Use the same database transaction for current campus policy reads and writes to the access journal.
        await using var db=new CampusDbContext(new DbContextOptionsBuilder<CampusDbContext>().UseNpgsql(conn).Options);
        await db.Database.UseTransactionAsync(tx,ct);
        var currentPolicy=new EfParkingAccessPolicy(db);
        if (!await currentPolicy.IsActiveAdministratorAsync(adminId,ct))
            throw new AccessWorkflowException(401,"administrator_required");
        await Expire(conn,tx,ct);
        ParkingAccessEvent e;
        string? registration,owner;
        await using(var find=Cmd(conn,tx,"""
            SELECT id,device_id,zone_id,direction,vehicle_id,status,created_at,reviewed_at,reviewer_id,pending_registration,pending_owner_id
            FROM parking_access.events WHERE id=@id FOR UPDATE
            """,("id",NpgsqlDbType.Uuid,eventId)))
        await using(var r=await find.ExecuteReaderAsync(ct))
        {
            if(!await r.ReadAsync(ct)) throw new AccessWorkflowException(404,"event_not_found");
            e=ReadEvent(r); registration=r.IsDBNull(9)?null:r.GetString(9); owner=r.IsDBNull(10)?null:r.GetString(10);
        }
        if(e.Status!="AwaitingReview" || registration is null || owner is null || e.VehicleId is null)
        {
            await tx.CommitAsync(ct);
            throw new AccessWorkflowException(409,"event_not_reviewable");
        }
        string status="RejectedByAdministrator";
        if(confirm)
        {
            var verified=await currentPolicy.EvaluateAsync(registration,e.ZoneId,ct);
            if(!verified.Eligible || verified.VehicleId!=e.VehicleId || verified.OwnerId!=owner)
                status="DeniedPolicyChanged";
            else if(!await TransitionPossible(conn,tx,e.VehicleId.Value,e.ZoneId,e.Direction,ct))
                status="ReviewEntryExitConflict";
            else
            {
                // Verify review has not expired during policy lookup (wall clock, not transaction start).
                await using var fresh=Cmd(conn,tx,"SELECT review_until>clock_timestamp() FROM parking_access.events WHERE id=@id",
                    ("id",NpgsqlDbType.Uuid,eventId));
                if(!(bool)(await fresh.ExecuteScalarAsync(ct))!) status="ReviewExpired";
                else if(e.Direction=="Entry")
                {
                    await using var entry=Cmd(conn,tx,"""
                        INSERT INTO parking_access.visits(id,vehicle_id,zone_id,entry_event_id,entered_at)
                        VALUES(@visit,@vehicle,@zone,@event,clock_timestamp())
                        """,("visit",NpgsqlDbType.Uuid,Guid.NewGuid()),("vehicle",NpgsqlDbType.Uuid,e.VehicleId),
                        ("zone",NpgsqlDbType.Uuid,e.ZoneId),("event",NpgsqlDbType.Uuid,eventId));
                    await entry.ExecuteNonQueryAsync(ct);
                    status="EntryConfirmed";
                }
                else
                {
                    await using var exit=Cmd(conn,tx,"""
                        UPDATE parking_access.visits SET exit_event_id=@event,exited_at=clock_timestamp()
                        WHERE vehicle_id=@vehicle AND zone_id=@zone AND exited_at IS NULL
                        """,("event",NpgsqlDbType.Uuid,eventId),("vehicle",NpgsqlDbType.Uuid,e.VehicleId),
                        ("zone",NpgsqlDbType.Uuid,e.ZoneId));
                    if(await exit.ExecuteNonQueryAsync(ct)!=1) throw new AccessWorkflowException(409,"concurrent_access_change");
                    status="ExitConfirmed";
                }
            }
        }
        await using var update=Cmd(conn,tx,"""
            UPDATE parking_access.events SET status=@status,reviewed_at=clock_timestamp(),
                reviewer_id=@admin,pending_registration=NULL,pending_owner_id=NULL WHERE id=@id RETURNING reviewed_at
            """,("status",NpgsqlDbType.Varchar,status),("admin",NpgsqlDbType.Text,adminId),("id",NpgsqlDbType.Uuid,eventId));
        var reviewed=(DateTime)(await update.ExecuteScalarAsync(ct))!;
        await tx.CommitAsync(ct);
        return e with {Status=status,ReviewedAt=new DateTimeOffset(reviewed),ReviewerId=adminId};
    });
}
