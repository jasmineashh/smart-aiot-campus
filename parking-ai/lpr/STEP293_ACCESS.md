# Step 293 — Secure access decision and simulated entry/exit workflow
Baseline e3145e3e23db683bf7252d1c8ae5d119f6fae507. Step 292: 63 Python tests, 219 ASP.NET tests, real synthetic model API smoke 102.18 ms and real isolated ASP.NET route smoke passed. No physical camera evaluation yet.

## Security boundary and API

Disabled by default (ParkingAccess:Enabled=false). Local-only, no reverse proxy or deployment over network. Configure one distinct strong key per camera/gate identity:
- ParkingAccess:Devices:<id>:Key (32–256 printable ASCII characters, distinct from each other and Step 292/service/biometric keys).
- ParkingAccess:Devices:<id>:ZoneId (existing ParkingZone GUID, not fabricated).
- ParkingAccess:Devices:<id>:Direction (Entry or Exit, provisioned server-side).
- ParkingLpr:ServiceKey (previous Python API key).
- Device IDs: 1–40 ASCII alphanumeric/hyphen characters. At most 32 devices.
- Device cannot submit a plate, approval, user ID, zone, direction, confidence, timestamp or verification decision in request body. Configuration changes invalidate mismatched sessions. No cookie-based device access.
- POST /api/parking/access/v1/devices/{deviceId}/sessions with X-Parking-Device-Key, no body. Returns sessionId, nextSequence=1, expiresAfterSeconds=60.
- POST /api/parking/access/v1/devices/{deviceId}/sessions/{sessionId}/frames/{sequence} with same key, raw JPEG or PNG bytes (4 MiB max, exact Content-Length, no compression). Reuses the Step 292 trusted bounded LPR client, no changes to models.
- Single active session per device; strictly incremental sequence, one in-flight observation, at most 300 sequence values. 60s session lifetime. After failed inference session closes; after stable terminal result start new session. Replayed or wrong-sequence frame resets evidence. Replay detection SHA256 of exact encoded bytes, across devices/sessions for 5 min, 8192-entry cap, fails closed at capacity.
- Monotonic server receipt time (after bounded upload), three distinct observations, 0.1–1.0s inter-frame gap, detector box IoU >=0.30, same canonical registration. Reject slow inference (>1s), stale stable policy response (>3s from receipt), absent/ambiguous/invalid candidates and inconsistent spatial evidence. Candidate-only frame responses are insufficient.
- Result: status, observations, eventId (only terminal stable decision creates event), gateActuationEnabled=false. Device response omits plate/owner information.
- Exact-byte replay cache cannot establish liveness. Re-encoded or filmed printed plates, compromised device, replay after timeout/restart, untrusted network traffic and private key theft require additional controls. No automated authorization or actuation.

## Existing database policy (read-only)
Read zone, vehicle and owner/role. Public active zones only for this prototype. Residential/Staff zones require explicit policy agreement (ReviewZonePolicy); biometrics AccessRules are not parking rules. Independent exact canonical plate matching, validate both stored normalization and display plate; both IsApproved and ApprovalStatus=Approved, active owner with Student/Professor/Staff role. Scan bounded catalog (max 5000 records) to detect conflicting legacy aliases; bigger catalog fails closed pending indexed data-quality migration. No new migrations, writes, schema changes or startup seeding in tests. No capacity inference or parking-space status updates.

## Admin review and simulated ledger
- GET /api/parking/admin/access/v1/events: active Admin cookie, active role verified against current policy; returns event IDs, zones, device IDs, direction, status, vehicle GUID when eligible, timestamps, reviewer IDs, simulatedInsideCount, persistent=false, gateActuationEnabled=false.
- POST /api/parking/admin/access/v1/events/{eventId}/review: active Admin role plus existing X-CSRF-TOKEN, JSON {"decision":"confirm"} or {"decision":"reject"}. Only AwaitingReview events may be reviewed; 30-second review validity; re-read current eligibility and same vehicle and owner identity and admin status at confirmation. Race-safe single-process confirmation, no repeated review. Approval revocation, inactive/ineligible current owner or changed vehicle/owner ID fails closed; no physical gate.
- State transition only on explicit simulated confirmation: Entry requires no active simulated entry, Exit requires matching active zone entry. Unknown exit, duplicate entry and conflicting pending event are review-only. Initial ledger empty; max 500 simulated active vehicles (engineering bound, not measured campus occupancy). No automatic exit gate denial or grant is sent to hardware. All outcomes simulated. Admin and device keys remain separate.
- Event history bounded to 500, terminal records evicted when needed. Only stable decision events recorded, not every frame. In-memory only; restart clears sessions, replay cache, simulated ledger and history. No claims of durable audit/physical occupancy. Event IDs and eligible vehicle GUIDs avoid copying plates or names; registration retained only for pending review and removed after resolution/expiry. Existing vehicle/zone records unchanged.
- Before production deployment coordinate persisted events, device provisioning/TLS, gate hardware safety/physical override, confirmed vehicle crossing sensors, durable replay protection and trusted zone/residency rules with team. Physical camera integration and dashboard next in Step 294.

## Verification
From repository root:
```cmd
dotnet test backend\Campus.Api.Tests\Campus.Api.Tests.csproj --filter "FullyQualifiedName~ParkingAccessTests|FullyQualifiedName~ParkingAccessRouteTests"
dotnet test backend\Campus.Api.Tests\Campus.Api.Tests.csproj
```
New tests use pure policy records, mock recognition/policy and isolated actual Kestrel routes with fake test authentication (test assembly only); no Campus.Api Program launch or shared Neon.
.NET SDK not available in assistant workspace; local Windows compilation and tests required. Camera and real gate tests deliberately deferred. No Python changes, so previous 63 Python tests remain the checkpoint; can rerun after integration if desired.
