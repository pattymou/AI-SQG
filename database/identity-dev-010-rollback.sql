-- AI-SQG DEV Rollback for Migration 010.
-- Restores exact wizard-dev-009 trigger functions and removes only the 3 additive identity tables.
-- Leaves ALL 44 original tables and ALL existing cases 100% untouched.
BEGIN;
DO $$ BEGIN
 IF (current_database()<>'ai_sqg_phase1_dev' AND current_database() !~ '^ai_sqg_phase1_restore_[0-9a-f]{12}$')
    OR current_setting('cluster_name')<>'AI-SQG DEV' THEN
  RAISE EXCEPTION 'Isolated AI-SQG DEV only';
 END IF;
END $$;

CREATE OR REPLACE FUNCTION governance.record_dev_event(p uuid,action_name text,target uuid,digest text) RETURNS void
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,pg_temp AS $$
DECLARE subject text;
BEGIN
 subject:=governance.dev_subject();
 IF subject IS NULL OR NOT governance.can_access_project(p) THEN RAISE EXCEPTION 'Unauthorized DEV event'; END IF;
 INSERT INTO governance.audit_log(project_id,id,actor_subject_id,action,target_id,after_digest,correlation_id,recorded_at)
 VALUES(p,gen_random_uuid(),subject,action_name,target,digest,gen_random_uuid(),clock_timestamp());
END $$;

CREATE OR REPLACE FUNCTION governance.is_engineer_basis(p uuid,b uuid) RETURNS boolean LANGUAGE sql STABLE AS $$
 SELECT current_database()='ai_sqg_phase1_dev' AND current_setting('cluster_name')='AI-SQG DEV' AND EXISTS(
 SELECT 1 FROM design.design_baseline x JOIN design.design_version v ON (v.project_id,v.id)=(x.project_id,x.design_version_id)
 WHERE x.project_id=p AND x.id=b AND x.baseline_kind='EngineerConfirmedDEV' AND x.approval_id IS NULL
 AND x.design_digest=v.content_digest AND x.confirmed_by='dev-engineer' AND x.confirmed_at<=clock_timestamp() AND x.confirmation_digest IS NOT NULL)
$$;

CREATE OR REPLACE FUNCTION design.validate_engineer_input(p uuid,b uuid,v uuid,d text,who text,at_time timestamptz,proof text) RETURNS void LANGUAGE plpgsql AS $$
BEGIN
 IF current_database()<>'ai_sqg_phase1_dev' OR current_setting('cluster_name')<>'AI-SQG DEV' OR governance.dev_subject() IS DISTINCT FROM 'dev-engineer'
 OR who IS DISTINCT FROM governance.dev_subject() OR at_time>clock_timestamp() OR proof IS NULL OR proof !~ '^[0-9a-f]{64}$'
 OR NOT EXISTS(SELECT 1 FROM design.design_version x JOIN design.requirement_intake i ON (i.project_id,i.id)=(x.project_id,x.intake_id)
 JOIN reviews.review_case c ON c.project_id=i.project_id AND c.intake_id=i.id AND c.gate='Gate1'
 WHERE x.project_id=p AND x.id=v AND x.content_digest=d AND i.submitted_by=who AND c.state IN ('EngineerConfirmed','Developing')
 AND x.version=(SELECT max(y.version) FROM design.design_version y WHERE y.project_id=p AND y.intake_id=i.id))
 OR NOT EXISTS(SELECT 1 FROM design.version_artifact l JOIN design.design_artifact a ON (a.project_id,a.id)=(l.project_id,l.artifact_id)
 WHERE l.project_id=p AND l.design_version_id=v AND a.author_subject='LOCAL-GUIDED/1.0（非AI）' AND a.confirmation='EngineerConfirmed' AND a.confirmed_by=who)
 OR NOT EXISTS(SELECT 1 FROM design.version_proposal WHERE project_id=p AND design_version_id=v)
 THEN RAISE EXCEPTION 'Exact engineer-owned frozen DEV design confirmation required; not a quality approval'; END IF;
END $$;

CREATE OR REPLACE FUNCTION governance.phase1_approval_actor() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE allowed boolean;
BEGIN
 IF governance.dev_subject() IS NOT NULL THEN
  allowed:=(session_user::text='ai_sqg_p1_reviewer' AND NEW.purpose IN ('DesignBaseline','Gate2')) OR
           (session_user::text='ai_sqg_p1_acceptance' AND NEW.purpose='Gate3') OR
           (session_user::text='ai_sqg_p1_release' AND NEW.purpose='FinalRelease');
  IF NOT allowed OR NEW.human_subject_id<>governance.dev_subject() OR NEW.submitted_by<> 'dev-engineer' OR NEW.submitted_by=NEW.human_subject_id
  THEN RAISE EXCEPTION 'DEV actor/purpose separation required'; END IF;
  IF NEW.purpose='DesignBaseline' AND NOT EXISTS(SELECT 1 FROM design.design_version v JOIN design.requirement_intake i ON (i.project_id,i.id)=(v.project_id,v.intake_id)
    JOIN reviews.review_case c ON c.project_id=i.project_id AND c.intake_id=i.id AND c.gate='Gate1'
    JOIN reviews.review_run r ON r.project_id=c.project_id AND r.review_case_id=c.id AND r.design_version_id=v.id
    WHERE v.project_id=NEW.project_id AND v.id=NEW.design_version_id AND i.submitted_by=NEW.submitted_by AND r.baseline_id=NEW.baseline_id AND r.design_digest=NEW.design_digest AND r.status='Completed')
  THEN RAISE EXCEPTION 'Exact submitted design required'; END IF;
  IF NEW.purpose IN ('Gate2','Gate3') AND NOT EXISTS(SELECT 1 FROM reviews.review_run r JOIN reviews.review_case c ON (c.project_id,c.id)=(r.project_id,r.review_case_id)
    WHERE r.project_id=NEW.project_id AND r.id=NEW.target_id AND r.gate=NEW.purpose AND c.state='AwaitingHuman'
      AND r.version=(SELECT max(x.version) FROM reviews.review_run x WHERE x.project_id=r.project_id AND x.review_case_id=r.review_case_id))
  THEN RAISE EXCEPTION 'Only the current awaiting run may receive a decision'; END IF;
  IF NEW.purpose='Gate2' AND NEW.decision='Approved' THEN
   IF coalesce((NEW.reason::jsonb->>'manualDesignQualitySecurityReview')::boolean,false) IS NOT TRUE
      OR coalesce((NEW.reason::jsonb->>'majorChange')::boolean,false)
      OR EXISTS(SELECT 1 FROM reviews.finding f WHERE f.project_id=NEW.project_id AND f.review_run_id=NEW.target_id AND f.severity IN ('High','Critical'))
   THEN RAISE EXCEPTION 'Manual conformance review and no blocking issues required'; END IF;
  END IF;
  IF NEW.purpose='Gate3' AND NEW.decision='Approved' AND NOT EXISTS(SELECT 1 FROM reviews.acceptance_session x WHERE x.project_id=NEW.project_id AND x.review_run_id=NEW.target_id AND x.rd_subject_id=NEW.human_subject_id AND x.outcome='Accepted')
  THEN RAISE EXCEPTION 'Actual RD acceptance evidence required'; END IF;
 END IF;RETURN NEW;
END $$;

CREATE OR REPLACE FUNCTION design.phase1_draft_write() RETURNS trigger LANGUAGE plpgsql AS $$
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

CREATE OR REPLACE FUNCTION catalog.phase1_internal_module() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
 IF session_user::text='ai_sqg_p1_engineer' AND (NEW.classification<>'Internal' OR NEW.owner_subject_id<>governance.dev_subject())
 THEN RAISE EXCEPTION 'Registration is internal and actor-bound; promotion requires separate approval'; END IF;
 RETURN NEW;
END $$;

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

DROP TRIGGER IF EXISTS identity_role_history_no_mutate ON governance.identity_role_history;
DROP TRIGGER IF EXISTS identity_role_sod ON governance.identity_role_assignment;
DROP TABLE IF EXISTS governance.identity_role_history;
DROP TABLE IF EXISTS governance.identity_role_assignment;
DROP TABLE IF EXISTS governance.verified_identity;
DROP FUNCTION IF EXISTS governance.identity_role_history_immutable();
DROP FUNCTION IF EXISTS governance.enforce_identity_role_sod();
DROP FUNCTION IF EXISTS governance.effective_subject();
COMMIT;
