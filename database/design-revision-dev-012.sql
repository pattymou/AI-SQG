-- Migration 012 (DEV only): Allow the original case author to reopen an EngineerConfirmed Gate1 design
-- into ChangesRequested (wizard_step=1) to create a new immutable DesignVersion (v2, v3, ...) without
-- ever modifying or overwriting previously confirmed design versions or baselines.
BEGIN;
DO $$ BEGIN IF current_database()<>'ai_sqg_phase1_dev' AND current_database() NOT LIKE 'ai_sqg_phase1_restore_%' THEN RAISE EXCEPTION 'Isolated AI-SQG DEV only'; END IF; END $$;
DO $install$ DECLARE def text; branch text; BEGIN
 def := pg_get_functiondef('reviews.phase1_case_transition()'::regprocedure);
 IF position('DesignNewRevision012' in def) = 0 THEN
  branch := $b$
 -- DesignNewRevision012: original author may start a new immutable design version after EngineerConfirmed.
 IF TG_OP='UPDATE' AND governance.dev_subject()='dev-engineer' AND OLD.gate='Gate1' AND OLD.state='EngineerConfirmed' AND NEW.state='ChangesRequested' THEN
  IF (NEW.project_id,NEW.id,NEW.intake_id,NEW.gate) IS DISTINCT FROM (OLD.project_id,OLD.id,OLD.intake_id,OLD.gate)
   OR NEW.row_version<>OLD.row_version+1 OR NEW.wizard_step<>1
   OR NOT EXISTS(SELECT 1 FROM design.requirement_intake i WHERE i.project_id=OLD.project_id AND i.id=OLD.intake_id AND i.submitted_by=governance.effective_subject())
  THEN RAISE EXCEPTION 'Only original case author may start a new design revision'; END IF;
  RETURN NEW;
 END IF;
$b$;
  IF position(E'BEGIN\n' in def) = 0 THEN RAISE EXCEPTION 'Unexpected transition definition'; END IF;
  def := overlay(def placing E'BEGIN\n' || branch from position(E'BEGIN\n' in def) for length(E'BEGIN\n'));
  EXECUTE def;
 END IF;
END $install$;
COMMIT;
