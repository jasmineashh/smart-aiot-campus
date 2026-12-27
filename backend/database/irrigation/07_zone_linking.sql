-- Optional reporting and task zones. Keep existing location text and leave legacy rows unlinked.
BEGIN;

ALTER TABLE irrigation.plant_issue_reports
    ADD COLUMN IF NOT EXISTS zone_id uuid REFERENCES irrigation.zones(id) ON DELETE SET NULL;
ALTER TABLE irrigation.staff_tasks
    ADD COLUMN IF NOT EXISTS zone_id uuid REFERENCES irrigation.zones(id) ON DELETE SET NULL;
ALTER TABLE irrigation.admin_tasks
    ADD COLUMN IF NOT EXISTS zone_id uuid REFERENCES irrigation.zones(id) ON DELETE SET NULL;

CREATE INDEX IF NOT EXISTS ix_plant_issue_reports_zone_id ON irrigation.plant_issue_reports(zone_id);
CREATE INDEX IF NOT EXISTS ix_staff_tasks_zone_id ON irrigation.staff_tasks(zone_id);
CREATE INDEX IF NOT EXISTS ix_admin_tasks_zone_id ON irrigation.admin_tasks(zone_id);

COMMIT;
