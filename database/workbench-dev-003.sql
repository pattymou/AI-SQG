-- Forward migration for the authorized engineer workbench, local DEV only.
BEGIN;
DO $$ BEGIN IF current_database()<>'ai_sqg_phase1_dev' OR current_setting('cluster_name')<>'AI-SQG DEV' THEN RAISE EXCEPTION 'AI-SQG isolated DEV only'; END IF; END $$;
CREATE OR REPLACE FUNCTION governance.dev_subject() RETURNS text LANGUAGE sql STABLE AS $$
 SELECT CASE session_user::text WHEN 'ai_sqg_p1_engineer' THEN 'dev-engineer' WHEN 'ai_sqg_p1_reviewer' THEN 'dev-reviewer'
 WHEN 'ai_sqg_p1_observer' THEN 'dev-observer' WHEN 'ai_sqg_p1_acceptance' THEN 'dev-acceptance' WHEN 'ai_sqg_p1_release' THEN 'dev-release' END
$$;
CREATE OR REPLACE FUNCTION catalog.create_dev_project(project_name text) RETURNS uuid LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,pg_temp AS $$
DECLARE p uuid:=gen_random_uuid();
BEGIN
 IF session_user::text<>'ai_sqg_p1_engineer' OR length(trim(project_name))=0 THEN RAISE EXCEPTION 'Engineer DEV only'; END IF;
 INSERT INTO catalog.project VALUES(p,trim(project_name));
 INSERT INTO governance.project_membership(project_id,id,subject_id,role) VALUES
 (p,gen_random_uuid(),'db:ai_sqg_p1_engineer','DevEngineer'),(p,gen_random_uuid(),'db:ai_sqg_p1_reviewer','DevReviewer'),
 (p,gen_random_uuid(),'db:ai_sqg_p1_acceptance','DevAcceptance'),(p,gen_random_uuid(),'db:ai_sqg_p1_release','DevRelease');
 INSERT INTO catalog.repository(project_id,id,name,remote_uri) VALUES(p,gen_random_uuid(),'DEV manual catalog','urn:ai-sqg:manual:'||p::text);
 PERFORM governance.record_dev_event(p,'ProjectCreated',p,encode(sha256(convert_to(trim(project_name),'UTF8')),'hex'));RETURN p;
END $$;
INSERT INTO governance.project_membership(project_id,id,subject_id,role)
 SELECT p.id,gen_random_uuid(),x.subject,x.role FROM catalog.project p CROSS JOIN
 (VALUES('db:ai_sqg_p1_acceptance','DevAcceptance'),('db:ai_sqg_p1_release','DevRelease')) x(subject,role)
 WHERE EXISTS(SELECT 1 FROM governance.project_membership m WHERE m.project_id=p.id AND m.subject_id='db:ai_sqg_p1_engineer')
 AND EXISTS(SELECT 1 FROM governance.project_membership m WHERE m.project_id=p.id AND m.subject_id='db:ai_sqg_p1_reviewer')
 ON CONFLICT(project_id,subject_id,role) DO NOTHING;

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
CREATE OR REPLACE FUNCTION governance.phase1_current_decision() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
 IF session_user::text='ai_sqg_p1_reviewer' AND NEW.purpose='DesignBaseline' AND NOT EXISTS(
 SELECT 1 FROM reviews.review_case c JOIN reviews.review_run r ON (r.project_id,r.review_case_id)=(c.project_id,c.id)
 WHERE c.project_id=NEW.project_id AND c.state='AwaitingHuman' AND r.design_version_id=NEW.design_version_id AND r.baseline_id=NEW.baseline_id
 AND r.version=(SELECT max(v.version) FROM reviews.review_run v WHERE v.project_id=c.project_id AND v.review_case_id=c.id))
 THEN RAISE EXCEPTION 'Approval must cover current submitted design'; END IF;RETURN NEW;
END $$;

CREATE OR REPLACE FUNCTION reviews.phase1_case_transition() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE who text:=governance.dev_subject();
BEGIN
 IF who IS NULL THEN RETURN NEW; END IF;
 IF who IN ('dev-observer','dev-release') THEN RAISE EXCEPTION 'No review case mutation permission'; END IF;
 IF TG_OP='UPDATE' THEN
  IF (NEW.project_id,NEW.id,NEW.intake_id,NEW.gate) IS DISTINCT FROM (OLD.project_id,OLD.id,OLD.intake_id,OLD.gate) OR NEW.row_version<>OLD.row_version+1
  THEN RAISE EXCEPTION 'Immutable case identity/version'; END IF;
  IF NEW.gate='Gate1' THEN
   IF who='dev-engineer' AND OLD.state IN ('Draft','ChangesRequested') AND NEW.state IN ('Draft','ChangesRequested','AwaitingHuman') THEN RETURN NEW; END IF;
   IF who='dev-reviewer' AND OLD.state='AwaitingHuman' AND NEW.state IN ('Approved','ChangesRequested') THEN RETURN NEW; END IF;
   IF who='dev-reviewer' AND OLD.state='Approved' AND NEW.state='ChangesRequested' AND EXISTS(
    SELECT 1 FROM reviews.design_conformance c JOIN reviews.conformance_difference d ON d.project_id=c.project_id AND d.conformance_id=c.id JOIN reviews.review_run r ON (r.project_id,r.id)=(c.project_id,c.review_run_id)
    JOIN reviews.review_case rc ON (rc.project_id,rc.id)=(r.project_id,r.review_case_id)
    WHERE rc.project_id=NEW.project_id AND rc.intake_id=NEW.intake_id AND rc.gate='Gate2' AND rc.state='ChangesRequested' AND d.is_major)
   THEN RETURN NEW; END IF;
  ELSIF NEW.gate='Gate2' THEN
   IF who='dev-engineer' AND OLD.state IN ('Draft','ChangesRequested','Approved') AND NEW.state IN ('AwaitingHuman','ChangesRequested') THEN RETURN NEW; END IF;
   IF who='dev-reviewer' AND OLD.state='AwaitingHuman' AND NEW.state IN ('Approved','ChangesRequested') THEN RETURN NEW; END IF;
   IF who='dev-acceptance' AND OLD.state='Approved' AND NEW.state='ChangesRequested' AND EXISTS(SELECT 1 FROM reviews.review_case c WHERE c.project_id=NEW.project_id AND c.intake_id=NEW.intake_id AND c.gate='Gate3' AND c.state='ChangesRequested') THEN RETURN NEW; END IF;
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
CREATE OR REPLACE FUNCTION reviews.phase1_terminal_evidence() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE purpose text;
BEGIN
 IF (governance.dev_subject()='dev-reviewer' AND NEW.gate IN ('Gate1','Gate2')) OR (governance.dev_subject()='dev-acceptance' AND NEW.gate='Gate3') THEN
  IF NEW.state NOT IN ('Approved','ChangesRequested') THEN RETURN NEW; END IF;
  IF NEW.gate='Gate1' AND OLD.state='Approved' AND NEW.state='ChangesRequested' THEN RETURN NEW; END IF;
  purpose:=CASE WHEN NEW.gate='Gate1' THEN 'DesignBaseline' ELSE NEW.gate END;
  IF NOT EXISTS(SELECT 1 FROM reviews.review_run r JOIN governance.approval a ON a.project_id=r.project_id AND a.design_version_id=r.design_version_id AND a.baseline_id=r.baseline_id
   WHERE r.project_id=NEW.project_id AND r.review_case_id=NEW.id AND a.purpose=purpose AND a.human_subject_id=governance.dev_subject()
   AND (NEW.gate='Gate1' OR a.target_id=r.id)
   AND r.version=(SELECT max(v.version) FROM reviews.review_run v WHERE v.project_id=r.project_id AND v.review_case_id=r.review_case_id)
   AND ((NEW.state='ChangesRequested' AND a.decision='ChangesRequested') OR (NEW.state='Approved' AND a.decision='Approved'
   AND (NEW.gate<>'Gate1' OR EXISTS(SELECT 1 FROM design.design_baseline b WHERE b.project_id=a.project_id AND b.approval_id=a.id)))))
  THEN RAISE EXCEPTION 'Terminal state requires exact decision evidence'; END IF;
 END IF;RETURN NEW;
END $$;

CREATE FUNCTION governance.workbench_close_guard() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
 IF governance.dev_subject() IS NOT NULL THEN
  IF governance.dev_subject()<>'dev-release' OR NOT EXISTS(
    SELECT 1 FROM reviews.review_case c JOIN reviews.review_run r ON (r.project_id,r.review_case_id)=(c.project_id,c.id)
    WHERE c.project_id=NEW.project_id AND c.gate='Gate2' AND c.state='Approved' AND r.baseline_id=NEW.baseline_id AND r.revision_id=NEW.revision_id
      AND r.version=(SELECT max(v.version) FROM reviews.review_run v WHERE v.project_id=r.project_id AND v.review_case_id=r.review_case_id)
      AND EXISTS(SELECT 1 FROM reviews.review_case d WHERE d.project_id=c.project_id AND d.intake_id=c.intake_id AND d.gate='Gate1' AND d.state='Approved')
      AND NOT EXISTS(SELECT 1 FROM reviews.finding f WHERE f.project_id=r.project_id AND f.review_run_id=r.id AND f.severity<>'Informational' AND
        (f.severity IN ('High','Critical') OR NOT EXISTS(SELECT 1 FROM reviews.correction_record x WHERE x.project_id=f.project_id AND x.finding_id=f.id AND x.verification_run_id=r.id)))
      AND EXISTS(SELECT 1 FROM reviews.review_case u JOIN reviews.review_run ur ON (ur.project_id,ur.review_case_id)=(u.project_id,u.id)
        JOIN reviews.acceptance_session a ON (a.project_id,a.review_run_id)=(ur.project_id,ur.id)
        JOIN governance.approval qa ON qa.project_id=r.project_id AND qa.target_id=r.id AND qa.purpose='Gate2' AND qa.decision='Approved'
        WHERE u.project_id=c.project_id AND u.intake_id=c.intake_id AND u.gate='Gate3' AND u.state='Approved' AND ur.prerequisite_approval_id=qa.id AND a.outcome='Accepted'))
  THEN RAISE EXCEPTION 'Independent closure, current quality, resolved findings and RD acceptance required'; END IF;
 END IF;RETURN NEW;
END $$;
CREATE TRIGGER workbench_close BEFORE INSERT ON governance.final_release_decision FOR EACH ROW EXECUTE FUNCTION governance.workbench_close_guard();
CREATE TRIGGER phase1_draft BEFORE INSERT ON design.requirement FOR EACH ROW EXECUTE FUNCTION design.phase1_draft_write();

INSERT INTO reviews.review_rule(id,code,name) VALUES
('44444444-4444-4444-8444-444444444441','DEV-STATIC-001','明文憑證靜態規則（非AI）'),
('44444444-4444-4444-8444-444444444442','DEV-STATIC-002','動態執行待人工確認'),
('44444444-4444-4444-8444-444444444443','DEV-STATIC-003','完整重複內容觀察'),
('44444444-4444-4444-8444-444444444444','DEV-RD-001','DEV人工使用情境／復原驗收');
INSERT INTO reviews.rule_version(id,rule_id,version,content,content_digest,applicability,effective_from)
 SELECT ('33333333-3333-4333-8333-33333333333'||n)::uuid,('44444444-4444-4444-8444-44444444444'||n)::uuid,1,
 content,encode(sha256(convert_to(content,'UTF8')),'hex'),'DEV only; not company-approved policy',clock_timestamp()
 FROM (VALUES(1,'Credential assignment observation; redact values; high blocking'),(2,'Dynamic execution signal; inferred, manual confirmation required'),(3,'Exact duplicate source content observation; human judgement required'),(4,'Manual RD scenario and recovery evidence required')) x(n,content);

GRANT CONNECT ON DATABASE ai_sqg_phase1_dev TO ai_sqg_p1_acceptance,ai_sqg_p1_release;
GRANT USAGE ON SCHEMA catalog,design,reviews,governance TO ai_sqg_p1_acceptance,ai_sqg_p1_release;
GRANT SELECT ON ALL TABLES IN SCHEMA catalog,design,reviews,governance TO ai_sqg_p1_acceptance,ai_sqg_p1_release;
GRANT EXECUTE ON FUNCTION governance.can_access_project(uuid),governance.dev_subject(),governance.check_scope(uuid,uuid,uuid,text),governance.record_dev_event(uuid,text,uuid,text) TO ai_sqg_p1_acceptance,ai_sqg_p1_release;
GRANT INSERT ON catalog.repository,catalog.revision,design.requirement,design.design_change_request,reviews.finding,reviews.evidence TO ai_sqg_p1_engineer;
GRANT INSERT ON governance.approval_prerequisite,reviews.design_conformance,reviews.conformance_difference,reviews.correction_record TO ai_sqg_p1_reviewer;
GRANT INSERT ON reviews.review_case,reviews.review_run,reviews.run_rule_version,reviews.acceptance_session,reviews.acceptance_step,governance.approval,governance.approval_prerequisite TO ai_sqg_p1_acceptance;
GRANT UPDATE(state,row_version) ON reviews.review_case TO ai_sqg_p1_acceptance;
GRANT INSERT ON governance.approval,governance.approval_prerequisite,governance.final_release_decision,governance.release_gate TO ai_sqg_p1_release;
GRANT EXECUTE ON FUNCTION governance.validate_release(uuid,uuid),governance.release_is_effective(uuid,uuid,uuid,uuid,text,uuid) TO ai_sqg_p1_release;
REVOKE ALL ON ALL FUNCTIONS IN SCHEMA catalog,design,reviews,governance FROM PUBLIC;
COMMIT;
