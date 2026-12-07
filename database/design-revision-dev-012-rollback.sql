-- Rollback Migration 012 (DEV only): Remove DesignNewRevision012 transition branch.
BEGIN;
DO $$ BEGIN IF current_database()<>'ai_sqg_phase1_dev' AND current_database() NOT LIKE 'ai_sqg_phase1_restore_%' THEN RAISE EXCEPTION 'Isolated AI-SQG DEV only'; END IF; END $$;
DO $rollback$ DECLARE def text; start_pos int; end_pos int; BEGIN
 def := pg_get_functiondef('reviews.phase1_case_transition()'::regprocedure);
 start_pos := position(' -- DesignNewRevision012:' in def);
 IF start_pos > 0 THEN
  end_pos := position(E'  RETURN NEW;\n END IF;\n' in substring(def from start_pos));
  IF end_pos = 0 THEN RAISE EXCEPTION 'Unexpected DesignNewRevision012 block'; END IF;
  def := left(def, start_pos - 1) || substring(def from start_pos + end_pos + length(E'  RETURN NEW;\n END IF;\n') - 1);
  EXECUTE def;
 END IF;
END $rollback$;
COMMIT;
