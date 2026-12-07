-- AI-SQG DEV Rollback for Migration 011: Restores prior create_dev_project, can_access_project, and project_membership.
BEGIN;
DO $$ BEGIN
 IF (current_database()<>'ai_sqg_phase1_dev' AND current_database() !~ '^ai_sqg_phase1_restore_[0-9a-f]{12}$')
    OR current_setting('cluster_name')<>'AI-SQG DEV' THEN
  RAISE EXCEPTION 'Isolated AI-SQG DEV only';
 END IF;
END $$;

INSERT INTO governance.project_membership(project_id, id, subject_id, role)
SELECT p.project_id, gen_random_uuid(), r.subject_id, r.role
FROM (
 SELECT DISTINCT project_id FROM governance.project_membership
 WHERE subject_id ~ '^csit:[A-Za-z0-9._:@-]{1,120}$' AND role = 'ProjectOwner'
) p
CROSS JOIN (VALUES
 ('db:ai_sqg_p1_engineer', 'DevEngineer'),
 ('db:ai_sqg_p1_reviewer', 'DevReviewer'),
 ('db:ai_sqg_p1_acceptance', 'DevAcceptance'),
 ('db:ai_sqg_p1_release', 'DevRelease')
) AS r(subject_id, role)
WHERE NOT EXISTS (
 SELECT 1 FROM governance.project_membership m
 WHERE m.project_id = p.project_id AND m.subject_id = r.subject_id AND m.role = r.role
);

DELETE FROM governance.project_membership
WHERE subject_id ~ '^csit:[A-Za-z0-9._:@-]{1,120}$' AND role = 'ProjectOwner';

CREATE OR REPLACE FUNCTION governance.can_access_project(p uuid) RETURNS boolean
LANGUAGE sql STABLE SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $$
 SELECT EXISTS (SELECT 1 FROM governance.project_membership m
                WHERE m.project_id=p AND m.subject_id='db:' || session_user::text)
$$;

CREATE OR REPLACE FUNCTION catalog.create_dev_project(project_name text) RETURNS uuid
LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $$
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

REVOKE ALL ON FUNCTION catalog.create_dev_project(text) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION catalog.create_dev_project(text) TO ai_sqg_p1_engineer;
REVOKE ALL ON FUNCTION governance.can_access_project(uuid) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION governance.can_access_project(uuid)
 TO ai_sqg_p1_engineer, ai_sqg_p1_reviewer, ai_sqg_p1_acceptance, ai_sqg_p1_release, ai_sqg_p1_observer;

COMMENT ON TABLE governance.project_membership IS NULL;
COMMIT;
