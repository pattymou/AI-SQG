-- Narrow forward correction: disambiguate the stage variable without weakening checks.
BEGIN;
DO $$ BEGIN IF current_database()<>'ai_sqg_phase1_dev' OR current_setting('cluster_name')<>'AI-SQG DEV' THEN RAISE EXCEPTION 'AI-SQG DEV only'; END IF; END $$;
CREATE OR REPLACE FUNCTION reviews.phase1_terminal_evidence() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE required_purpose text;
BEGIN
 IF (governance.dev_subject()='dev-reviewer' AND NEW.gate IN ('Gate1','Gate2')) OR (governance.dev_subject()='dev-acceptance' AND NEW.gate='Gate3') THEN
  IF NEW.state NOT IN ('Approved','ChangesRequested') THEN RETURN NEW; END IF;
  IF NEW.gate='Gate1' AND OLD.state='Approved' AND NEW.state='ChangesRequested' THEN RETURN NEW; END IF;
  required_purpose:=CASE WHEN NEW.gate='Gate1' THEN 'DesignBaseline' ELSE NEW.gate END;
  IF NOT EXISTS(SELECT 1 FROM reviews.review_run r JOIN governance.approval a ON a.project_id=r.project_id AND a.design_version_id=r.design_version_id AND a.baseline_id=r.baseline_id
   WHERE r.project_id=NEW.project_id AND r.review_case_id=NEW.id AND a.purpose=required_purpose AND a.human_subject_id=governance.dev_subject()
   AND (NEW.gate='Gate1' OR a.target_id=r.id)
   AND r.version=(SELECT max(v.version) FROM reviews.review_run v WHERE v.project_id=r.project_id AND v.review_case_id=r.review_case_id)
   AND ((NEW.state='ChangesRequested' AND a.decision='ChangesRequested') OR (NEW.state='Approved' AND a.decision='Approved'
   AND (NEW.gate<>'Gate1' OR EXISTS(SELECT 1 FROM design.design_baseline b WHERE b.project_id=a.project_id AND b.approval_id=a.id)))))
  THEN RAISE EXCEPTION 'Terminal state requires exact decision evidence'; END IF;
 END IF;RETURN NEW;
END $$;
COMMIT;
