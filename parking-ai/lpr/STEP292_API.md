# Step 292 — Local LPR API / ASP.NET bridge

Baseline: feature/jasmine-parking-v2 at 54c5407ee5ab15efe57cd794930a2ea950368e7a.
No weights, training settings, database, schemas, other subsystems or Step 291 files changed.

## Contract

Python: POST http://127.0.0.1:8765/v1/recognize
- Header X-Lpr-Service-Key; secret in LPR_SERVICE_KEY (32–256 printable non-space ASCII).
- Raw JPEG or PNG bytes, Content-Type image/jpeg or image/png, known Content-Length.
- 4 MiB encoded limit, 4096 maximum dimension and 4,000,000 pixel limit; actual format verified before decode.
- One model instance loaded, checksums checked and warmed up before listening. One concurrent inference, four admitted HTTP connections, bounded listen backlog. Request body 3 second deadline; results taking longer than 3 seconds from body start are discarded (504). Native inference cannot be interrupted safely in-process; an indefinitely stalled worker requires restarting the local service. Do not expose this development HTTP server to a network.
- GET /v1/health requires same key. Ready means models loaded and warmed, not that a new inference will succeed immediately.
- Response: version (1), detectedPlates (0–20), registrations array, latencyMs (engine inference), authorizationEnabled (always false). Rows carry status, registration (canonical only for Candidate, otherwise null), validFormat, detectorBox [x1,y1,x2,y2], plateConfidence, minCharacterConfidence.
- Statuses: Candidate, InvalidFormat, UnsupportedCharacter, NoCharacters, InvalidCrop; no plate is an empty array.
- Only raw-image requests; no remote URLs, filenames, training or database.
- Errors are generic. No image, key or plate logging.

ASP.NET: POST /api/parking/lpr/v1/recognize, same raw image contract.
- Disabled by default. Enable only when configured with ParkingLpr:Enabled=true, ParkingLpr:ClientKey and ParkingLpr:ServiceKey (different values). Equivalent CMD environment variables: ParkingLpr__Enabled, ParkingLpr__ClientKey, ParkingLpr__ServiceKey.
- Separate X-Lpr-Client-Key required for ingress, loopback only, no cookie authentication or CSRF dependency for this machine-only raw upload endpoint. Never expose via reverse proxy or browser; future dashboard routes require administrator role and CSRF as appropriate.
- Service key only sent to fixed local Python URL. No redirect, proxy, cookies; HTTP logging redacts credentials.
- Four concurrent allowed local uploads; 8 second overall action deadline, 5 second upstream deadline, 64 KiB response limit. Malformed/mismatched response rejected, confidence/box/count/status validated, independently canonicalizes Candidate before accepting it.
- General errors: 400 invalid image, 401 missing/wrong credential, 403 non-loopback, 404 disabled, 413 oversized, 415 unsupported type/encoding, 502 invalid response, 503 busy/unavailable/configuration, 504 timeout.
- No gate actuation, approval decisions, parking events, occupancy mutations or database calls.

Frame-level recognition only. A single response cannot establish temporal consensus. The unchanged Step 291 Stabilizer consumes observations separately (per single trusted capture session, strictly increasing local monotonic observation time). Do not accept arbitrary client timestamps, mix cameras, or consider repeated HTTP uploads independent evidence. Step 293 must define authenticated device identity/session/replay semantics; Step 294 will connect camera stream and dashboard. No automatic recognition-derived authorization is currently enabled.

## Tests and real-model smoke

From repository root using CMD:
```cmd
parking-ai\.venv-yolo\Scripts\activate.bat
python -m unittest discover -s parking-ai\lpr\tests -v
dotnet test backend\Campus.Api.Tests\Campus.Api.Tests.csproj
```

New Python tests use synthetic inputs and a mock engine. New .NET tests use fake upstream responses and an isolated Kestrel host with no database seeding. No need to run Campus.Api Program, which seeds roles on startup.

Use a single CMD session to generate an ephemeral service key without printing it:
```cmd
for /f %K in ('python -c "import secrets;print(secrets.token_hex(32))"') do set "LPR_SERVICE_KEY=%K"
start "Step292 LPR API" cmd /k python parking-ai\lpr\scripts\lpr_api.py
```
Wait for readiness message in the new window. In original CMD:
```cmd
python parking-ai\lpr\scripts\smoke_lpr_api.py
set "LPR_REAL_SMOKE=1"
dotnet test backend\Campus.Api.Tests\Campus.Api.Tests.csproj --filter FullyQualifiedName~ParkingLprRouteTests
set "LPR_REAL_SMOKE="
```
The second test runs the same actual ASP.NET route against the running real model service using a synthetic blank image. Stop API with Ctrl+C and clear key: set "LPR_SERVICE_KEY=".
Never paste keys or real registration results in chat, logs or Git.

Tested in assistant environment: 12 Python HTTP mock tests. .NET SDK and local model weights unavailable there, so Windows build/full suite and real-model smoke remain required.
