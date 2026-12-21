@echo off
rem Run via CALL in repository CMD; generated credentials are inherited by local processes.
cd /d "%~dp0..\..\.."
if "%~1"=="" (
  echo Usage: call parking-ai\lpr\scripts\start_parking_access.cmd EXISTING_PUBLIC_ZONE_GUID
  exit /b 1
)
if not exist parking-ai\.venv-yolo\Scripts\python.exe (
  echo STOP: Existing YOLO environment unavailable.
  exit /b 1
)
parking-ai\.venv-yolo\Scripts\python.exe -c "import sys,uuid; assert uuid.UUID(sys.argv[1]).int != 0" "%~1" >nul 2>nul
if errorlevel 1 (
  echo STOP: Invalid parking zone GUID.
  exit /b 1
)
set "LPR_SERVICE_KEY="
set "ParkingAccess__Devices__entry__Key="
set "ParkingAccess__Devices__exit__Key="
for /f %%K in ('parking-ai\.venv-yolo\Scripts\python.exe -c "import secrets;print(secrets.token_hex(32))"') do set "LPR_SERVICE_KEY=%%K"
for /f %%K in ('parking-ai\.venv-yolo\Scripts\python.exe -c "import secrets;print(secrets.token_hex(32))"') do set "ParkingAccess__Devices__entry__Key=%%K"
for /f %%K in ('parking-ai\.venv-yolo\Scripts\python.exe -c "import secrets;print(secrets.token_hex(32))"') do set "ParkingAccess__Devices__exit__Key=%%K"
parking-ai\.venv-yolo\Scripts\python.exe -c "import os; keys=[os.environ.get(k,'') for k in ('LPR_SERVICE_KEY','ParkingAccess__Devices__entry__Key','ParkingAccess__Devices__exit__Key')]; assert len(set(keys))==3 and all(len(k)==64 for k in keys)" >nul 2>nul
if errorlevel 1 (
  echo STOP: Credential generation failed.
  exit /b 1
)
set "ParkingLpr__ServiceKey=%LPR_SERVICE_KEY%"
set "ParkingLpr__Enabled=false"
set "ParkingAccess__Enabled=true"
set "ParkingAccess__Devices__entry__ZoneId=%~1"
set "ParkingAccess__Devices__exit__ZoneId=%~1"
set "ParkingAccess__Devices__entry__Direction=Entry"
set "ParkingAccess__Devices__exit__Direction=Exit"
set "ASPNETCORE_ENVIRONMENT=Development"
set "DevSeed__UsersEnabled=false"
set "DevSeed__ParkingEnabled=false"
set "DevSeed__IntegrationImportEnabled=false"
echo Starting local Python API, campus backend and frontend.
start "Parking LPR API" cmd /k parking-ai\.venv-yolo\Scripts\python.exe parking-ai\lpr\scripts\lpr_api.py
start "Campus backend" cmd /k dotnet run --project backend\Campus.Api\Campus.Api.csproj --no-launch-profile -- --urls http://127.0.0.1:5200
start "Campus dashboard" /D "%CD%\frontend" cmd /k npm.cmd run dev -- --host 127.0.0.1
echo Wait for all services to start. Open http://127.0.0.1:5173 and sign in as an existing administrator.
echo Start camera capture from THIS window after opening Parking Access.
@echo on
