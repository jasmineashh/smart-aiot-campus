-- Apply only to the confirmed dev-jasmine-parking-v2 smart_campus_db branch.
BEGIN;
SELECT pg_advisory_xact_lock(297,1);
DO $$
BEGIN
 IF current_database() <> 'smart_campus_db' OR
    to_regclass('public."ParkingZones"') IS NULL OR
    to_regclass('public."ParkingSpaces"') IS NULL OR
    to_regclass('public."AspNetUsers"') IS NULL THEN
    RAISE EXCEPTION 'Expected campus database and tables';
 END IF;
END $$;
CREATE SCHEMA parking_forecast;
CREATE TABLE parking_forecast.schema_version (
 version integer PRIMARY KEY CHECK (version=1),
 applied_at timestamptz NOT NULL DEFAULT now()
);
CREATE TABLE parking_forecast.observations (
 id uuid PRIMARY KEY,
 zone_id uuid NOT NULL,
 observed_at timestamptz NOT NULL DEFAULT now(),
 capacity integer NOT NULL CHECK (capacity > 0),
 occupied integer NOT NULL CHECK (occupied >= 0 AND occupied <= capacity),
 source text NOT NULL CHECK (source='AdminVerifiedCount'),
 observer_id text NOT NULL,
 UNIQUE(zone_id, observed_at)
);
CREATE INDEX ix_forecast_zone_time ON parking_forecast.observations(zone_id,observed_at DESC);
INSERT INTO parking_forecast.schema_version(version) VALUES(1);
GRANT USAGE ON SCHEMA parking_forecast TO campus_app;
GRANT SELECT ON parking_forecast.schema_version TO campus_app;
GRANT SELECT, INSERT ON parking_forecast.observations TO campus_app;
COMMIT;
