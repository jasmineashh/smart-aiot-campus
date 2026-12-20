# Step 293 — Persistent parking access on PostgreSQL / Neon

Replaces the intermediate in-memory journal with PostgreSQL. Existing LPR API, frozen models, normalized approved vehicle and active owner checks, parking zones and endpoint authentication remain unchanged. Production has no memory-journal fallback. The test double is confined to the test project.

## Additive database migration

Versioned migration in Data/ParkingAccessSchema.cs; new PostgreSQL schema `parking_access`:
- `schema_version`: migration v1.
- `events`: durable access decisions, zone/direction/device, eligible vehicle GUID, timestamps, review status and reviewer. Pending canonical plate and owner ID are needed for revalidation, cleared on review/expiry. No raw image or owner name.
- `visits`: persistent operator-confirmed entry and exit, linked to event IDs; unique partial index on one open visit per vehicle. Open-visit count is not a parking-space sensor reading.
- `frame_receipts`: unique exact-frame SHA256 digests with five-minute expiry, removed on subsequent submissions; durable across process restarts.

Only new schema and tables. No alteration of public tables, no change to existing EF migration history, no seeding or synthetic records. Existing vehicle, zone and user IDs are validated using current domain policy; intentionally no foreign keys into teammates' public tables to avoid changing their delete behavior. Internal visit-to-event foreign keys are enforced. Existing deleted or deactivated entities can require operator reconciliation. Campus database schema expected public; maintenance refuses absent expected tables or unknown existing schema. Transaction advisory lock, all statements in one transaction; no drops/truncations or overwrites. Explicit maintenance mode exits before web host or seeders.

Set ASPNETCORE_ENVIRONMENT=Development for existing user secrets (do not expose them). From repository root:
```cmd
dotnet test backend\Campus.Api.Tests\Campus.Api.Tests.csproj
set "ASPNETCORE_ENVIRONMENT=Development"
dotnet run --project backend\Campus.Api\Campus.Api.csproj --no-build --no-launch-profile -- --apply-parking-access-schema
dotnet run --project backend\Campus.Api\Campus.Api.csproj --no-build --no-launch-profile -- --check-parking-access-schema
```

Apply once; rerun verifies v1 if already installed. Check prints durable event and active-visit counts, no PII. Clean schema should start empty; existing v1 records are never erased. Check and apply use the already configured CampusDatabase connection (no new credential/config needed). If schema conflict, permissions error or wrong DB, stop and resolve before trying again.

## Recognition and operator workflow

Disabled by default until Step 294 configuration and camera/admin UI. Configure ParkingAccess:Enabled, ParkingAccess:Devices:<id>:Key, ZoneId (existing GUID), Direction (Entry/Exit), ParkingLpr:ServiceKey. Distinct keys; device loopback only. Device identity bound to server-issued 60-second session; one camera per session/strict sequences. Three distinct frames, time/IoU/canonical registration checks. Exact encoded-frame replay blocked across sessions by PostgreSQL for five minutes. Capture consensus is intentionally ephemeral; restart invalidates incomplete sessions, NOT decisions/visits/replay receipts. Printed/reencoded replay is not liveness; manual review required, no physical gate actuation.

POST /api/parking/access/v1/devices/{deviceId}/sessions with X-Parking-Device-Key. POST /api/parking/access/v1/devices/{deviceId}/sessions/{sessionId}/frames/{sequence} raw PNG/JPEG, <=4MiB, known Content-Length. Stable observations are checked against current parking/Identity data; active Public zones with explicit eligible role and approved vehicle. Restricted zones remain review-only pending actual rules.

GET /api/parking/admin/access/v1/events: active Admin, latest 500 persistent events, activeVisitCount, persistent=true, gateActuationEnabled=false. History beyond recent 500 remains in database. POST /api/parking/admin/access/v1/events/{eventId}/review (Admin + existing X-CSRF-TOKEN; {"decision":"confirm"} or "reject"). Confirm is ONLY for an operator who verified a real crossing, not just a recognized plate. Same serializable database transaction rechecks current administrator/vehicle/owner/zone policy and finalizes a visit and event. Confirmation window 30s; stale/invalid/duplicate/revoked denied. Confirmed statuses EntryConfirmed and ExitConfirmed; no actual physical gate hardware integration or slot-level occupancy changes. Concurrent unique/serialization conflicts return 409; database failure never falls back to demo/in-memory journal. Exact timestamp and counts are database-backed. Entries physically confirmed by operator must be used for real visit counts, not seeded/synthetic records. Physical sensor validation and dashboard next.

## Verification and boundaries

Intermediate Step 293 tests passed 21/21 and 240/240 full suite before persistence. Updated production source compiled/tested only after user Windows commands; assistant environment lacks .NET SDK and Neon credentials. Tests use test-only journal (not registered in production), do not exercise actual PostgreSQL concurrency. Schema installation/check on real database is required; real event creation/review needs authorized real camera/operator workflow. Retention/access rules, backups, reconciliation and production device networking/liveness need coordination; no authorization-by-AI-only.
