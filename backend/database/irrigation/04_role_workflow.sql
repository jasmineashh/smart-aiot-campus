-- Development migration for Smart Irrigation role-based workflow.
-- Run only in a Neon branch containing irrigation schema (dev-irrigation).
-- No production hardware control is created by this migration.
CREATE TABLE IF NOT EXISTS irrigation.office_care_requests (
  id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
  requester_user_id text NOT NULL,
  location varchar(120) NOT NULL,
  service varchar(24) NOT NULL CHECK (service IN ('Watering','Fertilizing','Plant Check')),
  frequency varchar(20) NOT NULL CHECK (frequency IN ('One time','Weekly')),
  weekday smallint CHECK (weekday BETWEEN 1 AND 7),
  notes varchar(500),
  status varchar(20) NOT NULL DEFAULT 'Pending' CHECK (status IN ('Pending','Assigned','In Progress','Completed','Rejected')),
  created_at timestamptz NOT NULL DEFAULT now(),
  updated_at timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX IF NOT EXISTS ix_office_requests_requester ON irrigation.office_care_requests (requester_user_id, created_at DESC);

CREATE TABLE IF NOT EXISTS irrigation.staff_tasks (
  id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
  source_type varchar(20) NOT NULL CHECK (source_type IN ('Plant Issue','Office Care')),
  source_id uuid NOT NULL,
  title varchar(160) NOT NULL,
  location varchar(120) NOT NULL,
  assigned_staff_id text NOT NULL,
  assigned_by text NOT NULL,
  status varchar(20) NOT NULL DEFAULT 'Assigned' CHECK (status IN ('Assigned','In Progress','Completed')),
  created_at timestamptz NOT NULL DEFAULT now(),
  updated_at timestamptz NOT NULL DEFAULT now(),
  completed_at timestamptz
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_staff_tasks_source ON irrigation.staff_tasks(source_type, source_id);
CREATE INDEX IF NOT EXISTS ix_staff_tasks_assignee ON irrigation.staff_tasks(assigned_staff_id, status, created_at DESC);

CREATE TABLE IF NOT EXISTS irrigation.zone_control_settings (
  zone_id uuid PRIMARY KEY REFERENCES irrigation.zones(id) ON DELETE CASCADE,
  mode varchar(16) NOT NULL DEFAULT 'AUTO' CHECK (mode IN ('AUTO','MANUAL','SCHEDULED')),
  soil_threshold_pct numeric(5,2) NOT NULL DEFAULT 30 CHECK (soil_threshold_pct BETWEEN 0 AND 100),
  minimum_tank_pct numeric(5,2) NOT NULL DEFAULT 20 CHECK (minimum_tank_pct BETWEEN 0 AND 100),
  updated_by text,
  updated_at timestamptz NOT NULL DEFAULT now()
);

CREATE TABLE IF NOT EXISTS irrigation.manual_previews (
  id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
  zone_id uuid NOT NULL REFERENCES irrigation.zones(id) ON DELETE RESTRICT,
  action varchar(3) NOT NULL CHECK (action IN ('ON','OFF')),
  requested_by text NOT NULL,
  safety_message text NOT NULL,
  created_at timestamptz NOT NULL DEFAULT now()
);
