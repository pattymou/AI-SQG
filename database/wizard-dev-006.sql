-- A final human return blocks reuse of that exact source, without mutating its approvals.
BEGIN;
DO $$ BEGIN IF current_database()<>'ai_sqg_phase1_dev' OR current_setting('cluster_name')<>'AI-SQG DEV' THEN RAISE EXCEPTION 'Isolated AI-SQG DEV only'; END IF; END $$;
DO $install$ DECLARE def text;prefix text;BEGIN
 def:=pg_get_functiondef('governance.workbench_close_guard()'::regprocedure);
 prefix:=$branch$
 IF EXISTS(SELECT 1 FROM governance.approval a WHERE a.project_id=NEW.project_id AND a.purpose='FinalRelease' AND a.decision='ChangesRequested'
 AND (a.design_version_id,a.baseline_id,a.design_digest,a.revision_id)=(NEW.design_version_id,NEW.baseline_id,NEW.design_digest,NEW.revision_id))
 THEN RAISE EXCEPTION 'Final human returned this exact source; resubmit and revalidate a new revision'; END IF;
$branch$;
 IF position(E'BEGIN\n' in def)=0 THEN RAISE EXCEPTION 'Unexpected close guard definition'; END IF;
 def:=overlay(def placing E'BEGIN\n'||prefix from position(E'BEGIN\n' in def) for length(E'BEGIN\n'));EXECUTE def;
END $install$;
COMMIT;
