-- Historical baselines must not block withdrawal of a newer, unconfirmed submission.
BEGIN;
DO $$ BEGIN IF current_database()<>'ai_sqg_phase1_dev' OR current_setting('cluster_name')<>'AI-SQG DEV' THEN RAISE EXCEPTION 'Isolated AI-SQG DEV only'; END IF; END $$;
DO $install$ DECLARE def text;old_clause text;BEGIN
 def:=pg_get_functiondef('reviews.phase1_case_transition()'::regprocedure);
 old_clause:='WHERE v.project_id=OLD.project_id AND v.intake_id=OLD.intake_id)';
 IF position(old_clause in def)=0 THEN RAISE EXCEPTION 'Unexpected withdrawal guard'; END IF;
 def:=replace(def,old_clause,'WHERE v.project_id=OLD.project_id AND v.intake_id=OLD.intake_id AND v.version=(SELECT max(latest.version) FROM design.design_version latest WHERE latest.project_id=v.project_id AND latest.intake_id=v.intake_id))');
 EXECUTE def;
END $install$;
COMMIT;
