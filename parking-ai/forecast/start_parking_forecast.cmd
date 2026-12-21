@echo off
cd /d "%~dp0..\.."
if not defined ConnectionStrings__CampusDatabase (
  echo STOP: Open the verified Parking DEV CMD before running.
  exit /b 1
)
if "%~1"=="" (
  echo Usage: call parking-ai\forecast\start_parking_forecast.cmd ACTUAL_ZONE_GUID
  exit /b 1
)
if not exist parking-ai\.venv\Scripts\python.exe (
  echo STOP: existing forecast environment missing.
  exit /b 1
)
parking-ai\.venv\Scripts\python.exe -c "import uuid,sys; from zoneinfo import ZoneInfo; assert uuid.UUID(sys.argv[1]).int; ZoneInfo('Africa/Cairo'); import sklearn,joblib" "%~1"
if errorlevel 1 (
  echo STOP: verify forecast dependencies, timezone and zone GUID.
  exit /b 1
)
dotnet run --project backend\Campus.Api\Campus.Api.csproj --no-build --no-launch-profile -- --check-parking-forecast-schema
if errorlevel 1 exit /b 1
set "OMP_NUM_THREADS=2"
set "ParkingForecast__ServiceKey="
for /f %%K in ('parking-ai\.venv\Scripts\python.exe -c "import secrets;print(secrets.token_hex(32))"') do set "ParkingForecast__ServiceKey=%%K"
if not defined ParkingForecast__ServiceKey exit /b 1
set "ParkingForecast__Enabled=true"
start "Parking forecast API" cmd /k parking-ai\.venv\Scripts\python.exe parking-ai\forecast\forecast_api.py --models parking-ai\forecast\outputs\birmingham_v1
call parking-ai\lpr\scripts\start_parking_access.cmd "%~1"
