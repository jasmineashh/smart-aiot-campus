# Step 297: real occupancy observation and experimental prediction integration

Baseline bade585. 70 Python LPR tests, 9 benchmark tests, 240 .NET tests and Step294 UI verified. Benchmark frozen at 1.6056/2.8308 percentage-point held-out MAE (30/60 minutes), external Birmingham only. AAST catalog = 500 spaces, all unknown, 0 sensor-linked. Do not generate fabricated measurements. Existing space statuses, LPR events and confirmed visits are unchanged.

## Install

Extract package and run Install_Step297.py from repo root using the selected Python venv. It verifies baseline, clean worktree and all hashes, patches only two existing files and adds new forecast files. No commit. Run the forecast tests (18 expected including prior 9) and complete .NET suite (245 expected), frontend production build. The assistant ran 9 new Python tests and checked code contracts; Windows .NET build, frontend build and actual Neon schema are still required. No frozen model retraining.

Only use original existing parking-ai/.venv (Python 3.11.9, sklearn 1.9.1 according to freeze) for inference, and .venv-yolo for LPR. Check Cairo time zone:
    python -c "from zoneinfo import ZoneInfo; print(ZoneInfo('Africa/Cairo'))"
If missing, install only tzdata in .venv:
    python -m pip install tzdata

## Database (dev branch only)

In Neon SQL Editor select dev-jasmine-parking-v2 / smart_campus_db / neondb_owner. Run the entire PARKING_FORECAST_V1.sql once. Additive transaction with guard; refuses existing schema rather than overwrite. No changes to public campus tables or EF migration history. Append-only grants SELECT/INSERT to campus_app; no update/delete. Only authorized administrator-verified fresh count rows, timestamps use database clock, actual usable capacity derived from public ParkingSpaces excluding OutOfService. Each count is a whole-zone tally of physically occupied marked spaces, not per-space sensor measurement. Administrator attestation is not independent proof; record only truthful observed counts. No backdating; one per zone per five minutes, authenticated Admin plus current active identity, CSRF, parameterized DB insert. No automatic fake/synthetic observations or sensor ingestion; coordinate real sensor mapping and quality policy with teammate later. Historical rows remain unless retention policy approved, observer identity stored as internal accountability ID, not displayed.

Use verified Parking DEV CMD (Open_Parking_Dev_CMD.py) containing the correct branch connection, not the original production CMD. Stop all existing LPR/back/front/forecast processes before relaunch. Check schema:
    dotnet run --project backend\Campus.Api\Campus.Api.csproj --no-build --no-launch-profile -- --check-parking-forecast-schema
Expected 0 observations for a new schema. Verify actual public gate GUID in that same branch:
    SELECT "Id","Code","Name" FROM public."ParkingZones" WHERE "IsActive" AND "ZoneType"='Public';
Launch:
    call parking-ai\forecast\start_parking_forecast.cmd ZONE_GUID
Replace with real GUID, e.g. previously verified P1 GUID only if unchanged. Starts frozen Python service on loopback 8766 and existing 294 LPR/backend/front stack. Generated service key inherited by backend, never print or commit. Startup helper requires branch connection in environment but user still must verify branch identity (no automatic Neon branch lookup). Backend schema maintenance exits before web host/seeders.

Open dashboard > Parking Forecast. With no real observations, expect historical count unknown and no forecasts, not zero available. Verify page displays the four database zones and benchmark results, separately labeled. In a physically observed zone, record a count only after actually verifying capacity and number of occupied usable marked spaces. If hardware not available or cannot measure real count, do not submit. No physical validation claimed just because empty-state page loads.

## Readiness and limitations

Fresh count <=10 min, valid capacity, at least one earlier count near 30 and 60 minutes (±7.5 minutes). Both targets within 08:00–16:30 Cairo local clock (benchmark hours; conservative deployment choice rather than validated campus threshold). Missing seasonal daily/weekly history uses current fraction fallback and displays missing flags. Collect genuine counts around 30-minute intervals; new count before inference is required, not simulated. Both forecasts are from the last verified observation time, bounded integer available-space estimates, not actual availability or guarantees. Benchmark MAE is not a campus uncertainty interval. Transfer not validated: do not treat as reliable until campus data supports evaluation. No claims about uninstrumented spaces. Model bytes verified against committed SHA256 before joblib load, version + feature contract checked. Never load arbitrary joblib files. UTC timestamps converted to Cairo wall-clock correctly via ZoneInfo. LPR visit count is not used as occupancy. API is local-only and separately keyed; no public network exposure.

## Final evidence

Once genuine observations are possible, record and monitor observed+predicted timestamps/values and assess forecast errors on future observed counts. Avoid submitting measurements only to populate UI. Read-only SQL:
    SELECT zone_id,count(*),max(observed_at) FROM parking_forecast.observations GROUP BY zone_id;
Only record legitimate observations on approved dev branch. Physical camera validation remains separate. No live claims until verified. User needs to run Windows .NET regression, build, and database check before committing.
