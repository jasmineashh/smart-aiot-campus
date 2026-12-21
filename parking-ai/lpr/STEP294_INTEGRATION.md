# Step 294 — Actual parking access dashboard and camera integration

Baseline 855b97152c23a03a3471a6f364f5ceb43b7b3cae. Step 293 compiled, 240 backend tests passed, actual Neon schema v1 verified from campus_app. No fake events. New frontend reads persistent journal. No migration, model or dataset changes.

## Install and verify

Extract the Step294 package in a temporary directory and invoke its checkpoint-guarded installer. From root:
```cmd
parking-ai\.venv-yolo\Scripts\activate.bat
python -m unittest discover -s parking-ai\lpr\tests -v
dotnet test backend\Campus.Api.Tests\Campus.Api.Tests.csproj
cd frontend
npm.cmd run build
cd ..
```
Expected Python test count 70 (63 previous + 7 camera client tests). Backend 240 existing tests. The assistant ran seven new Python client tests; Windows .NET/frontend build and physical camera test are required.

## Actual configuration
Use Neon SQL Editor on smart_campus_db (read-only query):
```sql
SELECT "Id", "Code", "Name", "ZoneType"
FROM public."ParkingZones"
WHERE "IsActive" AND "ZoneType" = 'Public'
ORDER BY "Code";
```
Select the existing GUID for physically observed gate/zone (e.g. Main Gate if testing there). No invented IDs or changes to zone records. Both entry and exit device mappings use this same actual zone for a paired crossing test. Residential and Staff still need agreed access policies.

Stop any existing Python API/backend/frontend instances first to avoid port conflicts. In repository CMD, use:
```cmd
call parking-ai\lpr\scripts\start_parking_access.cmd ACTUAL_SELECTED_ZONE_GUID
```
Replace only ACTUAL_SELECTED_ZONE_GUID. The batch generates three distinct session-only keys, launches Python on 8765, ASP.NET on 5200, Vite on 5173. It disables optional demo user/parking/import seed flags; uses existing Identity and Neon configuration. The original CMD retains generated keys for camera process, never paste them or commit them. No reverse proxy/public device access. Actual backend must start successfully before opening UI. Existing application role seeding logic remains unchanged (should be read-only when roles already exist).

Visit http://127.0.0.1:5173, sign in as existing active Admin, select Parking Access. Live polling every two seconds. Dashboard shows actual persistent event history, pending recognized plate available only to active Admin while review valid, current registered plate for known historical records, zone/direction/status, active confirmed visits by zone, and database connectivity. No invented history. Latest 500 displayed; other rows persist. Visit count is not slot-level occupancy. Confirmation only after witnessed real crossing and operator verifies the vehicle; no gate hardware actuation.

## Physical camera validation
Use authorized real vehicle and corresponding actual registered approved plate (not held-out dataset or printed/replayed frame). With entry dashboard open, from SAME original CMD:
```cmd
python parking-ai\lpr\scripts\campus_parking_camera.py --device entry --camera 0
```
If no camera, choose installed camera index (e.g. 1). Use physical vehicle at configured zone; if campus access cannot be physically witnessed, do not confirm a crossing merely to create records. Camera only transmits live JPEG frames to fixed local backend; no image or plate logging. OpenCV preview shows status. Three distinct consistent recognitions trigger terminal decision. After terminal event capture pauses; use N for next vehicle only after previous one leaves the scene. Q/Esc closes camera. A single device session expires after 60s; client renews when safe. If process interrupted, wait up to 60s before reconnecting. Network/inference/database errors stop or reset evidence; no fallback.

Observe pending real event in dashboard. Confirm only actual witnessed crossing within 30s. Check durable event and active visit in Neon, then separately test actual exit using:
```cmd
python parking-ai\lpr\scripts\campus_parking_camera.py --device exit --camera 0
```
Use correct configured zone and approved real vehicle. Verify one active visit after entry and closed visit after exit; after service restart records remain. A user not approved, unknown plate, multiple/no plate, stale/replay or disconnected camera must not create confirmed visits. No physical automated gate. No test/demo records in shared Neon.

Read-only database evidence queries (no actual plate/name disclosure):
```sql
SELECT direction,status,count(*) FROM parking_access.events GROUP BY direction,status ORDER BY direction,status;
SELECT count(*) AS active_visits FROM parking_access.visits WHERE exited_at IS NULL;
SELECT count(*) AS completed_visits FROM parking_access.visits WHERE exited_at IS NOT NULL;
```
If a camera test cannot be safely performed at actual gate, report it as outstanding; backend and frontend build are not physical validation. Do not manually INSERT/UPDATE visits. Use operator-confirmed crossing workflow.

After work, stop all three processes and clear launcher environment keys or close original CMD. Do not commit any keys, credentials, dataset, weights or personal plate screenshots. The local server's existing 30-second review and one-second frame timing limits remain unchanged; if Neon latency causes stale frames, measure and inspect without relaxing the security controls blindly.
