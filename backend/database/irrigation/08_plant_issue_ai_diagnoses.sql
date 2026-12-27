-- AI suggestion for plant issue reports (plant-ai service, see plant-ai/README.md).
-- Additive only: one new table, no change to existing tables. One row per report (latest result).
-- The result is a suggestion for reviewers; it never changes the report status.
-- Apply to the intended Neon branch (dev-ai-plants while this feature is in review).
CREATE TABLE IF NOT EXISTS irrigation.plant_issue_ai_diagnoses (
    report_id uuid PRIMARY KEY
        REFERENCES irrigation.plant_issue_reports(id) ON DELETE CASCADE,
    diagnosis_status varchar(30) NOT NULL
        CHECK (diagnosis_status IN ('ok', 'unsure_symptom', 'unsure_plant', 'not_supported_plant')),
    plant varchar(20) NOT NULL
        CHECK (plant IN ('Grass', 'Mint', 'Other', 'Rose')),
    plant_confidence numeric(5,4) NOT NULL
        CHECK (plant_confidence BETWEEN 0 AND 1),
    symptom varchar(30)
        CHECK (symptom IN ('Downy_Mildew', 'Healthy', 'Insect_Damage', 'Leaf_Spot',
                           'Mosaic', 'Powdery_Mildew', 'Rust')),
    symptom_confidence numeric(5,4)
        CHECK (symptom_confidence BETWEEN 0 AND 1),
    top2 jsonb NOT NULL DEFAULT '[]'::jsonb,
    note varchar(200),
    model_version varchar(200) NOT NULL,
    latency_ms numeric(10,1),
    diagnosed_at timestamptz NOT NULL DEFAULT now(),
    -- Model 2 only runs when Model 1 found a supported plant with enough confidence.
    CONSTRAINT plant_issue_ai_symptom_matches_status CHECK (
        (diagnosis_status IN ('ok', 'unsure_symptom')) =
        (symptom IS NOT NULL AND symptom_confidence IS NOT NULL))
);
