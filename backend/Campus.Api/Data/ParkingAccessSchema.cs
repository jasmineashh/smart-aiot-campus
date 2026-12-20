using Npgsql;

namespace Campus.Api.Data;

// Independent additive PostgreSQL migration. Does not use or change the campus EF migration history.
public static class ParkingAccessSchema
{
    public const string Sql = """
        CREATE SCHEMA parking_access;
        CREATE TABLE parking_access.schema_version (
            version integer PRIMARY KEY CHECK (version = 1),
            applied_at timestamptz NOT NULL DEFAULT now()
        );
        CREATE TABLE parking_access.events (
            id uuid PRIMARY KEY,
            device_id varchar(40) NOT NULL,
            zone_id uuid NOT NULL,
            direction varchar(5) NOT NULL CHECK (direction IN ('Entry','Exit')),
            vehicle_id uuid NULL,
            status varchar(64) NOT NULL,
            created_at timestamptz NOT NULL,
            review_until timestamptz NOT NULL,
            reviewed_at timestamptz NULL,
            reviewer_id text NULL,
            pending_registration varchar(30) NULL,
            pending_owner_id text NULL,
            CHECK ((status = 'AwaitingReview') = (pending_registration IS NOT NULL AND pending_owner_id IS NOT NULL)),
            CHECK (status <> 'AwaitingReview' OR vehicle_id IS NOT NULL)
        );
        CREATE INDEX ix_access_events_created ON parking_access.events (created_at DESC);
        CREATE UNIQUE INDEX ux_access_pending_vehicle ON parking_access.events (vehicle_id)
            WHERE status = 'AwaitingReview';
        CREATE TABLE parking_access.visits (
            id uuid PRIMARY KEY,
            vehicle_id uuid NOT NULL,
            zone_id uuid NOT NULL,
            entry_event_id uuid NOT NULL UNIQUE REFERENCES parking_access.events(id),
            entered_at timestamptz NOT NULL,
            exit_event_id uuid NULL UNIQUE REFERENCES parking_access.events(id),
            exited_at timestamptz NULL,
            CHECK ((exit_event_id IS NULL) = (exited_at IS NULL)),
            CHECK (exited_at IS NULL OR exited_at >= entered_at)
        );
        CREATE UNIQUE INDEX ux_access_open_visit ON parking_access.visits (vehicle_id) WHERE exited_at IS NULL;
        CREATE INDEX ix_access_visit_zone ON parking_access.visits(zone_id) WHERE exited_at IS NULL;
        CREATE TABLE parking_access.frame_receipts (
            digest char(64) PRIMARY KEY,
            expires_at timestamptz NOT NULL
        );
        CREATE INDEX ix_access_frame_expiry ON parking_access.frame_receipts(expires_at);
        INSERT INTO parking_access.schema_version(version) VALUES (1);
        """;

    public static async Task RunAsync(string connectionString, bool apply)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var tx = await connection.BeginTransactionAsync();
        // Named transaction advisory lock prevents simultaneous schema installers.
        await using (var guard = new NpgsqlCommand("SELECT pg_advisory_xact_lock(293, 1)", connection, tx))
            await guard.ExecuteNonQueryAsync();
        await using var exists = new NpgsqlCommand("""
            SELECT EXISTS(SELECT 1 FROM pg_namespace WHERE nspname='parking_access'),
                   to_regclass('public."Vehicles"') IS NOT NULL,
                   to_regclass('public."ParkingZones"') IS NOT NULL,
                   to_regclass('public."AspNetUsers"') IS NOT NULL
            """,connection,tx);
        bool schema, vehicles, zones, users;
        await using (var reader = await exists.ExecuteReaderAsync())
        {
            await reader.ReadAsync();
            schema=reader.GetBoolean(0); vehicles=reader.GetBoolean(1);
            zones=reader.GetBoolean(2); users=reader.GetBoolean(3);
        }
        if (!vehicles || !zones || !users)
            throw new InvalidOperationException("Expected campus parking/identity tables not found; no migration applied.");
        if (!schema)
        {
            if (!apply)
                throw new InvalidOperationException("Parking access schema is not installed.");
            await using var create = new NpgsqlCommand(Sql, connection, tx);
            await create.ExecuteNonQueryAsync();
        }
        await using var verify = new NpgsqlCommand("""
            SELECT (SELECT count(*) FROM parking_access.schema_version WHERE version=1)=1,
                   to_regclass('parking_access.events') IS NOT NULL,
                   to_regclass('parking_access.visits') IS NOT NULL,
                   to_regclass('parking_access.frame_receipts') IS NOT NULL,
                   to_regclass('parking_access.ux_access_open_visit') IS NOT NULL,
                   to_regclass('parking_access.ux_access_pending_vehicle') IS NOT NULL
            """,connection,tx);
        await using (var reader = await verify.ExecuteReaderAsync())
        {
            await reader.ReadAsync();
            for(int i=0;i<6;i++)
                if(!reader.GetBoolean(i)) throw new InvalidOperationException("Parking access schema verification failed.");
        }
        await using var count = new NpgsqlCommand(
            "SELECT (SELECT count(*) FROM parking_access.events), (SELECT count(*) FROM parking_access.visits WHERE exited_at IS NULL)",
            connection, tx);
        long eventCount, activeVisits;
        await using(var reader = await count.ExecuteReaderAsync())
        {
            await reader.ReadAsync();
            eventCount=reader.GetInt64(0); activeVisits=reader.GetInt64(1);
        }
        await tx.CommitAsync();
        Console.WriteLine($"Persistent events: {eventCount}; active confirmed visits: {activeVisits}");
        Console.WriteLine(apply ? "PASS: parking access database migration v1 installed/verified." :
            "PASS: parking access database schema v1 verified.");
        Console.WriteLine("Existing campus tables and EF migration history untouched.");
    }
}
