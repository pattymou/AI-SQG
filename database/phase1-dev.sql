-- Phase1 DEV only; preserves all M0 guards. No production identity or policy approval.
BEGIN;
DO $$ BEGIN
 IF current_database()<>'ai_sqg_phase1_dev' OR current_setting('cluster_name')<>'AI-SQG DEV' THEN
  RAISE EXCEPTION 'AI-SQG Phase1 local DEV only'; END IF;
END $$;
CREATE FUNCTION governance.dev_subject() RETURNS text LANGUAGE sql STABLE AS $$
 SELECT CASE session_user::text WHEN 'ai_sqg_p1_engineer' THEN 'dev-engineer'
 WHEN 'ai_sqg_p1_reviewer' THEN 'dev-reviewer' WHEN 'ai_sqg_p1_observer' THEN 'dev-observer' END
$$;
CREATE FUNCTION governance.record_dev_event(p uuid,action_name text,target uuid,digest text) RETURNS void
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,pg_temp AS $$
DECLARE subject text;
BEGIN
 subject:=governance.dev_subject();
 IF subject IS NULL OR NOT governance.can_access_project(p) THEN RAISE EXCEPTION 'Unauthorized DEV event'; END IF;
 INSERT INTO governance.audit_log(project_id,id,actor_subject_id,action,target_id,after_digest,correlation_id,recorded_at)
 VALUES(p,gen_random_uuid(),subject,action_name,target,digest,gen_random_uuid(),clock_timestamp());
END $$;
CREATE FUNCTION catalog.create_dev_project(project_name text) RETURNS uuid
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,pg_temp AS $$
DECLARE p uuid:=gen_random_uuid();
BEGIN
 IF session_user::text<>'ai_sqg_p1_engineer' OR length(trim(project_name))=0 THEN RAISE EXCEPTION 'Engineer DEV only'; END IF;
 INSERT INTO catalog.project VALUES(p,trim(project_name));
 INSERT INTO governance.project_membership(project_id,id,subject_id,role) VALUES
  (p,gen_random_uuid(),'db:ai_sqg_p1_engineer','DevEngineer'),
  (p,gen_random_uuid(),'db:ai_sqg_p1_reviewer','DevReviewer');
 INSERT INTO catalog.repository(project_id,id,name,remote_uri) VALUES(p,gen_random_uuid(),'DEV manual catalog','urn:ai-sqg:manual:'||p::text);
 PERFORM governance.record_dev_event(p,'ProjectCreated',p,repeat('0',64));
 RETURN p;
END $$;
-- Only the dedicated DEV reviewer may write Gate1 decisions; not Gate2/3 or FinalRelease.
CREATE FUNCTION governance.phase1_approval_actor() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
 IF session_user::text IN ('ai_sqg_p1_engineer','ai_sqg_p1_reviewer','ai_sqg_p1_observer') THEN
  IF session_user::text<>'ai_sqg_p1_reviewer' OR NEW.purpose<>'DesignBaseline' OR NEW.human_subject_id<>governance.dev_subject()
    OR NEW.submitted_by=NEW.human_subject_id OR NOT EXISTS(
      SELECT 1 FROM design.design_version v JOIN design.requirement_intake i ON (i.project_id,i.id)=(v.project_id,v.intake_id)
      JOIN reviews.review_case c ON c.project_id=i.project_id AND c.intake_id=i.id AND c.gate='Gate1'
      JOIN reviews.review_run r ON r.project_id=c.project_id AND r.review_case_id=c.id AND r.design_version_id=v.id
      WHERE v.project_id=NEW.project_id AND v.id=NEW.design_version_id AND i.submitted_by=NEW.submitted_by
        AND r.baseline_id=NEW.baseline_id AND r.design_digest=NEW.design_digest AND r.status='Completed')
  THEN RAISE EXCEPTION 'Only exact DEV Gate1 independent reviewer approval allowed'; END IF;
 END IF;
 RETURN NEW;
END $$;
CREATE TRIGGER phase1_actor BEFORE INSERT ON governance.approval FOR EACH ROW EXECUTE FUNCTION governance.phase1_approval_actor();
CREATE FUNCTION reviews.phase1_case_transition() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
 IF session_user::text IN ('ai_sqg_p1_engineer','ai_sqg_p1_reviewer','ai_sqg_p1_observer') THEN
  IF NEW.gate<>'Gate1' OR session_user::text='ai_sqg_p1_observer' THEN RAISE EXCEPTION 'DEV Gate1 only'; END IF;
  IF TG_OP='UPDATE' THEN
   IF (NEW.project_id,NEW.id,NEW.intake_id,NEW.gate) IS DISTINCT FROM (OLD.project_id,OLD.id,OLD.intake_id,OLD.gate)
     OR NEW.row_version<>OLD.row_version+1 THEN RAISE EXCEPTION 'Immutable case identity or invalid version'; END IF;
   IF session_user::text='ai_sqg_p1_engineer' AND (OLD.state NOT IN ('Draft','ChangesRequested') OR NEW.state NOT IN ('Draft','ChangesRequested','AwaitingHuman'))
     THEN RAISE EXCEPTION 'Engineer cannot approve'; END IF;
   IF session_user::text='ai_sqg_p1_reviewer' AND (OLD.state<>'AwaitingHuman' OR NEW.state NOT IN ('ChangesRequested','Approved'))
     THEN RAISE EXCEPTION 'Reviewer transition invalid'; END IF;
  ELSIF session_user::text<>'ai_sqg_p1_engineer' OR NEW.state<>'Draft' THEN RAISE EXCEPTION 'Engineer intake only'; END IF;
 END IF;
 RETURN NEW;
END $$;
CREATE TRIGGER phase1_transition BEFORE INSERT OR UPDATE ON reviews.review_case FOR EACH ROW EXECUTE FUNCTION reviews.phase1_case_transition();
INSERT INTO reviews.review_rule(id,code,name) VALUES('11111111-1111-4111-8111-111111111111','DEV-GATE1','DEV fixture only; not company approved policy');
INSERT INTO reviews.rule_version(id,rule_id,version,content,content_digest,applicability,effective_from)
 VALUES('22222222-2222-4222-8222-222222222222','11111111-1111-4111-8111-111111111111',1,'Explicit engineer confirmation and independent DEV reviewer',repeat('0',64),'DEV only',clock_timestamp());

REVOKE ALL ON ALL FUNCTIONS IN SCHEMA governance,catalog FROM PUBLIC;
REVOKE ALL ON DATABASE ai_sqg_phase1_dev FROM PUBLIC;
GRANT CONNECT ON DATABASE ai_sqg_phase1_dev TO ai_sqg_p1_engineer,ai_sqg_p1_reviewer,ai_sqg_p1_observer;
GRANT USAGE ON SCHEMA catalog,design,reviews,governance TO ai_sqg_p1_engineer,ai_sqg_p1_reviewer,ai_sqg_p1_observer;
GRANT SELECT ON ALL TABLES IN SCHEMA catalog,design,reviews,governance TO ai_sqg_p1_engineer,ai_sqg_p1_reviewer,ai_sqg_p1_observer;
GRANT EXECUTE ON FUNCTION governance.can_access_project(uuid),governance.dev_subject(),governance.check_scope(uuid,uuid,uuid,text),governance.record_dev_event(uuid,text,uuid,text) TO ai_sqg_p1_engineer,ai_sqg_p1_reviewer,ai_sqg_p1_observer;
GRANT EXECUTE ON FUNCTION catalog.create_dev_project(text) TO ai_sqg_p1_engineer;
GRANT INSERT ON catalog.module,catalog.capability,catalog.search_attempt,catalog.search_scope,catalog.search_match,
 design.requirement_intake,design.design_artifact,design.module_proposal,design.design_version,design.version_artifact,design.version_proposal,
 reviews.review_case,reviews.review_run,reviews.run_rule_version TO ai_sqg_p1_engineer;
GRANT UPDATE(name) ON catalog.project TO ai_sqg_p1_engineer;
GRANT UPDATE(state,row_version) ON reviews.review_case TO ai_sqg_p1_engineer,ai_sqg_p1_reviewer;
GRANT INSERT ON governance.approval,design.design_baseline TO ai_sqg_p1_reviewer;
-- No UPDATE/DELETE/TRUNCATE on immutable records, no membership writes, no Gate2/3/final rights.
COMMIT;
