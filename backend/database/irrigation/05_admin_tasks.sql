-- Add direct Admin-to-Gardener tasks (dev-irrigation only).
-- Safe additive migration; preserves existing plant reports and assigned work.
CREATE TABLE IF NOT EXISTS irrigation.admin_tasks (
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    created_by text NOT NULL,
    title varchar(160) NOT NULL,
    location varchar(120) NOT NULL,
    instructions varchar(700),
    priority varchar(12) NOT NULL DEFAULT 'Normal'
        CHECK (priority IN ('Low','Normal','High')),
    due_at timestamptz,
    created_at timestamptz NOT NULL DEFAULT now()
);
ALTER TABLE irrigation.staff_tasks
    DROP CONSTRAINT IF EXISTS staff_tasks_source_type_check;
ALTER TABLE irrigation.staff_tasks
    ADD CONSTRAINT staff_tasks_source_type_check
    CHECK (source_type IN ('Plant Issue','Office Care','Admin Task'));
CREATE INDEX IF NOT EXISTS ix_irrigation_admin_tasks_created
    ON irrigation.admin_tasks (created_at DESC);
