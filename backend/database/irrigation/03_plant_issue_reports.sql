-- Plant issue reports (manual uploads only; no AI integration).
-- Apply to the intended Neon branch (dev-irrigation for development).
CREATE TABLE IF NOT EXISTS irrigation.plant_issue_reports (
    id uuid PRIMARY KEY,
    reporter_user_id text NOT NULL,
    campus_location varchar(120) NOT NULL,
    description varchar(500),
    image_mime varchar(20) NOT NULL CHECK (image_mime IN ('image/jpeg', 'image/png', 'image/webp')),
    image_bytes bytea NOT NULL,
    status varchar(20) NOT NULL DEFAULT 'Pending'
      CHECK (status IN ('Pending', 'In Progress', 'Resolved')),
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    reviewed_by text
);
CREATE INDEX IF NOT EXISTS ix_plant_issue_reports_reporter_created
    ON irrigation.plant_issue_reports (reporter_user_id, created_at DESC);
