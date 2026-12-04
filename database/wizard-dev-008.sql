-- Allow the original engineer to withdraw a pending legacy DEV design submission.
BEGIN;
DO $$ BEGIN IF current_database()<>'ai_sqg_phase1_dev' OR current_setting('cluster_name')<>'AI-SQG DEV' THEN RAISE EXCEPTION 'Isolated AI-SQG DEV only'; END IF; END $$;
DO $install$ DECLARE def text;prefix text;BEGIN
 def:=pg_get_functiondef('reviews.phase1_case_transition()'::regprocedure);
 prefix:=$branch$
 IF TG_OP='UPDATE' AND governance.dev_subject()='dev-engineer' AND OLD.gate='Gate1' AND OLD.state='AwaitingHuman' AND NEW.state='ChangesRequested' THEN
  IF (NEW.project_id,NEW.id,NEW.intake_id,NEW.gate) IS DISTINCT FROM (OLD.project_id,OLD.id,OLD.intake_id,OLD.gate) OR NEW.row_version<>OLD.row_version+1 OR NEW.wizard_step<>2
  OR NOT EXISTS(SELECT 1 FROM design.requirement_intake i WHERE i.project_id=OLD.project_id AND i.id=OLD.intake_id AND i.submitted_by=governance.dev_subject())
  OR EXISTS(SELECT 1 FROM design.design_baseline b JOIN design.design_version v ON (v.project_id,v.id)=(b.project_id,b.design_version_id) WHERE v.project_id=OLD.project_id AND v.intake_id=OLD.intake_id)
  THEN RAISE EXCEPTION 'Only original engineer may withdraw a pending unbaselined DEV design'; END IF;RETURN NEW;
 END IF;
$branch$;
 IF position(E'BEGIN\n' in def)=0 THEN RAISE EXCEPTION 'Unexpected transition definition'; END IF;
 def:=overlay(def placing E'BEGIN\n'||prefix from position(E'BEGIN\n' in def) for length(E'BEGIN\n'));EXECUTE def;
END $install$;
COMMIT;
