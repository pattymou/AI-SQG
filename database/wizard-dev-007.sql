-- Preserve one immutable engineering confirmation for each exact design version.
BEGIN;
DO $$ BEGIN IF current_database()<>'ai_sqg_phase1_dev' OR current_setting('cluster_name')<>'AI-SQG DEV' THEN RAISE EXCEPTION 'Isolated AI-SQG DEV only'; END IF; END $$;
CREATE UNIQUE INDEX engineer_version_once ON design.design_baseline(project_id,design_version_id) WHERE baseline_kind='EngineerConfirmedDEV';
COMMIT;
