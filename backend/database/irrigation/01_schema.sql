-- SMART CAMPUS / SMART IRRIGATION
-- PostgreSQL 14+ | Run once against the existing Smart Campus database.
-- Isolated schema prevents collisions with parking / biometrics tables.
-- UUID keys, UTC timestamps (timestamptz), units explicitly documented.
BEGIN;
CREATE EXTENSION IF NOT EXISTS pgcrypto;
CREATE SCHEMA IF NOT EXISTS irrigation;

CREATE TABLE IF NOT EXISTS irrigation.zones (
  id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
  code varchar(60) NOT NULL UNIQUE,
  name varchar(150) NOT NULL,
  location_description text,
  area_m2 numeric(12,2) CHECK (area_m2 >= 0),
  active boolean NOT NULL DEFAULT true,
  created_at timestamptz NOT NULL DEFAULT now()
);

CREATE TABLE IF NOT EXISTS irrigation.plants (
  id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
  zone_id uuid NOT NULL REFERENCES irrigation.zones(id) ON DELETE RESTRICT,
  tag varchar(80) NOT NULL UNIQUE,
  common_name varchar(150) NOT NULL,
  scientific_name varchar(200),
  planted_on date,
  status varchar(25) NOT NULL DEFAULT 'ACTIVE' CHECK (status IN ('ACTIVE','REMOVED','UNKNOWN')),
  notes text,
  created_at timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX IF NOT EXISTS ix_plants_zone ON irrigation.plants(zone_id);

CREATE TABLE IF NOT EXISTS irrigation.devices (
  id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
  device_code varchar(80) NOT NULL UNIQUE,
  zone_id uuid REFERENCES irrigation.zones(id) ON DELETE SET NULL,
  device_type varchar(40) NOT NULL CHECK (device_type IN ('ESP32','CAMERA','ULTRASONIC','PUMP_CONTROLLER','VALVE_CONTROLLER','OTHER')),
  display_name varchar(150) NOT NULL,
  firmware_version varchar(80),
  active boolean NOT NULL DEFAULT true,
  last_seen_at timestamptz,
  created_at timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX IF NOT EXISTS ix_devices_zone ON irrigation.devices(zone_id);

-- One sensor reading is a snapshot. Nullable values mean "not received".
-- recorded_at stays NULL if source data does not provide a reliable measurement time.
CREATE TABLE IF NOT EXISTS irrigation.sensor_readings (
  id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
  device_id uuid REFERENCES irrigation.devices(id) ON DELETE SET NULL,
  zone_id uuid NOT NULL REFERENCES irrigation.zones(id) ON DELETE RESTRICT,
  recorded_at timestamptz,
  received_at timestamptz NOT NULL DEFAULT now(),
  source varchar(30) NOT NULL DEFAULT 'ESP32' CHECK (source IN ('ESP32','FIREBASE','LEGACY_IMPORT','MANUAL','SIMULATOR')),
  source_event_id varchar(150),
  temperature_c numeric(6,2) CHECK (temperature_c BETWEEN -50 AND 100),
  humidity_pct numeric(6,2) CHECK (humidity_pct BETWEEN 0 AND 100),
  soil_moisture_pct numeric(6,2) CHECK (soil_moisture_pct BETWEEN 0 AND 100),
  soil_raw integer CHECK (soil_raw >= 0),
  soil_legacy_value numeric(12,3),
  light_status varchar(30),
  rain_status varchar(30),
  raw_payload jsonb,
  CONSTRAINT uq_sensor_source_event UNIQUE(source,source_event_id)
);
CREATE INDEX IF NOT EXISTS ix_sensor_zone_time ON irrigation.sensor_readings(zone_id, received_at DESC);
CREATE INDEX IF NOT EXISTS ix_sensor_recorded ON irrigation.sensor_readings(recorded_at DESC);

CREATE TABLE IF NOT EXISTS irrigation.water_tanks (
  id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
  tank_code varchar(80) NOT NULL UNIQUE,
  zone_id uuid NOT NULL REFERENCES irrigation.zones(id) ON DELETE RESTRICT,
  name varchar(150) NOT NULL,
  capacity_liters numeric(12,2) NOT NULL CHECK (capacity_liters > 0),
  usable_height_cm numeric(10,2) NOT NULL CHECK (usable_height_cm > 0),
  sensor_offset_cm numeric(10,2) NOT NULL DEFAULT 0 CHECK (sensor_offset_cm >= 0),
  low_level_pct numeric(5,2) NOT NULL DEFAULT 20 CHECK (low_level_pct BETWEEN 0 AND 100),
  critical_level_pct numeric(5,2) NOT NULL DEFAULT 10 CHECK (critical_level_pct BETWEEN 0 AND 100),
  autofill_enabled boolean NOT NULL DEFAULT false,
  active boolean NOT NULL DEFAULT true,
  created_at timestamptz NOT NULL DEFAULT now(),
  CONSTRAINT ck_tank_thresholds CHECK (critical_level_pct <= low_level_pct)
);

-- Distance: ultrasonic-to-water surface. pct/liters are calculated AFTER calibration.
-- Assumes a vertical tank with proportional volume to fill height; irregular tanks need calibration curve.
CREATE TABLE IF NOT EXISTS irrigation.tank_readings (
  id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
  tank_id uuid NOT NULL REFERENCES irrigation.water_tanks(id) ON DELETE RESTRICT,
  device_id uuid REFERENCES irrigation.devices(id) ON DELETE SET NULL,
  recorded_at timestamptz,
  received_at timestamptz NOT NULL DEFAULT now(),
  distance_cm numeric(10,2) NOT NULL CHECK (distance_cm >= 0),
  level_pct numeric(5,2) CHECK (level_pct BETWEEN 0 AND 100),
  estimated_liters numeric(12,2) CHECK (estimated_liters >= 0),
  source varchar(25) NOT NULL DEFAULT 'ESP32' CHECK (source IN ('ESP32','MANUAL','SIMULATOR')),
  source_event_id varchar(150),
  CONSTRAINT uq_tank_source_event UNIQUE(source,source_event_id)
);
CREATE INDEX IF NOT EXISTS ix_tank_readings_tank_time ON irrigation.tank_readings(tank_id, received_at DESC);

CREATE TABLE IF NOT EXISTS irrigation.actuators (
  id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
  actuator_code varchar(80) NOT NULL UNIQUE,
  zone_id uuid NOT NULL REFERENCES irrigation.zones(id) ON DELETE RESTRICT,
  tank_id uuid REFERENCES irrigation.water_tanks(id) ON DELETE SET NULL,
  device_id uuid REFERENCES irrigation.devices(id) ON DELETE SET NULL,
  actuator_type varchar(25) NOT NULL CHECK (actuator_type IN ('IRRIGATION_PUMP','FILL_PUMP','FILL_VALVE','IRRIGATION_VALVE')),
  display_name varchar(150) NOT NULL,
  control_mode varchar(10) NOT NULL DEFAULT 'AUTO' CHECK (control_mode IN ('AUTO','MANUAL')),
  reported_state varchar(10) NOT NULL DEFAULT 'UNKNOWN' CHECK (reported_state IN ('ON','OFF','UNKNOWN')),
  last_reported_at timestamptz,
  active boolean NOT NULL DEFAULT true,
  created_at timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX IF NOT EXISTS ix_actuator_zone ON irrigation.actuators(zone_id);

-- Commands and reported physical states are intentionally separate.
CREATE TABLE IF NOT EXISTS irrigation.actuator_commands (
  id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
  actuator_id uuid NOT NULL REFERENCES irrigation.actuators(id) ON DELETE RESTRICT,
  command varchar(10) NOT NULL CHECK (command IN ('ON','OFF')),
  requested_mode varchar(10) CHECK (requested_mode IN ('AUTO','MANUAL')),
  source varchar(20) NOT NULL CHECK (source IN ('WEB','AUTO_RULE','SCHEDULE','SAFETY','ADMIN','LEGACY_IMPORT')),
  status varchar(20) NOT NULL DEFAULT 'PENDING' CHECK (status IN ('PENDING','SENT','ACKNOWLEDGED','FAILED','CANCELLED')),
  requested_by varchar(200), -- external Smart Campus user ID, NOT a separate users table
  reason text,
  requested_at timestamptz NOT NULL DEFAULT now(),
  acknowledged_at timestamptz,
  expires_at timestamptz,
  CONSTRAINT ck_command_ack CHECK (acknowledged_at IS NULL OR status = 'ACKNOWLEDGED')
);
CREATE INDEX IF NOT EXISTS ix_commands_pending ON irrigation.actuator_commands(status, requested_at DESC);
CREATE INDEX IF NOT EXISTS ix_commands_actuator_time ON irrigation.actuator_commands(actuator_id, requested_at DESC);

CREATE TABLE IF NOT EXISTS irrigation.irrigation_schedules (
  id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
  zone_id uuid NOT NULL REFERENCES irrigation.zones(id) ON DELETE RESTRICT,
  actuator_id uuid NOT NULL REFERENCES irrigation.actuators(id) ON DELETE RESTRICT,
  label varchar(150) NOT NULL,
  local_time time NOT NULL,
  timezone_name varchar(80) NOT NULL DEFAULT 'Africa/Cairo',
  days_of_week smallint[] NOT NULL DEFAULT ARRAY[1,2,3,4,5,6,7]::smallint[], -- ISO: 1=Monday, 7=Sunday
  duration_minutes integer NOT NULL CHECK (duration_minutes BETWEEN 1 AND 1440),
  enabled boolean NOT NULL DEFAULT true,
  start_date date,
  end_date date,
  created_at timestamptz NOT NULL DEFAULT now(),
  CONSTRAINT ck_schedule_range CHECK (end_date IS NULL OR start_date IS NULL OR end_date >= start_date),
  CONSTRAINT ck_schedule_days CHECK (array_length(days_of_week,1) BETWEEN 1 AND 7 AND days_of_week <@ ARRAY[1,2,3,4,5,6,7]::smallint[])
);
CREATE INDEX IF NOT EXISTS ix_schedules_zone ON irrigation.irrigation_schedules(zone_id,enabled);

CREATE TABLE IF NOT EXISTS irrigation.irrigation_runs (
  id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
  zone_id uuid NOT NULL REFERENCES irrigation.zones(id) ON DELETE RESTRICT,
  actuator_id uuid NOT NULL REFERENCES irrigation.actuators(id) ON DELETE RESTRICT,
  schedule_id uuid REFERENCES irrigation.irrigation_schedules(id) ON DELETE SET NULL,
  trigger_type varchar(20) NOT NULL CHECK (trigger_type IN ('AUTO','MANUAL','SCHEDULE','SAFETY_TEST')),
  started_at timestamptz NOT NULL,
  ended_at timestamptz,
  estimated_water_liters numeric(12,2) CHECK (estimated_water_liters >= 0),
  notes text,
  CONSTRAINT ck_run_time CHECK (ended_at IS NULL OR ended_at >= started_at)
);
CREATE INDEX IF NOT EXISTS ix_runs_zone_time ON irrigation.irrigation_runs(zone_id, started_at DESC);

-- Images are stored in private object storage, not as large blobs in PostgreSQL.
CREATE TABLE IF NOT EXISTS irrigation.plant_images (
  id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
  plant_id uuid NOT NULL REFERENCES irrigation.plants(id) ON DELETE RESTRICT,
  device_id uuid REFERENCES irrigation.devices(id) ON DELETE SET NULL,
  storage_provider varchar(30) NOT NULL CHECK (storage_provider IN ('FIREBASE_STORAGE','S3','AZURE_BLOB','OTHER')),
  storage_path text NOT NULL,
  image_mime_type varchar(50) NOT NULL DEFAULT 'image/jpeg',
  image_sha256 char(64),
  captured_at timestamptz,
  uploaded_at timestamptz NOT NULL DEFAULT now(),
  capture_source varchar(25) NOT NULL DEFAULT 'CAMERA' CHECK (capture_source IN ('CAMERA','USER_UPLOAD','DATASET')),
  notes text
);
CREATE INDEX IF NOT EXISTS ix_plant_images_plant_time ON irrigation.plant_images(plant_id,uploaded_at DESC);

CREATE TABLE IF NOT EXISTS irrigation.ai_models (
  id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
  model_key varchar(100) NOT NULL,
  version varchar(60) NOT NULL,
  task_type varchar(30) NOT NULL CHECK (task_type IN ('DISEASE_CLASSIFICATION','DEFICIENCY_CLASSIFICATION','PLANT_HEALTH','MULTI_LABEL')),
  dataset_name varchar(200),
  dataset_version varchar(100),
  model_artifact_uri text,
  label_map jsonb NOT NULL DEFAULT '{}'::jsonb,
  validation_metrics jsonb NOT NULL DEFAULT '{}'::jsonb,
  deployed_at timestamptz,
  created_at timestamptz NOT NULL DEFAULT now(),
  UNIQUE(model_key,version)
);

CREATE TABLE IF NOT EXISTS irrigation.ai_predictions (
  id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
  image_id uuid NOT NULL REFERENCES irrigation.plant_images(id) ON DELETE RESTRICT,
  model_id uuid NOT NULL REFERENCES irrigation.ai_models(id) ON DELETE RESTRICT,
  predicted_label varchar(150) NOT NULL,
  category varchar(25) NOT NULL CHECK (category IN ('HEALTHY','DISEASE','NUTRIENT_DEFICIENCY','UNKNOWN')),
  confidence numeric(6,5) CHECK (confidence BETWEEN 0 AND 1),
  score_details jsonb NOT NULL DEFAULT '{}'::jsonb,
  suggested_action text,
  review_status varchar(25) NOT NULL DEFAULT 'UNREVIEWED' CHECK (review_status IN ('UNREVIEWED','CONFIRMED','REJECTED','NEEDS_INSPECTION')),
  reviewed_by varchar(200),
  reviewed_at timestamptz,
  predicted_at timestamptz NOT NULL DEFAULT now(),
  notes text
);
CREATE INDEX IF NOT EXISTS ix_predictions_image ON irrigation.ai_predictions(image_id,predicted_at DESC);
CREATE INDEX IF NOT EXISTS ix_predictions_category ON irrigation.ai_predictions(category,predicted_at DESC);

CREATE TABLE IF NOT EXISTS irrigation.fertilizer_applications (
  id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
  plant_id uuid NOT NULL REFERENCES irrigation.plants(id) ON DELETE RESTRICT,
  prediction_id uuid REFERENCES irrigation.ai_predictions(id) ON DELETE SET NULL,
  fertilizer_name varchar(200) NOT NULL,
  amount numeric(12,3) CHECK (amount > 0),
  amount_unit varchar(30),
  applied_at timestamptz NOT NULL,
  applied_by varchar(200),
  notes text,
  CONSTRAINT ck_fertilizer_amount_unit CHECK ((amount IS NULL AND amount_unit IS NULL) OR (amount IS NOT NULL AND amount_unit IS NOT NULL))
);
CREATE INDEX IF NOT EXISTS ix_fertilizer_plant ON irrigation.fertilizer_applications(plant_id,applied_at DESC);

CREATE TABLE IF NOT EXISTS irrigation.alerts (
  id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
  zone_id uuid REFERENCES irrigation.zones(id) ON DELETE SET NULL,
  tank_id uuid REFERENCES irrigation.water_tanks(id) ON DELETE SET NULL,
  plant_id uuid REFERENCES irrigation.plants(id) ON DELETE SET NULL,
  prediction_id uuid REFERENCES irrigation.ai_predictions(id) ON DELETE SET NULL,
  alert_type varchar(35) NOT NULL CHECK (alert_type IN ('LOW_WATER','CRITICAL_WATER','TANK_SENSOR_ERROR','SOIL_DRY','DEVICE_OFFLINE','PUMP_ERROR','PLANT_HEALTH','REFILL_REQUIRED','OTHER')),
  severity varchar(10) NOT NULL CHECK (severity IN ('INFO','WARNING','CRITICAL')),
  message text NOT NULL,
  status varchar(15) NOT NULL DEFAULT 'OPEN' CHECK (status IN ('OPEN','ACKNOWLEDGED','RESOLVED')),
  created_at timestamptz NOT NULL DEFAULT now(),
  acknowledged_by varchar(200),
  acknowledged_at timestamptz,
  resolved_at timestamptz
);
CREATE INDEX IF NOT EXISTS ix_alerts_open ON irrigation.alerts(status,created_at DESC);

-- Raw backup and migration trace; never infer the event time from export filename.
CREATE TABLE IF NOT EXISTS irrigation.legacy_imports (
  id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
  source_name varchar(200) NOT NULL,
  payload jsonb NOT NULL,
  imported_at timestamptz NOT NULL DEFAULT now(),
  notes text
);

CREATE OR REPLACE VIEW irrigation.v_latest_zone_readings AS
SELECT DISTINCT ON (zone_id) zone_id, device_id, recorded_at, received_at,
  temperature_c, humidity_pct, soil_moisture_pct, soil_raw,
  light_status, rain_status, source
FROM irrigation.sensor_readings ORDER BY zone_id, received_at DESC, id DESC;

CREATE OR REPLACE VIEW irrigation.v_latest_tank_levels AS
SELECT DISTINCT ON (r.tank_id) r.tank_id,t.tank_code,t.name,r.recorded_at,r.received_at,
  r.distance_cm,r.level_pct,r.estimated_liters,t.low_level_pct,t.critical_level_pct,
  CASE WHEN r.level_pct IS NULL THEN 'UNKNOWN'
       WHEN r.level_pct <= t.critical_level_pct THEN 'CRITICAL'
       WHEN r.level_pct <= t.low_level_pct THEN 'LOW' ELSE 'OK' END AS level_status
FROM irrigation.tank_readings r JOIN irrigation.water_tanks t ON t.id = r.tank_id
ORDER BY r.tank_id,r.received_at DESC,r.id DESC;
COMMIT;
