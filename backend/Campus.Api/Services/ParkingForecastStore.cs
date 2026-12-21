using System.Data;
using Npgsql;

namespace Campus.Api.Services;

public sealed record ForecastObservation(DateTimeOffset ObservedAt,int Capacity,int Occupied);
public sealed record ForecastZone(Guid Id,string Code,string Name,int Capacity,ForecastObservation? Latest,long ObservationCount);
public sealed record ForecastCountRequest(int? Capacity,int? Occupied,bool Verified);
public sealed class ForecastException(int status,string code) : Exception(code)
{
    public int Status { get; } = status;
    public string Code { get; } = code;
}

public interface IParkingForecastStore
{
    Task<IReadOnlyList<ForecastZone>> ZonesAsync(CancellationToken ct);
    Task<IReadOnlyList<ForecastObservation>> HistoryAsync(Guid zone,CancellationToken ct);
    Task<ForecastObservation> RecordAsync(Guid zone,string administrator,ForecastCountRequest count,CancellationToken ct);
}

public sealed class PostgresParkingForecastStore(IConfiguration configuration) : IParkingForecastStore
{
    private string ConnectionString => configuration.GetConnectionString("CampusDatabase") ??
        throw new ForecastException(503,"database_not_configured");

    private async Task<NpgsqlConnection> Open(CancellationToken ct)
    {
        var conn=new NpgsqlConnection(ConnectionString);
        try { await conn.OpenAsync(ct); return conn; }
        catch { await conn.DisposeAsync(); throw; }
    }

    private static NpgsqlCommand Cmd(NpgsqlConnection c,NpgsqlTransaction? tx,string sql,
        params (string Name,object Value)[] args)
    {
        var cmd=new NpgsqlCommand(sql,c,tx){CommandTimeout=10};
        foreach(var (name,value) in args) cmd.Parameters.AddWithValue(name,value);
        return cmd;
    }

    private static ForecastObservation ReadObservation(NpgsqlDataReader r,int start=0) =>
        new(r.GetFieldValue<DateTimeOffset>(start),r.GetInt32(start+1),r.GetInt32(start+2));

    public async Task<IReadOnlyList<ForecastZone>> ZonesAsync(CancellationToken ct)
    {
        await using var conn=await Open(ct);
        await using var cmd=Cmd(conn,null,"""
            SELECT z."Id",z."Code",z."Name",
                (SELECT count(*)::int FROM public."ParkingSpaces" s WHERE s."ParkingZoneId"=z."Id" AND s."Status"<>'OutOfService'),
                latest.observed_at,latest.capacity,latest.occupied,
                (SELECT count(*) FROM parking_forecast.observations o WHERE o.zone_id=z."Id")
            FROM public."ParkingZones" z
            LEFT JOIN LATERAL (
                SELECT observed_at,capacity,occupied FROM parking_forecast.observations
                WHERE zone_id=z."Id" ORDER BY observed_at DESC LIMIT 1
            ) latest ON true WHERE z."IsActive" ORDER BY z."Code",z."Id"
            """);
        var zones=new List<ForecastZone>();
        await using var r=await cmd.ExecuteReaderAsync(ct);
        while(await r.ReadAsync(ct))
            zones.Add(new(r.GetGuid(0),r.GetString(1),r.GetString(2),r.GetInt32(3),
                r.IsDBNull(4)?null:ReadObservation(r,4),r.GetInt64(7)));
        return zones;
    }

    public async Task<IReadOnlyList<ForecastObservation>> HistoryAsync(Guid zone,CancellationToken ct)
    {
        await using var conn=await Open(ct);
        await using var cmd=Cmd(conn,null,"""
            SELECT observed_at,capacity,occupied FROM parking_forecast.observations
            WHERE zone_id=@zone AND observed_at>=now()-interval '8 days'
            ORDER BY observed_at DESC LIMIT 2500
            """,("zone",zone));
        var rows=new List<ForecastObservation>();
        await using var r=await cmd.ExecuteReaderAsync(ct);
        while(await r.ReadAsync(ct)) rows.Add(ReadObservation(r));
        rows.Reverse();
        return rows;
    }

    public static bool ValidCount(ForecastCountRequest count) =>
        count.Verified && count.Capacity is int capacity && capacity>0 &&
        count.Occupied is int occupied && occupied>=0 && occupied<=capacity;

    public async Task<ForecastObservation> RecordAsync(Guid zone,string administrator,ForecastCountRequest count,CancellationToken ct)
    {
        if(!ValidCount(count)) throw new ForecastException(400,"invalid_verified_count");
        await using var conn=await Open(ct);
        await using var tx=await conn.BeginTransactionAsync(IsolationLevel.ReadCommitted,ct);
        // Serialize observations for this zone without changing campus tables.
        await using(var cmd=Cmd(conn,tx,"SELECT pg_advisory_xact_lock(hashtextextended(CAST(@zone AS text),297))",("zone",zone)))
            await cmd.ExecuteNonQueryAsync(ct);
        await using(var cmd=Cmd(conn,tx,"""
            SELECT EXISTS(SELECT 1 FROM public."AspNetUsers" u
              JOIN public."AspNetUserRoles" ur ON ur."UserId"=u."Id"
              JOIN public."AspNetRoles" r ON r."Id"=ur."RoleId"
              WHERE u."Id"=@admin AND u."IsActive" AND r."NormalizedName"='ADMIN')
            """,("admin",administrator)))
            if(await cmd.ExecuteScalarAsync(ct) is not true) throw new ForecastException(403,"administrator_inactive");

        // Server derives capacity from actual catalog, not a client or hardcoded campus plan.
        await using(var cmd=Cmd(conn,tx,"""
            SELECT (SELECT count(*)::int FROM public."ParkingSpaces" s WHERE s."ParkingZoneId"=z."Id" AND s."Status"<>'OutOfService')
            FROM public."ParkingZones" z WHERE z."Id"=@zone AND z."IsActive"
            """,("zone",zone)))
        {
            var value=await cmd.ExecuteScalarAsync(ct);
            if(value is not int capacity) throw new ForecastException(404,"zone_not_found");
            if(capacity!=count.Capacity) throw new ForecastException(409,"capacity_changed");
        }
        await using(var cmd=Cmd(conn,tx,"""
            SELECT EXISTS(SELECT 1 FROM parking_forecast.observations WHERE zone_id=@zone AND observed_at>clock_timestamp()-interval '5 minutes')
            """,("zone",zone)))
            if(await cmd.ExecuteScalarAsync(ct) is true) throw new ForecastException(409,"observation_too_soon");
        ForecastObservation observation;
        await using(var cmd=Cmd(conn,tx,"""
            INSERT INTO parking_forecast.observations(id,zone_id,observed_at,capacity,occupied,source,observer_id)
            VALUES(@id,@zone,clock_timestamp(),@capacity,@occupied,'AdminVerifiedCount',@admin)
            RETURNING observed_at,capacity,occupied
            """,("id",Guid.NewGuid()),("zone",zone),("capacity",count.Capacity!.Value),("occupied",count.Occupied!.Value),("admin",administrator)))
        await using(var r=await cmd.ExecuteReaderAsync(ct))
        {
            if(!await r.ReadAsync(ct)) throw new ForecastException(503,"insert_unconfirmed");
            observation=ReadObservation(r);
        }
        await tx.CommitAsync(ct);
        return observation;
    }

    public static async Task CheckSchemaAsync(string connectionString,CancellationToken ct=default)
    {
        await using var conn=new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct);
        await using var cmd=Cmd(conn,null,"""
            SELECT (SELECT count(*) FROM parking_forecast.schema_version WHERE version=1),
                (SELECT count(*) FROM parking_forecast.observations),
                (has_table_privilege(current_user,'parking_forecast.observations','SELECT') AND has_table_privilege(current_user,'parking_forecast.observations','INSERT'))
            """);
        await using var r=await cmd.ExecuteReaderAsync(ct);
        if(!await r.ReadAsync(ct) || r.GetInt64(0)!=1 || !r.GetBoolean(2))
            throw new InvalidOperationException("Parking forecast schema v1 verification failed.");
        Console.WriteLine($"Persistent occupancy observations: {r.GetInt64(1)}");
        Console.WriteLine("PASS: parking forecast schema v1 verified. Existing campus tables untouched.");
    }
}
