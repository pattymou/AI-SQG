-- Owner-authorized DEV workflow revision; never run against another database/cluster.
BEGIN;
DO $$ BEGIN IF current_database()<>'ai_sqg_phase1_dev' OR current_setting('cluster_name')<>'AI-SQG DEV' THEN RAISE EXCEPTION 'Isolated AI-SQG DEV only'; END IF; END $$;
ALTER TABLE design.design_baseline ALTER COLUMN approval_id DROP NOT NULL;
ALTER TABLE design.design_baseline ADD COLUMN baseline_kind text NOT NULL DEFAULT 'HumanApproved';
ALTER TABLE design.design_baseline ADD COLUMN confirmed_by text;
ALTER TABLE design.design_baseline ADD COLUMN confirmed_at timestamptz;
ALTER TABLE design.design_baseline ADD COLUMN confirmation_digest text;
ALTER TABLE design.design_baseline ADD CONSTRAINT baseline_kind_evidence CHECK(
 (baseline_kind='HumanApproved' AND approval_id IS NOT NULL AND confirmed_by IS NULL AND confirmed_at IS NULL AND confirmation_digest IS NULL) OR
 (baseline_kind='EngineerConfirmedDEV' AND approval_id IS NULL AND length(confirmed_by)>0 AND confirmed_at IS NOT NULL AND confirmation_digest ~ '^[0-9a-f]{64}$'));
ALTER TABLE reviews.review_case ADD COLUMN wizard_step integer NOT NULL DEFAULT 1 CHECK(wizard_step BETWEEN 1 AND 4);
DO $$ DECLARE c text; BEGIN
 SELECT conname INTO STRICT c FROM pg_constraint WHERE conrelid='reviews.review_case'::regclass AND contype='c' AND pg_get_constraintdef(oid) LIKE '%state%';
 EXECUTE format('ALTER TABLE reviews.review_case DROP CONSTRAINT %I',c);
END $$;
ALTER TABLE reviews.review_case ADD CONSTRAINT case_state CHECK(state IN ('Draft','InAnalysis','PendingConfirmation','AwaitingHuman','ChangesRequested','Approved','Rejected','Cancelled','EngineerConfirmed','Developing'));
ALTER TABLE reviews.review_run ADD COLUMN engineer_confirmation_digest text CHECK(engineer_confirmation_digest ~ '^[0-9a-f]{64}$');
ALTER TABLE governance.approval ADD COLUMN engineer_confirmation_digest text CHECK(engineer_confirmation_digest ~ '^[0-9a-f]{64}$');
DO $$ DECLARE c text; BEGIN
 SELECT conname INTO STRICT c FROM pg_constraint WHERE conrelid='reviews.review_run'::regclass AND contype='c' AND pg_get_constraintdef(oid) LIKE '%prerequisite_approval_id IS NOT NULL%';
 EXECUTE format('ALTER TABLE reviews.review_run DROP CONSTRAINT %I',c);
END $$;
ALTER TABLE reviews.review_run ADD CONSTRAINT run_design_input CHECK(
 (gate='Gate1' AND revision_id IS NULL AND prerequisite_approval_id IS NULL AND engineer_confirmation_digest IS NULL) OR
 (gate='Gate2' AND revision_id IS NOT NULL AND ((prerequisite_approval_id IS NOT NULL AND engineer_confirmation_digest IS NULL) OR (prerequisite_approval_id IS NULL AND engineer_confirmation_digest IS NOT NULL))) OR
 (gate='Gate3' AND revision_id IS NOT NULL AND prerequisite_approval_id IS NOT NULL AND engineer_confirmation_digest IS NULL));
ALTER TABLE governance.approval ADD CONSTRAINT engineering_input_purpose CHECK(engineer_confirmation_digest IS NULL OR purpose IN ('Gate2','FinalRelease'));

CREATE FUNCTION governance.is_engineer_basis(p uuid,b uuid) RETURNS boolean LANGUAGE sql STABLE AS $$
 SELECT current_database()='ai_sqg_phase1_dev' AND current_setting('cluster_name')='AI-SQG DEV' AND EXISTS(
 SELECT 1 FROM design.design_baseline x JOIN design.design_version v ON (v.project_id,v.id)=(x.project_id,x.design_version_id)
 WHERE x.project_id=p AND x.id=b AND x.baseline_kind='EngineerConfirmedDEV' AND x.approval_id IS NULL
 AND x.design_digest=v.content_digest AND x.confirmed_by='dev-engineer' AND x.confirmed_at<=clock_timestamp() AND x.confirmation_digest IS NOT NULL)
$$;
CREATE FUNCTION design.validate_engineer_input(p uuid,b uuid,v uuid,d text,who text,at_time timestamptz,proof text) RETURNS void LANGUAGE plpgsql AS $$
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

-- Prefix the existing guards with explicit, source-bound DEV branches. Original formal
-- branches remain byte-for-byte after the prefix. No triggers are disabled or dropped.
DO $install$ DECLARE def text; prefix text; BEGIN
 def:=pg_get_functiondef('governance.validate_gate_snapshot()'::regprocedure);
 prefix:=$branch$
 IF TG_TABLE_SCHEMA='design' THEN
  IF NEW.baseline_kind='EngineerConfirmedDEV' THEN
   PERFORM design.validate_engineer_input(NEW.project_id,NEW.id,NEW.design_version_id,NEW.design_digest,NEW.confirmed_by,NEW.confirmed_at,NEW.confirmation_digest);RETURN NEW;
  END IF;
 ELSIF TG_TABLE_SCHEMA='reviews' THEN
  IF NEW.gate='Gate2' AND governance.is_engineer_basis(NEW.project_id,NEW.baseline_id) THEN
   PERFORM governance.check_scope(NEW.project_id,NEW.design_version_id,NEW.baseline_id,NEW.design_digest);
   IF NEW.prerequisite_approval_id IS NOT NULL OR NOT EXISTS(SELECT 1 FROM design.design_baseline b JOIN design.design_version v ON (v.project_id,v.id)=(b.project_id,b.design_version_id)
    JOIN reviews.review_case c ON c.project_id=v.project_id AND c.intake_id=v.intake_id AND c.gate='Gate1'
    WHERE b.project_id=NEW.project_id AND b.id=NEW.baseline_id AND b.confirmation_digest=NEW.engineer_confirmation_digest AND b.confirmed_at<=NEW.started_at AND c.state='Developing'
    AND v.version=(SELECT max(x.version) FROM design.design_version x WHERE x.project_id=v.project_id AND x.intake_id=v.intake_id))
   THEN RAISE EXCEPTION 'Code review requires the current engineer confirmation and fixed digest'; END IF;RETURN NEW;
  END IF;
 ELSIF TG_TABLE_SCHEMA='governance' THEN
  IF NEW.purpose='Gate2' AND governance.is_engineer_basis(NEW.project_id,NEW.baseline_id) THEN
   SELECT * INTO r FROM reviews.review_run WHERE project_id=NEW.project_id AND id=NEW.target_id;
   IF r.id IS NULL OR r.gate<>'Gate2' OR r.status<>'Completed' OR r.completed_at>NEW.decided_at OR
    (r.design_version_id,r.baseline_id,r.design_digest,r.revision_id,r.completed_snapshot_digest,r.engineer_confirmation_digest) IS DISTINCT FROM
    (NEW.design_version_id,NEW.baseline_id,NEW.design_digest,NEW.revision_id,NEW.snapshot_digest,NEW.engineer_confirmation_digest)
    OR NEW.engineer_confirmation_digest IS NULL OR EXISTS(SELECT 1 FROM governance.approval_prerequisite WHERE project_id=NEW.project_id AND approval_id=NEW.id)
   THEN RAISE EXCEPTION 'Quality approval must cover exact completed code and engineering input'; END IF;RETURN NEW;
  END IF;
 END IF;
$branch$;
 IF position(E'BEGIN\n' in def)=0 THEN RAISE EXCEPTION 'Unexpected guard definition'; END IF;
 def:=overlay(def placing E'BEGIN\n'||prefix from position(E'BEGIN\n' in def) for length(E'BEGIN\n'));EXECUTE def;

 def:=pg_get_functiondef('reviews.phase1_case_transition()'::regprocedure);
 prefix:=$branch$
 IF TG_OP='UPDATE' AND NEW.gate='Gate1' AND OLD.state IN ('Draft','ChangesRequested','EngineerConfirmed') AND NEW.state IN ('EngineerConfirmed','Developing') THEN
  IF governance.dev_subject() IS DISTINCT FROM 'dev-engineer' OR NEW.row_version<>OLD.row_version+1 OR NEW.wizard_step<>4 OR
   (NEW.project_id,NEW.id,NEW.intake_id,NEW.gate) IS DISTINCT FROM (OLD.project_id,OLD.id,OLD.intake_id,OLD.gate) OR
   (NEW.state='Developing' AND OLD.state<>'EngineerConfirmed') OR NOT EXISTS(
     SELECT 1 FROM design.design_baseline b JOIN design.design_version v ON (v.project_id,v.id)=(b.project_id,b.design_version_id)
     WHERE v.project_id=NEW.project_id AND v.intake_id=NEW.intake_id AND governance.is_engineer_basis(b.project_id,b.id)
     AND v.version=(SELECT max(x.version) FROM design.design_version x WHERE x.project_id=v.project_id AND x.intake_id=v.intake_id))
  THEN RAISE EXCEPTION 'Engineer confirmation/development transition requires exact persisted design'; END IF;RETURN NEW;
 END IF;
$branch$;
 def:=replace(def,'OLD.state=''Approved'' AND NEW.state=''ChangesRequested'' AND EXISTS(', 'OLD.state IN (''Approved'',''Developing'') AND NEW.state=''ChangesRequested'' AND EXISTS(');
 def:=overlay(def placing E'BEGIN\n'||prefix from position(E'BEGIN\n' in def) for length(E'BEGIN\n'));EXECUTE def;

 def:=pg_get_functiondef('design.phase1_draft_write()'::regprocedure);
 prefix:=$branch$
 IF TG_TABLE_NAME IN ('version_artifact','version_proposal') THEN
  IF EXISTS(SELECT 1 FROM design.design_baseline WHERE project_id=NEW.project_id AND design_version_id=NEW.design_version_id) THEN RAISE EXCEPTION 'Frozen design membership is immutable'; END IF;
 END IF;
$branch$;
 def:=replace(def,'intake_id=intake AND state IN', 'intake_id=intake AND gate=''Gate1'' AND state IN');
 def:=overlay(def placing E'BEGIN\n'||prefix from position(E'BEGIN\n' in def) for length(E'BEGIN\n'));EXECUTE def;

 def:=pg_get_functiondef('governance.workbench_close_guard()'::regprocedure);
 IF position('d.state=''Approved''' in def)=0 THEN RAISE EXCEPTION 'Unexpected close guard'; END IF;
 def:=replace(def,'d.state=''Approved''','(d.state=''Approved'' OR (d.state=''Developing'' AND governance.is_engineer_basis(NEW.project_id,NEW.baseline_id)))');EXECUTE def;
 def:=pg_get_functiondef('reviews.phase1_terminal_evidence()'::regprocedure);
 def:=replace(def,'OLD.state=''Approved'' AND NEW.state=''ChangesRequested''','OLD.state IN (''Approved'',''Developing'') AND NEW.state=''ChangesRequested''');EXECUTE def;
END $install$;

CREATE FUNCTION design.engineer_insert_guard() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
 IF governance.dev_subject()='dev-engineer' AND NEW.baseline_kind<>'EngineerConfirmedDEV' THEN RAISE EXCEPTION 'Engineer cannot create a human-approved baseline'; END IF;
 IF NEW.baseline_kind='EngineerConfirmedDEV' AND (governance.dev_subject() IS DISTINCT FROM 'dev-engineer' OR NEW.confirmed_by IS DISTINCT FROM governance.dev_subject()) THEN RAISE EXCEPTION 'Trusted engineer identity required'; END IF;
 RETURN NEW;
END $$;
CREATE TRIGGER engineer_identity BEFORE INSERT ON design.design_baseline FOR EACH ROW EXECUTE FUNCTION design.engineer_insert_guard();

-- Legacy release validation remains intact under its own function; new-mode decisions
-- require an exact two-approval chain plus engineering evidence, not a fabricated Gate1 approval.
ALTER FUNCTION governance.validate_release(uuid,uuid) RENAME TO validate_release_legacy005;
CREATE FUNCTION governance.validate_release(p uuid,target uuid) RETURNS void LANGUAGE plpgsql AS $$
DECLARE d governance.final_release_decision%ROWTYPE;a governance.approval%ROWTYPE;g2 governance.approval%ROWTYPE;g3 governance.approval%ROWTYPE;b design.design_baseline%ROWTYPE;
BEGIN
 SELECT x.* INTO b FROM governance.final_release_decision f JOIN design.design_baseline x ON (x.project_id,x.id)=(f.project_id,f.baseline_id) WHERE f.project_id=p AND f.id=target;
 IF b.baseline_kind IS DISTINCT FROM 'EngineerConfirmedDEV' THEN PERFORM governance.validate_release_legacy005(p,target);RETURN; END IF;
 IF NOT governance.is_engineer_basis(p,b.id) THEN RAISE EXCEPTION 'Invalid engineering input'; END IF;
 SELECT * INTO d FROM governance.final_release_decision WHERE project_id=p AND id=target;
 PERFORM governance.check_scope(p,d.design_version_id,d.baseline_id,d.design_digest);
 SELECT * INTO a FROM governance.approval WHERE project_id=p AND id=d.approval_id;
 SELECT x.* INTO g2 FROM governance.release_gate l JOIN governance.approval x ON (x.project_id,x.id)=(l.project_id,l.approval_id) WHERE l.project_id=p AND l.decision_id=target AND x.purpose='Gate2';
 SELECT x.* INTO g3 FROM governance.release_gate l JOIN governance.approval x ON (x.project_id,x.id)=(l.project_id,l.approval_id) WHERE l.project_id=p AND l.decision_id=target AND x.purpose='Gate3';
 IF a.id IS NULL OR a.purpose<>'FinalRelease' OR a.decision<>'Approved' OR a.target_id<>d.id OR a.engineer_confirmation_digest IS DISTINCT FROM b.confirmation_digest
 OR (a.design_version_id,a.baseline_id,a.design_digest,a.revision_id,a.snapshot_digest) IS DISTINCT FROM (d.design_version_id,d.baseline_id,d.design_digest,d.revision_id,d.snapshot_digest)
 OR a.decided_at>d.decided_at OR d.decided_at>clock_timestamp() OR g2.id IS NULL OR g3.id IS NULL OR g2.decision<>'Approved' OR g3.decision<>'Approved'
 OR g2.engineer_confirmation_digest IS DISTINCT FROM b.confirmation_digest
 OR (g2.design_version_id,g2.baseline_id,g2.design_digest,g2.revision_id) IS DISTINCT FROM (d.design_version_id,d.baseline_id,d.design_digest,d.revision_id)
 OR (g3.design_version_id,g3.baseline_id,g3.design_digest,g3.revision_id) IS DISTINCT FROM (d.design_version_id,d.baseline_id,d.design_digest,d.revision_id)
 OR b.confirmed_at>g2.decided_at OR g2.decided_at>g3.decided_at OR g3.decided_at>a.decided_at
 OR a.human_subject_id IN (b.confirmed_by,g2.human_subject_id,g3.human_subject_id)
 OR (SELECT count(*) FROM governance.release_gate WHERE project_id=p AND decision_id=target)<>2
 OR EXISTS(SELECT 1 FROM governance.approval_prerequisite WHERE project_id=p AND approval_id=g2.id)
 OR (SELECT count(*) FROM governance.approval_prerequisite WHERE project_id=p AND approval_id=g3.id)<>1
 OR NOT EXISTS(SELECT 1 FROM governance.approval_prerequisite WHERE project_id=p AND approval_id=g3.id AND prerequisite_id=g2.id)
 OR (SELECT count(*) FROM governance.approval_prerequisite WHERE project_id=p AND approval_id=a.id)<>2
 OR NOT EXISTS(SELECT 1 FROM governance.approval_prerequisite WHERE project_id=p AND approval_id=a.id AND prerequisite_id=g2.id)
 OR NOT EXISTS(SELECT 1 FROM governance.approval_prerequisite WHERE project_id=p AND approval_id=a.id AND prerequisite_id=g3.id)
 THEN RAISE EXCEPTION 'Independent final human decision, exact current quality and RD approvals required'; END IF;
 IF EXISTS(SELECT 1 FROM governance.release_risk l LEFT JOIN governance.risk_acceptance r ON (r.project_id,r.id)=(l.project_id,l.risk_acceptance_id)
 WHERE l.project_id=p AND l.decision_id=target AND (r.id IS NULL OR r.finding_id<>l.finding_id OR
 (r.design_version_id,r.baseline_id,r.design_digest,r.revision_id) IS DISTINCT FROM (d.design_version_id,d.baseline_id,d.design_digest,d.revision_id)
 OR r.expires_at<=clock_timestamp() OR EXISTS(SELECT 1 FROM governance.approval ra WHERE ra.project_id=p AND ra.id=r.approval_id AND ra.decided_at>clock_timestamp())
 OR EXISTS(SELECT 1 FROM governance.audit_log log WHERE log.project_id=p AND log.target_id=r.id AND log.action='RiskAcceptanceRevoked')))
 THEN RAISE EXCEPTION 'Risk expired, revoked or belongs to another source'; END IF;
END $$;
GRANT INSERT ON design.design_baseline TO ai_sqg_p1_engineer;
GRANT UPDATE(wizard_step) ON reviews.review_case TO ai_sqg_p1_engineer;
REVOKE ALL ON FUNCTION governance.validate_release(uuid,uuid),governance.is_engineer_basis(uuid,uuid),design.validate_engineer_input(uuid,uuid,uuid,text,text,timestamptz,text) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION governance.is_engineer_basis(uuid,uuid),design.validate_engineer_input(uuid,uuid,uuid,text,text,timestamptz,text) TO ai_sqg_p1_engineer,ai_sqg_p1_reviewer,ai_sqg_p1_acceptance,ai_sqg_p1_release,ai_sqg_p1_observer;
GRANT EXECUTE ON FUNCTION governance.validate_release(uuid,uuid) TO ai_sqg_p1_release;
COMMIT;
