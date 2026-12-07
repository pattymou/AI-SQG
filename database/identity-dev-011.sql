-- AI-SQG DEV Forward Migration 011: Per-Subject Project Ownership Membership & Least-Privilege RLS Isolation for Shared Identity (csit:*).
-- SCOPE: Isolated local AI-SQG DEV database ONLY (ai_sqg_phase1_dev or disposable restore clone on cluster 'AI-SQG DEV').
-- PRESERVES: All 47 tables, RLS enabled on all 40 project-scoped tables, all M0/Phase1/Wizard/Identity010 guards,
--            strict non-self-review and Separation of Duties, and full legacy dev-* test compatibility.
-- ROLLBACK: database/identity-dev-011-rollback.sql
BEGIN;
DO $$ BEGIN
 IF (current_database()<>'ai_sqg_phase1_dev' AND current_database() !~ '^ai_sqg_phase1_restore_[0-9a-f]{12}$')
    OR current_setting('cluster_name')<>'AI-SQG DEV' THEN
  RAISE EXCEPTION 'Isolated AI-SQG DEV only';
 END IF;
END $$;

-- 1) Update catalog.create_dev_project(text):
--    - For verified Shared Identity (csit:*) sessions, bind governance.project_membership ONLY to the true creator
--      (subject_id = csit:<sub_id>, role = 'ProjectOwner'). Never add db:ai_sqg_p1_observer or shared db:ai_sqg_p1_engineer.
--    - For legacy dev-engineer sessions (no ai_sqg.verified_subject), preserve the exact 4 db:ai_sqg_p1_* memberships.
CREATE OR REPLACE FUNCTION catalog.create_dev_project(project_name text) RETURNS uuid
LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $$
DECLARE
 p uuid := gen_random_uuid();
 claim text;
BEGIN
 IF session_user::text <> 'ai_sqg_p1_engineer' OR length(trim(project_name)) = 0 THEN
  RAISE EXCEPTION 'Engineer DEV only';
 END IF;
 claim := nullif(current_setting('ai_sqg.verified_subject', true), '');
 INSERT INTO catalog.project VALUES(p, trim(project_name));
 IF claim IS NOT NULL THEN
  IF claim !~ '^csit:[A-Za-z0-9._:@-]{1,120}$' THEN
   RAISE EXCEPTION 'Invalid verified subject format';
  END IF;
  INSERT INTO governance.project_membership(project_id, id, subject_id, role)
  VALUES (p, gen_random_uuid(), claim, 'ProjectOwner');
 ELSE
  INSERT INTO governance.project_membership(project_id, id, subject_id, role) VALUES
   (p, gen_random_uuid(), 'db:ai_sqg_p1_engineer', 'DevEngineer'),
   (p, gen_random_uuid(), 'db:ai_sqg_p1_reviewer', 'DevReviewer'),
   (p, gen_random_uuid(), 'db:ai_sqg_p1_acceptance', 'DevAcceptance'),
   (p, gen_random_uuid(), 'db:ai_sqg_p1_release', 'DevRelease');
 END IF;
 INSERT INTO catalog.repository(project_id, id, name, remote_uri)
 VALUES (p, gen_random_uuid(), 'DEV manual catalog', 'urn:ai-sqg:manual:' || p::text);
 PERFORM governance.record_dev_event(p, 'ProjectCreated', p, encode(sha256(convert_to(trim(project_name), 'UTF8')), 'hex'));
 RETURN p;
END $$;

-- 2) Update governance.can_access_project(uuid):
--    - Legacy DB-role sessions (no ai_sqg.verified_subject): exact existing membership check ('db:' || session_user).
--      Observer (ai_sqg_p1_observer) STILL cannot read any project without explicit db:ai_sqg_p1_observer membership.
--    - Verified Shared Identity (csit:*) sessions:
--      * ai_sqg_p1_engineer (write): ONLY explicit project member (ProjectOwner). Other employees / reviewers / admins denied.
--      * ai_sqg_p1_observer (read): Project owner/member OR independently authorized reviewer (non-owner, non-submitter)
--        holding an active role matching a reviewable stage of a csit:* project (or already participated in approval).
--      * ai_sqg_p1_reviewer (Gate1/Gate2): ONLY non-owner, non-submitter with active QualityReviewer role on reviewable csit:* project.
--      * ai_sqg_p1_acceptance (Gate3): ONLY non-owner, non-submitter with active RdAcceptance role on Gate2-approved/Gate3 csit:* project.
--      * ai_sqg_p1_release (FinalRelease): ONLY non-owner, non-submitter, non-prior-gate-approver with active ReleaseApprover on Gate3-approved csit:* project.
--      * RoleAdmin / unmapped roles receive ZERO extra project access.
CREATE OR REPLACE FUNCTION governance.can_access_project(p uuid) RETURNS boolean
LANGUAGE plpgsql STABLE SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $$
DECLARE
 claim text;
 role_user text := session_user::text;
 is_member boolean;
 is_submitter boolean;
 is_csit_project boolean;
BEGIN
 claim := nullif(current_setting('ai_sqg.verified_subject', true), '');
 IF claim IS NULL THEN
  RETURN EXISTS (
   SELECT 1 FROM governance.project_membership m
   WHERE m.project_id = p AND m.subject_id = 'db:' || role_user
  );
 END IF;

 IF claim !~ '^csit:[A-Za-z0-9._:@-]{1,120}$' THEN
  RETURN false;
 END IF;

 IF role_user NOT IN ('ai_sqg_p1_engineer', 'ai_sqg_p1_reviewer', 'ai_sqg_p1_acceptance', 'ai_sqg_p1_release', 'ai_sqg_p1_observer') THEN
  RETURN false;
 END IF;

 is_member := EXISTS (
  SELECT 1 FROM governance.project_membership m
  WHERE m.project_id = p AND m.subject_id = claim
 );

 IF role_user = 'ai_sqg_p1_engineer' THEN
  RETURN is_member;
 END IF;

 IF role_user = 'ai_sqg_p1_observer' AND is_member THEN
  RETURN true;
 END IF;

 -- Independent reviewer/acceptance/release access: strictly non-owner, non-submitter, csit:* projects only.
 is_submitter := EXISTS (
  SELECT 1 FROM design.requirement_intake i
  WHERE i.project_id = p AND i.submitted_by = claim
 );
 IF is_member OR is_submitter THEN
  RETURN false;
 END IF;

 is_csit_project := EXISTS (
  SELECT 1 FROM governance.project_membership m
  WHERE m.project_id = p AND m.subject_id LIKE 'csit:%'
 );
 IF NOT is_csit_project THEN
  RETURN false;
 END IF;

 IF role_user = 'ai_sqg_p1_reviewer' THEN
  RETURN EXISTS (
   SELECT 1 FROM governance.identity_role_assignment r
   WHERE r.subject_id = claim AND r.is_active AND r.role = 'QualityReviewer'
  ) AND (
   EXISTS (
    SELECT 1 FROM reviews.review_case c
    WHERE c.project_id = p AND ((c.gate = 'Gate1' AND c.state = 'AwaitingHuman') OR c.gate = 'Gate2')
   )
   OR EXISTS (
    SELECT 1 FROM governance.approval a
    WHERE a.project_id = p AND a.human_subject_id = claim
   )
  );
 END IF;

 IF role_user = 'ai_sqg_p1_acceptance' THEN
  RETURN EXISTS (
   SELECT 1 FROM governance.identity_role_assignment r
   WHERE r.subject_id = claim AND r.is_active AND r.role = 'RdAcceptance'
  ) AND (
   EXISTS (
    SELECT 1 FROM reviews.review_case c
    WHERE c.project_id = p AND ((c.gate = 'Gate2' AND c.state = 'Approved') OR c.gate = 'Gate3')
   )
   OR EXISTS (
    SELECT 1 FROM governance.approval a
    WHERE a.project_id = p AND a.human_subject_id = claim
   )
  );
 END IF;

 IF role_user = 'ai_sqg_p1_release' THEN
  RETURN EXISTS (
   SELECT 1 FROM governance.identity_role_assignment r
   WHERE r.subject_id = claim AND r.is_active AND r.role = 'ReleaseApprover'
  ) AND NOT EXISTS (
   SELECT 1 FROM governance.approval a
   WHERE a.project_id = p AND a.purpose IN ('DesignBaseline', 'Gate2', 'Gate3')
     AND a.decision = 'Approved' AND a.human_subject_id = claim
  ) AND (
   EXISTS (
    SELECT 1 FROM reviews.review_case c
    WHERE c.project_id = p AND c.gate = 'Gate3' AND c.state = 'Approved'
   )
   OR EXISTS (
    SELECT 1 FROM governance.approval a
    WHERE a.project_id = p AND a.human_subject_id = claim
   )
  );
 END IF;

 -- role_user = 'ai_sqg_p1_observer' (read-only) for independently authorized reviewers
 RETURN
  EXISTS (
   SELECT 1 FROM governance.approval a
   WHERE a.project_id = p AND a.human_subject_id = claim
  )
  OR (
   EXISTS (
    SELECT 1 FROM governance.identity_role_assignment r
    WHERE r.subject_id = claim AND r.is_active AND r.role = 'QualityReviewer'
   )
   AND EXISTS (
    SELECT 1 FROM reviews.review_case c
    WHERE c.project_id = p AND ((c.gate = 'Gate1' AND c.state = 'AwaitingHuman') OR c.gate = 'Gate2')
   )
  )
  OR (
   EXISTS (
    SELECT 1 FROM governance.identity_role_assignment r
    WHERE r.subject_id = claim AND r.is_active AND r.role = 'RdAcceptance'
   )
   AND EXISTS (
    SELECT 1 FROM reviews.review_case c
    WHERE c.project_id = p AND ((c.gate = 'Gate2' AND c.state = 'Approved') OR c.gate = 'Gate3')
   )
  )
  OR (
   EXISTS (
    SELECT 1 FROM governance.identity_role_assignment r
    WHERE r.subject_id = claim AND r.is_active AND r.role = 'ReleaseApprover'
   )
   AND EXISTS (
    SELECT 1 FROM reviews.review_case c
    WHERE c.project_id = p AND c.gate = 'Gate3' AND c.state = 'Approved'
   )
   AND NOT EXISTS (
    SELECT 1 FROM governance.approval a
    WHERE a.project_id = p AND a.purpose IN ('DesignBaseline', 'Gate2', 'Gate3')
      AND a.decision = 'Approved' AND a.human_subject_id = claim
   )
  );
END $$;

-- 3) Backfill per-subject ProjectOwner membership for existing csit:* projects created before Migration 011
--    and remove coarse shared db:ai_sqg_p1_* memberships from those csit:* projects.
INSERT INTO governance.project_membership(project_id, id, subject_id, role)
SELECT DISTINCT src.project_id, gen_random_uuid(), src.subject_id, 'ProjectOwner'
FROM (
 SELECT project_id, actor_subject_id AS subject_id
 FROM governance.audit_log
 WHERE action = 'ProjectCreated' AND actor_subject_id ~ '^csit:[A-Za-z0-9._:@-]{1,120}$'
 UNION
 SELECT project_id, submitted_by AS subject_id
 FROM design.requirement_intake
 WHERE submitted_by ~ '^csit:[A-Za-z0-9._:@-]{1,120}$'
) src
WHERE NOT EXISTS (
 SELECT 1 FROM governance.project_membership m
 WHERE m.project_id = src.project_id AND m.subject_id = src.subject_id AND m.role = 'ProjectOwner'
);

DELETE FROM governance.project_membership m
WHERE m.subject_id IN ('db:ai_sqg_p1_engineer', 'db:ai_sqg_p1_reviewer', 'db:ai_sqg_p1_acceptance', 'db:ai_sqg_p1_release')
  AND EXISTS (
   SELECT 1 FROM governance.project_membership own
   WHERE own.project_id = m.project_id AND own.subject_id ~ '^csit:[A-Za-z0-9._:@-]{1,120}$' AND own.role = 'ProjectOwner'
  );

-- 4) Preserve least-privilege EXECUTE grants on updated functions.
REVOKE ALL ON FUNCTION catalog.create_dev_project(text) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION catalog.create_dev_project(text) TO ai_sqg_p1_engineer;
REVOKE ALL ON FUNCTION governance.can_access_project(uuid) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION governance.can_access_project(uuid)
 TO ai_sqg_p1_engineer, ai_sqg_p1_reviewer, ai_sqg_p1_acceptance, ai_sqg_p1_release, ai_sqg_p1_observer;

COMMIT;
