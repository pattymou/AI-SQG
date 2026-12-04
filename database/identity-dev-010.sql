-- AI-SQG DEV Forward Migration 010: Verified Shared Identity Directory, Role Assignments, Append-Only Audit History, and Real Subject Support.
-- SCOPE: Isolated local AI-SQG DEV database ONLY (ai_sqg_phase1_dev or disposable restore clone on cluster 'AI-SQG DEV').
-- PRESERVES: All 44 existing tables byte-for-byte untouched, all M0 guards, all existing cases, and strict Separation of Duties.
-- ROLLBACK: database/identity-dev-010-rollback.sql
BEGIN;
DO $$ BEGIN
 IF (current_database()<>'ai_sqg_phase1_dev' AND current_database() !~ '^ai_sqg_phase1_restore_[0-9a-f]{12}$')
    OR current_setting('cluster_name')<>'AI-SQG DEV' THEN
  RAISE EXCEPTION 'Isolated AI-SQG DEV only';
 END IF;
END $$;

-- 1) Minimal additive table #1: Verified employees who have completed OIDC sign-in (created server-side only; zero roles by default).
CREATE TABLE IF NOT EXISTS governance.verified_identity (
 subject_id text PRIMARY KEY CHECK (subject_id ~ '^csit:[A-Za-z0-9._:@-]{1,120}$'),
 issuer text NOT NULL CHECK (length(trim(issuer)) BETWEEN 1 AND 300),
 account text NOT NULL CHECK (length(trim(account)) BETWEEN 1 AND 128),
 display_name text NOT NULL CHECK (length(trim(display_name)) BETWEEN 1 AND 200),
 email text,
 is_active boolean NOT NULL DEFAULT true,
 first_seen_at timestamptz NOT NULL DEFAULT clock_timestamp(),
 last_seen_at timestamptz NOT NULL DEFAULT clock_timestamp()
);
CREATE INDEX IF NOT EXISTS verified_identity_account_idx
 ON governance.verified_identity(lower(account));

-- 2) Minimal additive table #2: Current & historical role assignment records for Shared Identity subjects.
CREATE TABLE IF NOT EXISTS governance.identity_role_assignment (
 id uuid PRIMARY KEY,
 subject_id text NOT NULL REFERENCES governance.verified_identity(subject_id),
 account text NOT NULL CHECK (length(trim(account)) BETWEEN 1 AND 128),
 display_name text NOT NULL CHECK (length(trim(display_name)) BETWEEN 1 AND 200),
 role text NOT NULL CHECK (role IN ('QualityReviewer','RdAcceptance','ReleaseApprover','RoleAdmin')),
 is_active boolean NOT NULL DEFAULT true,
 assigned_by_subject text NOT NULL CHECK (length(trim(assigned_by_subject)) BETWEEN 1 AND 128),
 assigned_by_account text NOT NULL CHECK (length(trim(assigned_by_account)) BETWEEN 1 AND 128),
 assigned_at timestamptz NOT NULL DEFAULT clock_timestamp(),
 revoked_by_subject text,
 revoked_by_account text,
 revoked_at timestamptz,
 reason text NOT NULL DEFAULT '',
 CHECK (
  (is_active = true AND revoked_by_subject IS NULL AND revoked_by_account IS NULL AND revoked_at IS NULL) OR
  (is_active = false AND revoked_by_subject IS NOT NULL AND revoked_by_account IS NOT NULL AND revoked_at IS NOT NULL)
 )
);
CREATE UNIQUE INDEX IF NOT EXISTS identity_role_active_once
 ON governance.identity_role_assignment(subject_id, role) WHERE is_active;
CREATE INDEX IF NOT EXISTS identity_role_account_idx
 ON governance.identity_role_assignment(lower(account), is_active);

-- 3) Minimal additive table #3: Append-only immutable audit history for every grant/revoke operation.
CREATE TABLE IF NOT EXISTS governance.identity_role_history (
 id uuid PRIMARY KEY,
 assignment_id uuid NOT NULL REFERENCES governance.identity_role_assignment(id),
 subject_id text NOT NULL REFERENCES governance.verified_identity(subject_id),
 account text NOT NULL CHECK (length(trim(account)) BETWEEN 1 AND 128),
 display_name text NOT NULL CHECK (length(trim(display_name)) BETWEEN 1 AND 200),
 role text NOT NULL CHECK (role IN ('QualityReviewer','RdAcceptance','ReleaseApprover','RoleAdmin')),
 action text NOT NULL CHECK (action IN ('Granted','Revoked')),
 actor_subject text NOT NULL CHECK (length(trim(actor_subject)) BETWEEN 1 AND 128),
 actor_account text NOT NULL CHECK (length(trim(actor_account)) BETWEEN 1 AND 128),
 reason text NOT NULL DEFAULT '',
 recorded_at timestamptz NOT NULL DEFAULT clock_timestamp()
);
CREATE INDEX IF NOT EXISTS identity_role_history_time_idx
 ON governance.identity_role_history(recorded_at DESC);

-- 4) DB-level Separation of Duties trigger on role assignment (ReleaseApprover CANNOT coexist with Gate reviewer roles).
CREATE OR REPLACE FUNCTION governance.enforce_identity_role_sod() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
 IF NEW.is_active THEN
  IF NEW.role = 'ReleaseApprover' AND EXISTS (
    SELECT 1 FROM governance.identity_role_assignment x
    WHERE x.subject_id = NEW.subject_id AND x.is_active AND x.id <> NEW.id
      AND x.role IN ('QualityReviewer','RdAcceptance')
  ) THEN
   RAISE EXCEPTION 'SoD violation: ReleaseApprover cannot simultaneously hold QualityReviewer or RdAcceptance';
  END IF;
  IF NEW.role IN ('QualityReviewer','RdAcceptance') AND EXISTS (
    SELECT 1 FROM governance.identity_role_assignment x
    WHERE x.subject_id = NEW.subject_id AND x.is_active AND x.id <> NEW.id
      AND x.role = 'ReleaseApprover'
  ) THEN
   RAISE EXCEPTION 'SoD violation: QualityReviewer/RdAcceptance cannot simultaneously hold ReleaseApprover';
  END IF;
 END IF;
 RETURN NEW;
END $$;
DROP TRIGGER IF EXISTS identity_role_sod ON governance.identity_role_assignment;
CREATE TRIGGER identity_role_sod BEFORE INSERT OR UPDATE ON governance.identity_role_assignment
 FOR EACH ROW EXECUTE FUNCTION governance.enforce_identity_role_sod();

-- 5) Append-only immutability trigger on governance.identity_role_history.
CREATE OR REPLACE FUNCTION governance.identity_role_history_immutable() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
 RAISE EXCEPTION 'governance.identity_role_history is append-only; UPDATE and DELETE are prohibited';
END $$;
DROP TRIGGER IF EXISTS identity_role_history_no_mutate ON governance.identity_role_history;
CREATE TRIGGER identity_role_history_no_mutate BEFORE UPDATE OR DELETE ON governance.identity_role_history
 FOR EACH ROW EXECUTE FUNCTION governance.identity_role_history_immutable();

-- 6) Server-verified subject helper: retains exact legacy dev-* behavior while supporting verified csit:<subject> identities.
-- Project RLS (governance.can_access_project) remains strictly bound to session_user (operation-scoped DB roles).
CREATE OR REPLACE FUNCTION governance.effective_subject() RETURNS text LANGUAGE plpgsql STABLE AS $$
DECLARE claim text;
BEGIN
 claim := nullif(current_setting('ai_sqg.verified_subject', true), '');
 IF claim IS NOT NULL THEN
  IF claim !~ '^csit:[A-Za-z0-9._:@-]{1,120}$' THEN
   RAISE EXCEPTION 'Invalid verified subject format';
  END IF;
  RETURN claim;
 END IF;
 RETURN governance.dev_subject();
END $$;

-- 7) Least-privilege grants:
-- Existing 5 operational roles get SELECT ONLY on the 3 new tables (cannot self-grant or revoke roles).
GRANT SELECT ON governance.verified_identity, governance.identity_role_assignment, governance.identity_role_history
 TO ai_sqg_p1_engineer, ai_sqg_p1_reviewer, ai_sqg_p1_acceptance, ai_sqg_p1_release, ai_sqg_p1_observer;
REVOKE ALL ON FUNCTION governance.effective_subject(), governance.enforce_identity_role_sod(), governance.identity_role_history_immutable() FROM PUBLIC;
GRANT EXECUTE ON FUNCTION governance.effective_subject()
 TO ai_sqg_p1_engineer, ai_sqg_p1_reviewer, ai_sqg_p1_acceptance, ai_sqg_p1_release, ai_sqg_p1_observer;

-- Grant minimal scoped permissions to ai_sqg_p1_role_admin (ONLY if role exists on cluster).
DO $$ BEGIN
 IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'ai_sqg_p1_role_admin') THEN
  EXECUTE format('GRANT CONNECT ON DATABASE %I TO ai_sqg_p1_role_admin', current_database());
  GRANT USAGE ON SCHEMA governance TO ai_sqg_p1_role_admin;
  GRANT SELECT, INSERT ON governance.verified_identity, governance.identity_role_assignment, governance.identity_role_history TO ai_sqg_p1_role_admin;
  GRANT UPDATE(account, display_name, email, is_active, last_seen_at) ON governance.verified_identity TO ai_sqg_p1_role_admin;
  GRANT UPDATE(is_active, revoked_by_subject, revoked_by_account, revoked_at, reason) ON governance.identity_role_assignment TO ai_sqg_p1_role_admin;
 END IF;
END $$;

-- 8) Non-breaking update to governance.record_dev_event to attribute audit events to effective_subject().
CREATE OR REPLACE FUNCTION governance.record_dev_event(p uuid,action_name text,target uuid,digest text) RETURNS void
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,pg_temp AS $$
DECLARE subject text;
BEGIN
 subject:=governance.effective_subject();
 IF governance.dev_subject() IS NULL OR subject IS NULL OR NOT governance.can_access_project(p) THEN
  RAISE EXCEPTION 'Unauthorized event';
 END IF;
 INSERT INTO governance.audit_log(project_id,id,actor_subject_id,action,target_id,after_digest,correlation_id,recorded_at)
 VALUES(p,gen_random_uuid(),subject,action_name,target,digest,gen_random_uuid(),clock_timestamp());
END $$;

-- 9) Update engineer confirmation & approval triggers to compare against governance.effective_subject()
-- while preserving: (a) session_user operation isolation, (b) NEW.submitted_by <> NEW.human_subject_id (no self-review),
-- and (c) FinalRelease approver <> Gate1/2/3 approvers (in governance.validate_release).
CREATE OR REPLACE FUNCTION governance.is_engineer_basis(p uuid,b uuid) RETURNS boolean LANGUAGE sql STABLE AS $$
 SELECT (current_database()='ai_sqg_phase1_dev' OR current_database() ~ '^ai_sqg_phase1_restore_[0-9a-f]{12}$')
  AND current_setting('cluster_name')='AI-SQG DEV' AND EXISTS(
  SELECT 1 FROM design.design_baseline x JOIN design.design_version v ON (v.project_id,v.id)=(x.project_id,x.design_version_id)
  JOIN design.requirement_intake i ON (i.project_id,i.id)=(v.project_id,v.intake_id)
  WHERE x.project_id=p AND x.id=b AND x.baseline_kind='EngineerConfirmedDEV' AND x.approval_id IS NULL
   AND x.design_digest=v.content_digest AND x.confirmed_by=i.submitted_by AND x.confirmed_at<=clock_timestamp() AND x.confirmation_digest IS NOT NULL)
$$;

CREATE OR REPLACE FUNCTION design.validate_engineer_input(p uuid,b uuid,v uuid,d text,who text,at_time timestamptz,proof text) RETURNS void LANGUAGE plpgsql AS $$
BEGIN
 IF (current_database()<>'ai_sqg_phase1_dev' AND current_database() !~ '^ai_sqg_phase1_restore_[0-9a-f]{12}$')
  OR current_setting('cluster_name')<>'AI-SQG DEV'
  OR governance.dev_subject() IS DISTINCT FROM 'dev-engineer'
  OR who IS DISTINCT FROM governance.effective_subject() OR at_time>clock_timestamp() OR proof IS NULL OR proof !~ '^[0-9a-f]{64}$'
  OR NOT EXISTS(SELECT 1 FROM design.design_version x JOIN design.requirement_intake i ON (i.project_id,i.id)=(x.project_id,x.intake_id)
   JOIN reviews.review_case c ON c.project_id=i.project_id AND c.intake_id=i.id AND c.gate='Gate1'
   WHERE x.project_id=p AND x.id=v AND x.content_digest=d AND i.submitted_by=who AND c.state IN ('EngineerConfirmed','Developing')
    AND x.version=(SELECT max(y.version) FROM design.design_version y WHERE y.project_id=p AND y.intake_id=i.id))
  OR NOT EXISTS(SELECT 1 FROM design.version_artifact l JOIN design.design_artifact a ON (a.project_id,a.id)=(l.project_id,l.artifact_id)
   WHERE l.project_id=p AND l.design_version_id=v AND a.author_subject='LOCAL-GUIDED/1.0（非AI）' AND a.confirmation='EngineerConfirmed' AND a.confirmed_by=who)
  OR NOT EXISTS(SELECT 1 FROM design.version_proposal WHERE project_id=p AND design_version_id=v)
 THEN RAISE EXCEPTION 'Exact engineer-owned frozen design confirmation required; not a quality approval'; END IF;
END $$;

CREATE OR REPLACE FUNCTION governance.phase1_approval_actor() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE allowed boolean; actor_sub text;
BEGIN
 IF governance.dev_subject() IS NOT NULL THEN
  actor_sub := governance.effective_subject();
  allowed:=(session_user::text='ai_sqg_p1_reviewer' AND NEW.purpose IN ('DesignBaseline','Gate2')) OR
           (session_user::text='ai_sqg_p1_acceptance' AND NEW.purpose='Gate3') OR
           (session_user::text='ai_sqg_p1_release' AND NEW.purpose='FinalRelease');
  IF NOT allowed OR NEW.human_subject_id<>actor_sub OR length(trim(NEW.submitted_by))=0 OR NEW.submitted_by=NEW.human_subject_id
  THEN RAISE EXCEPTION 'Actor/purpose separation and independent non-self review required'; END IF;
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
 END IF;
 RETURN NEW;
END $$;

CREATE OR REPLACE FUNCTION design.phase1_draft_write() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE intake uuid;
BEGIN
 IF session_user::text NOT IN ('ai_sqg_p1_engineer','ai_sqg_p1_reviewer','ai_sqg_p1_observer') THEN RETURN NEW; END IF;
 IF session_user::text<>'ai_sqg_p1_engineer' THEN RAISE EXCEPTION 'Engineer draft only'; END IF;
 PERFORM pg_advisory_xact_lock(hashtextextended(NEW.project_id::text,0));
 IF TG_TABLE_NAME='requirement_intake' THEN
  IF NEW.submitted_by<>governance.effective_subject() THEN RAISE EXCEPTION 'Intake submitter mismatch'; END IF;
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
 IF session_user::text='ai_sqg_p1_engineer' AND (NEW.classification<>'Internal' OR NEW.owner_subject_id<>governance.effective_subject())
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
   WHERE r.project_id=NEW.project_id AND r.review_case_id=NEW.id AND a.purpose=required_purpose AND a.human_subject_id=governance.effective_subject()
   AND (NEW.gate='Gate1' OR a.target_id=r.id)
   AND r.version=(SELECT max(v.version) FROM reviews.review_run v WHERE v.project_id=r.project_id AND v.review_case_id=r.review_case_id)
   AND ((NEW.state='ChangesRequested' AND a.decision='ChangesRequested') OR (NEW.state='Approved' AND a.decision='Approved'
   AND (NEW.gate<>'Gate1' OR EXISTS(SELECT 1 FROM design.design_baseline b WHERE b.project_id=a.project_id AND b.approval_id=a.id)))))
  THEN RAISE EXCEPTION 'Terminal state requires exact decision evidence'; END IF;
 END IF;
 RETURN NEW;
END $$;



CREATE OR REPLACE FUNCTION design.engineer_insert_guard() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
 IF governance.dev_subject()='dev-engineer' AND NEW.baseline_kind<>'EngineerConfirmedDEV' THEN
  RAISE EXCEPTION 'Engineer cannot create a human-approved baseline';
 END IF;
 IF NEW.baseline_kind='EngineerConfirmedDEV' AND (governance.dev_subject() IS DISTINCT FROM 'dev-engineer' OR NEW.confirmed_by IS DISTINCT FROM governance.effective_subject()) THEN
  RAISE EXCEPTION 'Trusted engineer identity required';
 END IF;
 RETURN NEW;
END $$;

CREATE OR REPLACE FUNCTION reviews.phase1_case_transition() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE who text:=governance.dev_subject();
BEGIN
 IF TG_OP='UPDATE' AND governance.dev_subject()='dev-engineer' AND OLD.gate='Gate1' AND OLD.state='AwaitingHuman' AND NEW.state='ChangesRequested' THEN
  IF (NEW.project_id,NEW.id,NEW.intake_id,NEW.gate) IS DISTINCT FROM (OLD.project_id,OLD.id,OLD.intake_id,OLD.gate) OR NEW.row_version<>OLD.row_version+1 OR NEW.wizard_step<>2
  OR NOT EXISTS(SELECT 1 FROM design.requirement_intake i WHERE i.project_id=OLD.project_id AND i.id=OLD.intake_id AND i.submitted_by=governance.effective_subject())
  OR EXISTS(SELECT 1 FROM design.design_baseline b JOIN design.design_version v ON (v.project_id,v.id)=(b.project_id,b.design_version_id) WHERE v.project_id=OLD.project_id AND v.intake_id=OLD.intake_id AND v.version=(SELECT max(latest.version) FROM design.design_version latest WHERE latest.project_id=v.project_id AND latest.intake_id=v.intake_id))
  THEN RAISE EXCEPTION 'Only original engineer may withdraw a pending unbaselined DEV design'; END IF;RETURN NEW;
 END IF;
 IF TG_OP='UPDATE' AND NEW.gate='Gate1' AND OLD.state IN ('Draft','ChangesRequested','EngineerConfirmed') AND NEW.state IN ('EngineerConfirmed','Developing') THEN
  IF governance.dev_subject() IS DISTINCT FROM 'dev-engineer' OR NEW.row_version<>OLD.row_version+1 OR NEW.wizard_step<>4 OR
   (NEW.project_id,NEW.id,NEW.intake_id,NEW.gate) IS DISTINCT FROM (OLD.project_id,OLD.id,OLD.intake_id,OLD.gate) OR
   (NEW.state='Developing' AND OLD.state<>'EngineerConfirmed') OR NOT EXISTS(
     SELECT 1 FROM design.design_baseline b JOIN design.design_version v ON (v.project_id,v.id)=(b.project_id,b.design_version_id)
     WHERE v.project_id=NEW.project_id AND v.intake_id=NEW.intake_id AND governance.is_engineer_basis(b.project_id,b.id)
     AND v.version=(SELECT max(x.version) FROM design.design_version x WHERE x.project_id=v.project_id AND x.intake_id=v.intake_id))
  THEN RAISE EXCEPTION 'Engineer confirmation/development transition requires exact persisted design'; END IF;RETURN NEW;
 END IF;
 IF who IS NULL THEN RETURN NEW; END IF;
 IF who IN ('dev-observer','dev-release') THEN RAISE EXCEPTION 'No review case mutation permission'; END IF;
 IF TG_OP='UPDATE' THEN
  IF (NEW.project_id,NEW.id,NEW.intake_id,NEW.gate) IS DISTINCT FROM (OLD.project_id,OLD.id,OLD.intake_id,OLD.gate) OR NEW.row_version<>OLD.row_version+1
  THEN RAISE EXCEPTION 'Immutable case identity/version'; END IF;
  IF NEW.gate='Gate1' THEN
   IF who='dev-engineer' AND OLD.state IN ('Draft','ChangesRequested') AND NEW.state IN ('Draft','ChangesRequested','AwaitingHuman') THEN RETURN NEW; END IF;
   IF who='dev-reviewer' AND OLD.state='AwaitingHuman' AND NEW.state IN ('Approved','ChangesRequested') THEN RETURN NEW; END IF;
   IF who='dev-reviewer' AND OLD.state IN ('Approved','Developing') AND NEW.state='ChangesRequested' AND EXISTS(
    SELECT 1 FROM reviews.design_conformance c JOIN reviews.conformance_difference d ON d.project_id=c.project_id AND d.conformance_id=c.id JOIN reviews.review_run r ON (r.project_id,r.id)=(c.project_id,c.review_run_id)
    JOIN reviews.review_case rc ON (rc.project_id,rc.id)=(r.project_id,r.review_case_id)
    WHERE rc.project_id=NEW.project_id AND rc.intake_id=NEW.intake_id AND rc.gate='Gate2' AND rc.state='ChangesRequested' AND d.is_major)
   THEN RETURN NEW; END IF;
  ELSIF NEW.gate='Gate2' THEN
   IF who='dev-engineer' AND OLD.state IN ('Draft','ChangesRequested','Approved') AND NEW.state IN ('AwaitingHuman','ChangesRequested') THEN RETURN NEW; END IF;
   IF who='dev-reviewer' AND OLD.state='AwaitingHuman' AND NEW.state IN ('Approved','ChangesRequested') THEN RETURN NEW; END IF;
   IF who='dev-acceptance' AND OLD.state IN ('Approved','Developing') AND NEW.state='ChangesRequested' AND EXISTS(SELECT 1 FROM reviews.review_case c WHERE c.project_id=NEW.project_id AND c.intake_id=NEW.intake_id AND c.gate='Gate3' AND c.state='ChangesRequested') THEN RETURN NEW; END IF;
  ELSIF NEW.gate='Gate3' THEN
   IF who='dev-acceptance' AND ((OLD.state IN ('Draft','ChangesRequested') AND NEW.state='AwaitingHuman') OR (OLD.state='AwaitingHuman' AND NEW.state IN ('Approved','ChangesRequested'))) THEN RETURN NEW; END IF;
   IF who='dev-engineer' AND NEW.state='ChangesRequested' THEN RETURN NEW; END IF;
  END IF;
 ELSE
  IF who='dev-engineer' AND NEW.gate IN ('Gate1','Gate2') AND NEW.state='Draft' THEN RETURN NEW; END IF;
  IF who='dev-acceptance' AND NEW.gate='Gate3' AND NEW.state='Draft' THEN RETURN NEW; END IF;
 END IF;
 RAISE EXCEPTION 'Invalid actor, stage or state transition';
END $$;

COMMIT;
