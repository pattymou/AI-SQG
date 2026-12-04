-- M0 proposed guards, applied ONLY to newly created disposable AI-SQG DEV databases.
-- Apply schema-draft.sql first, as ai_sqg_owner. No runtime grants or identity policy approval.
BEGIN;
DO $$ BEGIN
 IF (current_database() !~ '^ai_sqg_m0_dev_[a-z0-9_]+$' AND current_database()<>'ai_sqg_phase1_dev') OR current_setting('cluster_name') <> 'AI-SQG DEV'
 THEN RAISE EXCEPTION 'Disposable local AI-SQG DEV only'; END IF;
END $$;

-- Do not trust caller-supplied project/subject GUCs. Only owner-managed DB-principal
-- memberships are used here. Shared application-login -> human subject mapping is BLOCKED.
CREATE FUNCTION governance.can_access_project(p uuid) RETURNS boolean
LANGUAGE sql STABLE SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $$
 SELECT EXISTS (SELECT 1 FROM governance.project_membership m
                WHERE m.project_id=p AND m.subject_id='db:' || session_user::text)
$$;
REVOKE ALL ON FUNCTION governance.can_access_project(uuid) FROM PUBLIC;
DO $$ DECLARE t record; column_name text; BEGIN
 FOR t IN SELECT n.nspname,c.relname FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace
  WHERE n.nspname IN ('catalog','design','reviews','governance') AND c.relkind='r'
    AND (c.relname='project' OR EXISTS (SELECT 1 FROM pg_attribute a WHERE a.attrelid=c.oid AND a.attname='project_id'))
 LOOP
  column_name := CASE WHEN t.nspname='catalog' AND t.relname='project' THEN 'id' ELSE 'project_id' END;
  EXECUTE format('ALTER TABLE %I.%I ENABLE ROW LEVEL SECURITY',t.nspname,t.relname);
  EXECUTE format('CREATE POLICY project_scope ON %I.%I USING (governance.can_access_project(%I)) WITH CHECK (governance.can_access_project(%I))',t.nspname,t.relname,column_name,column_name);
 END LOOP;
END $$;

-- Serializes membership changes, final decisions and risk revocations per project.
-- READ COMMITTED refreshes the deferred validation snapshot after a lock wait.
-- SERIALIZABLE must be retried on 40001. Repeatable Read is not safe for this protocol.
CREATE FUNCTION governance.lock_project_write() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
 IF current_setting('transaction_isolation')='repeatable read' THEN
  RAISE EXCEPTION 'Governance writes require Read Committed or Serializable';
 END IF;
 PERFORM pg_advisory_xact_lock(hashtextextended(NEW.project_id::text,0));
 RETURN NEW;
END $$;
DO $$ DECLARE t text; BEGIN
 FOREACH t IN ARRAY ARRAY['approval','approval_prerequisite','risk_acceptance','final_release_decision','release_gate','release_risk','audit_log','project_membership'] LOOP
  EXECUTE format('CREATE TRIGGER governance_lock BEFORE INSERT OR UPDATE ON governance.%I FOR EACH ROW EXECUTE FUNCTION governance.lock_project_write()',t);
 END LOOP;
END $$;

CREATE FUNCTION governance.check_scope(p uuid, d uuid, b uuid, digest text) RETURNS void LANGUAGE plpgsql AS $$
BEGIN
 IF NOT EXISTS(SELECT 1 FROM design.design_baseline x JOIN design.design_version v
  ON (v.project_id,v.id)=(x.project_id,x.design_version_id)
  WHERE x.project_id=p AND x.id=b AND x.design_version_id=d AND x.design_digest=digest AND v.content_digest=digest)
 THEN RAISE EXCEPTION 'Frozen design scope mismatch'; END IF;
END $$;

CREATE FUNCTION governance.validate_gate_snapshot() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE a governance.approval%ROWTYPE; r reviews.review_run%ROWTYPE; expected text;
BEGIN
 IF TG_TABLE_SCHEMA='design' THEN
  SELECT * INTO a FROM governance.approval WHERE project_id=NEW.project_id AND id=NEW.approval_id;
  IF NOT FOUND OR a.purpose<>'DesignBaseline' OR a.decision<>'Approved' OR a.target_id<>NEW.id
   OR (a.design_version_id,a.baseline_id,a.design_digest,a.snapshot_digest) IS DISTINCT FROM
      (NEW.design_version_id,NEW.id,NEW.design_digest,NEW.design_digest)
  THEN RAISE EXCEPTION 'Baseline requires its exact approved Gate1 snapshot'; END IF;
  PERFORM governance.check_scope(NEW.project_id,NEW.design_version_id,NEW.id,NEW.design_digest);
 ELSIF TG_TABLE_SCHEMA='reviews' THEN
  IF NEW.gate='Gate1' THEN RETURN NEW; END IF;
  PERFORM governance.check_scope(NEW.project_id,NEW.design_version_id,NEW.baseline_id,NEW.design_digest);
  expected := CASE WHEN NEW.gate='Gate2' THEN 'DesignBaseline' ELSE 'Gate2' END;
  SELECT * INTO a FROM governance.approval WHERE project_id=NEW.project_id AND id=NEW.prerequisite_approval_id;
  IF NOT FOUND OR a.purpose<>expected OR a.decision<>'Approved' OR a.decided_at>NEW.started_at
   OR (a.design_version_id,a.baseline_id,a.design_digest) IS DISTINCT FROM (NEW.design_version_id,NEW.baseline_id,NEW.design_digest)
   OR (NEW.gate='Gate3' AND a.revision_id IS DISTINCT FROM NEW.revision_id)
   OR (NEW.gate='Gate2' AND NOT EXISTS(SELECT 1 FROM design.design_baseline b WHERE b.project_id=NEW.project_id AND b.id=NEW.baseline_id AND b.approval_id=a.id))
  THEN RAISE EXCEPTION 'Gate prerequisite purpose, scope, source or chronology mismatch'; END IF;
 ELSE
  IF NEW.purpose NOT IN ('Gate2','Gate3') THEN RETURN NEW; END IF;
  SELECT * INTO r FROM reviews.review_run WHERE project_id=NEW.project_id AND id=NEW.target_id;
  IF NOT FOUND OR r.gate<>NEW.purpose OR r.status<>'Completed' OR r.completed_at>NEW.decided_at
   OR (r.design_version_id,r.baseline_id,r.design_digest,r.revision_id,r.completed_snapshot_digest) IS DISTINCT FROM
      (NEW.design_version_id,NEW.baseline_id,NEW.design_digest,NEW.revision_id,NEW.snapshot_digest)
   OR NOT EXISTS(SELECT 1 FROM governance.approval_prerequisite x WHERE x.project_id=NEW.project_id AND x.approval_id=NEW.id AND x.prerequisite_id=r.prerequisite_approval_id)
   OR (SELECT count(*) FROM governance.approval_prerequisite x WHERE x.project_id=NEW.project_id AND x.approval_id=NEW.id)<>1
  THEN RAISE EXCEPTION 'Gate approval requires a completed matching run and exact prerequisite link'; END IF;
 END IF;
 RETURN NEW;
END $$;
CREATE CONSTRAINT TRIGGER gate_scope AFTER INSERT ON design.design_baseline DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION governance.validate_gate_snapshot();
CREATE CONSTRAINT TRIGGER gate_scope AFTER INSERT OR UPDATE ON reviews.review_run DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION governance.validate_gate_snapshot();
CREATE CONSTRAINT TRIGGER gate_scope AFTER INSERT ON governance.approval DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION governance.validate_gate_snapshot();

CREATE FUNCTION governance.validate_risk_snapshot() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE a governance.approval%ROWTYPE;
BEGIN
 PERFORM governance.check_scope(NEW.project_id,NEW.design_version_id,NEW.baseline_id,NEW.design_digest);
 SELECT * INTO a FROM governance.approval WHERE project_id=NEW.project_id AND id=NEW.approval_id;
 IF NOT FOUND OR a.decision<>'Approved' OR a.purpose<>'RiskAcceptance' OR a.target_id<>NEW.id
  OR (a.design_version_id,a.baseline_id,a.design_digest,a.revision_id,a.snapshot_digest) IS DISTINCT FROM
     (NEW.design_version_id,NEW.baseline_id,NEW.design_digest,NEW.revision_id,NEW.snapshot_digest)
  OR NEW.expires_at<=a.decided_at
 THEN RAISE EXCEPTION 'Risk acceptance approval, scope or chronology mismatch'; END IF;
 IF NOT EXISTS(SELECT 1 FROM reviews.finding f JOIN reviews.review_run r
  ON (r.project_id,r.id)=(f.project_id,f.review_run_id)
  WHERE f.project_id=NEW.project_id AND f.id=NEW.finding_id
    AND (r.design_version_id,r.baseline_id,r.design_digest,r.revision_id)=
        (NEW.design_version_id,NEW.baseline_id,NEW.design_digest,NEW.revision_id))
 THEN RAISE EXCEPTION 'Risk finding belongs to another source snapshot'; END IF;
 RETURN NEW;
END $$;
CREATE CONSTRAINT TRIGGER risk_scope AFTER INSERT ON governance.risk_acceptance DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION governance.validate_risk_snapshot();

CREATE FUNCTION governance.validate_release(p uuid, target uuid) RETURNS void LANGUAGE plpgsql AS $$
DECLARE d governance.final_release_decision%ROWTYPE; a governance.approval%ROWTYPE;
 g1 governance.approval%ROWTYPE; g2 governance.approval%ROWTYPE; g3 governance.approval%ROWTYPE;
BEGIN
 SELECT * INTO d FROM governance.final_release_decision WHERE project_id=p AND id=target;
 IF NOT FOUND THEN RAISE EXCEPTION 'Final decision missing'; END IF;
 PERFORM governance.check_scope(p,d.design_version_id,d.baseline_id,d.design_digest);
 SELECT * INTO a FROM governance.approval WHERE project_id=p AND id=d.approval_id;
 IF NOT FOUND OR a.decision<>'Approved' OR a.purpose<>'FinalRelease' OR a.target_id<>d.id
  OR (a.design_version_id,a.baseline_id,a.design_digest,a.revision_id,a.snapshot_digest) IS DISTINCT FROM
     (d.design_version_id,d.baseline_id,d.design_digest,d.revision_id,d.snapshot_digest)
  OR a.decided_at>d.decided_at OR d.decided_at>clock_timestamp()
 THEN RAISE EXCEPTION 'Final approval scope or chronology mismatch'; END IF;
 IF (SELECT count(*) FROM governance.release_gate WHERE project_id=p AND decision_id=target)<>3
 THEN RAISE EXCEPTION 'Exactly three Gate approvals required'; END IF;
 SELECT x.* INTO g1 FROM governance.release_gate l JOIN governance.approval x ON (x.project_id,x.id)=(l.project_id,l.approval_id)
  WHERE l.project_id=p AND l.decision_id=target AND x.purpose='DesignBaseline';
 SELECT x.* INTO g2 FROM governance.release_gate l JOIN governance.approval x ON (x.project_id,x.id)=(l.project_id,l.approval_id)
  WHERE l.project_id=p AND l.decision_id=target AND x.purpose='Gate2';
 SELECT x.* INTO g3 FROM governance.release_gate l JOIN governance.approval x ON (x.project_id,x.id)=(l.project_id,l.approval_id)
  WHERE l.project_id=p AND l.decision_id=target AND x.purpose='Gate3';
 IF g1.id IS NULL OR g2.id IS NULL OR g3.id IS NULL OR g1.decision<>'Approved' OR g2.decision<>'Approved' OR g3.decision<>'Approved'
  OR (g1.design_version_id,g1.baseline_id,g1.design_digest) IS DISTINCT FROM (d.design_version_id,d.baseline_id,d.design_digest)
  OR (g2.design_version_id,g2.baseline_id,g2.design_digest,g2.revision_id) IS DISTINCT FROM (d.design_version_id,d.baseline_id,d.design_digest,d.revision_id)
  OR (g3.design_version_id,g3.baseline_id,g3.design_digest,g3.revision_id) IS DISTINCT FROM (d.design_version_id,d.baseline_id,d.design_digest,d.revision_id)
  OR g1.decided_at>g2.decided_at OR g2.decided_at>g3.decided_at OR g3.decided_at>a.decided_at
  OR a.human_subject_id IN (g1.human_subject_id,g2.human_subject_id,g3.human_subject_id)
  OR NOT EXISTS(SELECT 1 FROM design.design_baseline b WHERE b.project_id=p AND b.id=d.baseline_id AND b.approval_id=g1.id)
  OR NOT EXISTS(SELECT 1 FROM governance.approval_prerequisite WHERE project_id=p AND approval_id=g2.id AND prerequisite_id=g1.id)
  OR NOT EXISTS(SELECT 1 FROM governance.approval_prerequisite WHERE project_id=p AND approval_id=g3.id AND prerequisite_id=g2.id)
  OR (SELECT count(*) FROM governance.approval_prerequisite WHERE project_id=p AND approval_id=a.id)<>3
  OR EXISTS(SELECT 1 FROM governance.release_gate l WHERE l.project_id=p AND l.decision_id=target AND NOT EXISTS
       (SELECT 1 FROM governance.approval_prerequisite x WHERE x.project_id=p AND x.approval_id=a.id AND x.prerequisite_id=l.approval_id))
 THEN RAISE EXCEPTION 'Final release requires an exact ordered version chain and independent approver'; END IF;
 -- Check declared risk evidence at use time, not the caller-supplied decision time.
 -- The authoritative unresolved-finding set and human authority remain Phase1 BLOCKED.
 IF EXISTS(SELECT 1 FROM governance.release_risk l LEFT JOIN governance.risk_acceptance r
   ON (r.project_id,r.id)=(l.project_id,l.risk_acceptance_id)
   WHERE l.project_id=p AND l.decision_id=target AND
    (r.id IS NULL OR r.finding_id<>l.finding_id OR
     (r.design_version_id,r.baseline_id,r.design_digest,r.revision_id) IS DISTINCT FROM
     (d.design_version_id,d.baseline_id,d.design_digest,d.revision_id) OR r.expires_at<=clock_timestamp()
     OR EXISTS(SELECT 1 FROM governance.approval ra WHERE ra.project_id=p AND ra.id=r.approval_id AND ra.decided_at>clock_timestamp())
     OR EXISTS(SELECT 1 FROM governance.audit_log log WHERE log.project_id=p AND log.target_id=r.id AND log.action='RiskAcceptanceRevoked')))
 THEN RAISE EXCEPTION 'Release risk expired, revoked or belongs to another source'; END IF;
END $$;
CREATE FUNCTION governance.check_release_write() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
 IF TG_TABLE_NAME='final_release_decision' THEN
  PERFORM governance.validate_release(NEW.project_id,NEW.id);
 ELSE
  PERFORM governance.validate_release(NEW.project_id,NEW.decision_id);
 END IF;
 RETURN NEW;
END $$;
CREATE CONSTRAINT TRIGGER release_scope AFTER INSERT ON governance.final_release_decision DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION governance.check_release_write();
CREATE CONSTRAINT TRIGGER release_scope AFTER INSERT ON governance.release_gate DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION governance.check_release_write();
CREATE CONSTRAINT TRIGGER release_scope AFTER INSERT ON governance.release_risk DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION governance.check_release_write();
CREATE FUNCTION governance.release_is_effective(p uuid, target uuid, expected_design uuid,
 expected_baseline uuid, expected_digest text, expected_revision uuid) RETURNS boolean LANGUAGE plpgsql AS $$
BEGIN
 IF current_setting('transaction_isolation') NOT IN ('read committed','read uncommitted') THEN
  RAISE EXCEPTION 'Evidence consumption requires a fresh Read Committed snapshot';
 END IF;
 PERFORM pg_advisory_xact_lock(hashtextextended(p::text,0));
 IF NOT EXISTS(SELECT 1 FROM governance.final_release_decision d WHERE d.project_id=p AND d.id=target
   AND (d.design_version_id,d.baseline_id,d.design_digest,d.revision_id)=
       (expected_design,expected_baseline,expected_digest,expected_revision)) THEN RETURN false; END IF;
 PERFORM governance.validate_release(p,target);
 RETURN true;
EXCEPTION WHEN raise_exception THEN RETURN false;
END $$;
REVOKE ALL ON ALL FUNCTIONS IN SCHEMA governance FROM PUBLIC;
COMMIT;
