-- Smart Irrigation: proposed zones derived from the supplied illustrative campus map.
-- This migration adds location records only. It does NOT invent sensor, actuator, pump,
-- tank, camera, or schedule assignments. Verify physical boundaries before deployment.
-- Run after 01_schema.sql on the intended development/integration database.

INSERT INTO irrigation.zones (code, name, location_description, active)
VALUES
  ('CAMPUS-PLAYING-FIELD', 'Playing Field / Complex',
   'Proposed irrigation area based on the campus map: playing field / complex; exact boundaries and installed sensors are not verified.', TRUE),
  ('CAMPUS-ATHLETIC-GROUND', 'Athletic Ground',
   'Proposed irrigation area based on the campus map: athletic ground; exact boundaries and installed sensors are not verified.', TRUE),
  ('CAMPUS-MAIN-ENTRANCE-GREEN', 'Main Entrance Green Areas',
   'Proposed irrigation area based on landscaped green spaces near the campus main entrance; verify physical plot and connected equipment.', TRUE),
  ('CAMPUS-BUILDING-G-GREEN', 'Building G Green Areas',
   'Proposed irrigation area based on green spaces around Building G / P2; verify physical plot and connected equipment.', TRUE),
  ('CAMPUS-RESIDENTIAL-GREEN', 'Residential Green Areas',
   'Proposed irrigation area based on the landscaped spaces around residential accommodation / P3; verify physical plot and connected equipment.', TRUE)
ON CONFLICT (code) DO NOTHING;

-- Keep IRRIGATION-DEMO for isolated simulator testing; do not relabel demo data as live.
