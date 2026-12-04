-- Forward DEV migration: seal submitted snapshots and bind terminal states to decisions.
BEGIN;
DO $$ BEGIN IF current_database()<>'ai_sqg_phase1_dev' THEN RAISE EXCEPTION 'Phase1 DEV only'; END IF; END $$;
GRANT INSERT ON catalog.search_attempt,catalog.search_scope,catalog.search_match TO ai_sqg_p1_reviewer,ai_sqg_p1_observer;
CREATE FUNCTION design.phase1_draft_write() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE intake uuid;
BEGIN
 IF session_user::text NOT IN ('ai_sqg_p1_engineer','ai_sqg_p1_reviewer','ai_sqg_p1_observer') THEN RETURN NEW; END IF;
 IF session_user::text<>'ai_sqg_p1_engineer' THEN RAISE EXCEPTION 'Engineer draft only'; END IF;
 PERFORM pg_advisory_xact_lock(hashtextextended(NEW.project_id::text,0));
 IF TG_TABLE_NAME='requirement_intake' THEN
  IF NEW.submitted_by<>governance.dev_subject() THEN RAISE EXCEPTION 'Intake submitter mismatch'; END IF;
  RETURN NEW;
 ELSIF TG_TABLE_NAME IN ('version_artifact','version_proposal') THEN
  IF EXISTS(SELECT 1 FROM reviews.review_run WHERE project_id=NEW.project_id AND design_version_id=NEW.design_version_id) THEN RAISE EXCEPTION 'Submitted snapshot membership is sealed'; END IF;
  SELECT intake_id INTO intake FROM design.design_version WHERE project_id=NEW.project_id AND id=NEW.design_version_id;
 ELSE
  intake:=NEW.intake_id;
 END IF;
 IF NOT EXISTS(SELECT 1 FROM reviews.review_case WHERE project_id=NEW.project_id AND intake_id=intake AND state IN ('Draft','ChangesRequested'))
 THEN RAISE EXCEPTION 'Draft is not mutable'; END IF;
 IF TG_TABLE_NAME='module_proposal' THEN
  IF NEW.proposed_classification NOT IN ('Internal','SharedCandidate') THEN RAISE EXCEPTION 'Proposal cannot become formally shared'; END IF;
 END IF;
 RETURN NEW;
END $$;
DO $$ DECLARE t text; BEGIN
 FOREACH t IN ARRAY ARRAY['requirement_intake','design_artifact','module_proposal','design_version','version_artifact','version_proposal'] LOOP
  EXECUTE format('CREATE TRIGGER phase1_draft BEFORE INSERT ON design.%I FOR EACH ROW EXECUTE FUNCTION design.phase1_draft_write()',t);
 END LOOP;
END $$;
CREATE FUNCTION catalog.phase1_internal_module() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
 IF session_user::text='ai_sqg_p1_engineer' AND (NEW.classification<>'Internal' OR NEW.owner_subject_id<>governance.dev_subject())
 THEN RAISE EXCEPTION 'Registration is internal and actor-bound; promotion requires separate approval'; END IF;
 RETURN NEW;
END $$;
CREATE TRIGGER phase1_internal BEFORE INSERT ON catalog.module FOR EACH ROW EXECUTE FUNCTION catalog.phase1_internal_module();
CREATE FUNCTION governance.phase1_current_decision() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
 IF session_user::text='ai_sqg_p1_reviewer' AND NOT EXISTS(
   SELECT 1 FROM reviews.review_case c JOIN reviews.review_run r ON (r.project_id,r.review_case_id)=(c.project_id,c.id)
   WHERE c.project_id=NEW.project_id AND c.state='AwaitingHuman' AND r.design_version_id=NEW.design_version_id
     AND r.baseline_id=NEW.baseline_id AND r.version=(SELECT max(v.version) FROM reviews.review_run v WHERE v.project_id=c.project_id AND v.review_case_id=c.id))
 THEN RAISE EXCEPTION 'Approval must cover the current submitted snapshot'; END IF;
 RETURN NEW;
END $$;
CREATE TRIGGER phase1_current BEFORE INSERT ON governance.approval FOR EACH ROW EXECUTE FUNCTION governance.phase1_current_decision();
CREATE FUNCTION reviews.phase1_terminal_evidence() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
 IF session_user::text='ai_sqg_p1_reviewer' THEN
  IF NOT EXISTS(SELECT 1 FROM reviews.review_run r JOIN governance.approval a
    ON a.project_id=r.project_id AND a.design_version_id=r.design_version_id AND a.baseline_id=r.baseline_id
    WHERE r.project_id=NEW.project_id AND r.review_case_id=NEW.id AND a.purpose='DesignBaseline'
      AND a.human_subject_id=governance.dev_subject()
      AND r.version=(SELECT max(v.version) FROM reviews.review_run v WHERE v.project_id=r.project_id AND v.review_case_id=r.review_case_id)
      AND ((NEW.state='ChangesRequested' AND a.decision='ChangesRequested') OR
           (NEW.state='Approved' AND a.decision='Approved' AND EXISTS(SELECT 1 FROM design.design_baseline b WHERE b.project_id=a.project_id AND b.approval_id=a.id))))
  THEN RAISE EXCEPTION 'Terminal case state requires matching decision evidence'; END IF;
 END IF;
 RETURN NEW;
END $$;
CREATE TRIGGER phase1_terminal BEFORE UPDATE ON reviews.review_case FOR EACH ROW EXECUTE FUNCTION reviews.phase1_terminal_evidence();
REVOKE ALL ON ALL FUNCTIONS IN SCHEMA design,catalog,governance,reviews FROM PUBLIC;
COMMIT;
