-- Import the exact snapshot provided by the project owner. This is ONE snapshot, not historical telemetry.
-- Run AFTER 01_schema.sql. Safe to rerun: legacy snapshot and seed reading use fixed identifier check.
BEGIN;
INSERT INTO irrigation.zones(code,name,location_description)
VALUES ('IRRIGATION-DEMO','Smart Irrigation Demo Zone','Initial migration zone; replace with actual campus location')
ON CONFLICT (code) DO NOTHING;
INSERT INTO irrigation.devices(device_code,zone_id,device_type,display_name)
SELECT 'ESP32-IRR-01',id,'ESP32','Existing Smart Irrigation controller'
FROM irrigation.zones WHERE code='IRRIGATION-DEMO'
ON CONFLICT (device_code) DO NOTHING;
INSERT INTO irrigation.actuators(actuator_code,zone_id,device_id,actuator_type,display_name,control_mode,reported_state)
SELECT 'PUMP-IRR-01',z.id,d.id,'IRRIGATION_PUMP','Irrigation Pump','AUTO','ON'
FROM irrigation.zones z JOIN irrigation.devices d ON d.device_code='ESP32-IRR-01'
WHERE z.code='IRRIGATION-DEMO'
ON CONFLICT(actuator_code) DO NOTHING;

INSERT INTO irrigation.legacy_imports(source_name,payload,notes)
SELECT 'smart-irrigation-f42c7-default-rtdb-export',
  '{"humidity":67.1,"light":"BRIGHT","mode":"AUTO","modeStatus":"AUTO","pump":"ON","pumpCommand":"OFF","rain":"NO RAIN","schedule":{"currentDate":"2026-06-01","currentTime":"01:48","date":"2026-05-28","duration":1,"scheduledTime":"07:00","time":"07:00"},"soil":0,"soilPercent":0,"soilRaw":4074,"temperature":24.5}'::jsonb,
  'User-provided Firebase export. Timestamp of measurement unknown; dates in schedule are not sensor reading timestamps.'
WHERE NOT EXISTS (SELECT 1 FROM irrigation.legacy_imports WHERE source_name='smart-irrigation-f42c7-default-rtdb-export');

INSERT INTO irrigation.sensor_readings(zone_id,device_id,recorded_at,source,source_event_id,temperature_c,humidity_pct,soil_moisture_pct,soil_raw,soil_legacy_value,light_status,rain_status,raw_payload)
SELECT z.id,d.id,NULL,'LEGACY_IMPORT','firebase-export-first',24.5,67.1,0,4074,0,'BRIGHT','NO RAIN',l.payload
FROM irrigation.zones z
JOIN irrigation.devices d ON d.device_code='ESP32-IRR-01'
JOIN irrigation.legacy_imports l ON l.source_name='smart-irrigation-f42c7-default-rtdb-export'
WHERE z.code='IRRIGATION-DEMO'
ON CONFLICT (source,source_event_id) DO NOTHING;

-- Preserve legacy command as a migration record; don't auto-send it to physical hardware.
INSERT INTO irrigation.actuator_commands(actuator_id,command,requested_mode,source,status,reason)
SELECT a.id,'OFF','AUTO','LEGACY_IMPORT','CANCELLED','Existing Firebase pumpCommand=OFF; imported for reference only, must not execute'
FROM irrigation.actuators a WHERE a.actuator_code='PUMP-IRR-01'
AND NOT EXISTS (SELECT 1 FROM irrigation.actuator_commands c WHERE c.actuator_id=a.id AND c.source='LEGACY_IMPORT');

-- The old schedule export has an ambiguous duration unit ("duration":1).
-- Do NOT generate an active schedule until the original HTML/firmware semantics are verified.
COMMIT;
