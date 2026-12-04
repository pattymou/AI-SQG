-- AI-SQG M0 revision: editable PostgreSQL DDL draft. Validated in isolated local DEV only; not a Production migration.
-- Scoped identifiers prevent accidental cross-project references. Runtime authentication is never a SQL boolean.
-- M0 final isolated DEV validation additionally applies governance-guards.sql.
-- This base file alone does not provide the final RLS/Gate/risk protections.
BEGIN;
CREATE SCHEMA catalog;
CREATE SCHEMA design;
CREATE SCHEMA reviews;
CREATE SCHEMA governance;
CREATE TABLE catalog.project (
    id uuid NOT NULL,
    name text NOT NULL,
    PRIMARY KEY (id)
);
CREATE TABLE catalog.repository (
    project_id uuid NOT NULL,
    id uuid NOT NULL,
    name text NOT NULL,
    remote_uri text NOT NULL,
    PRIMARY KEY (project_id, id)
);
CREATE TABLE catalog.revision (
    project_id uuid NOT NULL,
    id uuid NOT NULL,
    repository_id uuid NOT NULL,
    commit_sha text NOT NULL CHECK(commit_sha ~ '^([0-9a-f]{40}|[0-9a-f]{64})$'),
    captured_at timestamptz NOT NULL,
    PRIMARY KEY (project_id, id),
    UNIQUE(project_id, repository_id, commit_sha)
);
CREATE TABLE catalog.module (
    project_id uuid NOT NULL,
    id uuid NOT NULL,
    logical_id uuid NOT NULL,
    name text NOT NULL,
    version text NOT NULL,
    classification text NOT NULL CHECK(classification IN ('Internal','SharedCandidate','Shared')),
    owner_subject_id text NOT NULL,
    external_interfaces text NOT NULL,
    maintenance_risks text NOT NULL,
    PRIMARY KEY (project_id, id),
    UNIQUE(project_id, logical_id, version)
);
CREATE TABLE catalog.capability (
    project_id uuid NOT NULL,
    id uuid NOT NULL,
    module_id uuid NOT NULL,
    name text NOT NULL,
    version text NOT NULL,
    contract_digest text NOT NULL CHECK (contract_digest ~ '^[0-9a-f]{64}$'),
    PRIMARY KEY (project_id, id),
    UNIQUE(project_id, module_id, name, version)
);
CREATE TABLE catalog.reuse_candidate (
    project_id uuid NOT NULL,
    id uuid NOT NULL,
    search_id uuid NOT NULL,
    source_project_id uuid NOT NULL,
    source_module_id uuid NOT NULL,
    capability_id uuid,
    rationale text NOT NULL,
    PRIMARY KEY (project_id, id),
    FOREIGN KEY(source_project_id,source_module_id) REFERENCES catalog.module(project_id,id),
    FOREIGN KEY(source_project_id,capability_id) REFERENCES catalog.capability(project_id,id)
);
CREATE TABLE catalog.module_promotion (
    project_id uuid NOT NULL,
    id uuid NOT NULL,
    module_version_id uuid NOT NULL,
    new_module_version_id uuid NOT NULL,
    from_classification text NOT NULL,
    to_classification text NOT NULL,
    new_version text NOT NULL,
    owner_subject_id text NOT NULL,
    compatibility_evidence text NOT NULL,
    approval_id uuid NOT NULL,
    snapshot_digest text NOT NULL CHECK (snapshot_digest ~ '^[0-9a-f]{64}$'),
    PRIMARY KEY (project_id, id),
    CHECK((from_classification='Internal' AND to_classification='SharedCandidate') OR (from_classification='SharedCandidate' AND to_classification='Shared')),
    CHECK(module_version_id<>new_module_version_id)
);
CREATE TABLE catalog.promotion_evidence (
    project_id uuid NOT NULL,
    id uuid NOT NULL,
    promotion_id uuid NOT NULL,
    evidence_id uuid NOT NULL,
    PRIMARY KEY (project_id, id),
    UNIQUE(project_id,promotion_id,evidence_id)
);
CREATE TABLE catalog.search_attempt (
    project_id uuid NOT NULL,
    id uuid NOT NULL,
    query text NOT NULL,
    searched_at timestamptz NOT NULL,
    conclusion text NOT NULL CHECK(conclusion IN ('NotSearched','NoMatches','MatchesFound','Incomplete','Failed')),
    PRIMARY KEY (project_id, id)
);
CREATE TABLE catalog.search_scope (
    project_id uuid NOT NULL,
    id uuid NOT NULL,
    search_id uuid NOT NULL,
    source_project_id uuid NOT NULL,
    repository_id uuid NOT NULL,
    "authorization" text NOT NULL CHECK("authorization" IN ('NotEvaluated','Allowed','Denied')),
    outcome text NOT NULL CHECK(outcome IN ('NotQueried','NoMatches','Matches','Failed')),
    index_version text,
    freshness text NOT NULL CHECK(freshness IN ('Unknown','Fresh','Stale')),
    indexed_at timestamptz,
    failure_code text,
    PRIMARY KEY (project_id, id),
    UNIQUE(project_id,search_id,source_project_id,repository_id),
    FOREIGN KEY(source_project_id,repository_id) REFERENCES catalog.repository(project_id,id),
    CHECK("authorization"='Allowed' OR outcome='NotQueried'),
    CHECK(outcome<>'Failed' OR length(trim(failure_code))>0 AND failure_code IS NOT NULL),
    CHECK(outcome NOT IN ('NoMatches','Matches') OR (index_version IS NOT NULL AND indexed_at IS NOT NULL))
);
CREATE TABLE catalog.search_match (
    project_id uuid NOT NULL,
    id uuid NOT NULL,
    search_scope_id uuid NOT NULL,
    source_project_id uuid NOT NULL,
    capability_id uuid NOT NULL,
    version text NOT NULL,
    contract_digest text NOT NULL CHECK (contract_digest ~ '^[0-9a-f]{64}$'),
    PRIMARY KEY (project_id, id),
    FOREIGN KEY(source_project_id,capability_id) REFERENCES catalog.capability(project_id,id)
);
CREATE TABLE catalog.index_snapshot (
    project_id uuid NOT NULL,
    id uuid NOT NULL,
    repository_id uuid NOT NULL,
    version text NOT NULL,
    indexed_at timestamptz NOT NULL,
    completeness text NOT NULL CHECK(completeness IN ('Complete','Partial','Failed')),
    content_digest text NOT NULL CHECK (content_digest ~ '^[0-9a-f]{64}$'),
    trigger_approval_id uuid NOT NULL,
    PRIMARY KEY (project_id, id),
    UNIQUE(project_id,repository_id,version)
);
CREATE TABLE design.requirement_intake (
    project_id uuid NOT NULL,
    id uuid NOT NULL,
    text text NOT NULL CHECK(length(trim(text))>0),
    submitted_by text NOT NULL,
    created_at timestamptz NOT NULL,
    PRIMARY KEY (project_id, id)
);
CREATE TABLE design.requirement (
    project_id uuid NOT NULL,
    id uuid NOT NULL,
    intake_id uuid NOT NULL,
    logical_key text NOT NULL,
    version int NOT NULL CHECK(version>0),
    content text NOT NULL,
    content_digest text NOT NULL CHECK (content_digest ~ '^[0-9a-f]{64}$'),
    created_at timestamptz NOT NULL,
    PRIMARY KEY (project_id, id),
    UNIQUE(project_id,logical_key,version)
);
CREATE TABLE design.design_artifact (
    project_id uuid NOT NULL,
    id uuid NOT NULL,
    intake_id uuid NOT NULL,
    version int NOT NULL CHECK(version>0),
    previous_artifact_id uuid,
    kind text NOT NULL CHECK(kind IN ('Requirement','FlowDiagram','ArchitectureDiagram','UiSketch','AiOutput','Other')),
    origin text NOT NULL CHECK(origin IN ('Human','Ai','Imported')),
    author_subject text NOT NULL,
    content_digest text NOT NULL CHECK (content_digest ~ '^[0-9a-f]{64}$'),
    store_id text NOT NULL,
    object_key text NOT NULL,
    confirmation text NOT NULL CHECK(confirmation IN ('Draft','EngineerConfirmed','Rejected')),
    confirmed_by text,
    PRIMARY KEY (project_id, id),
    CHECK((version=1)=(previous_artifact_id IS NULL)),
    CHECK(confirmation<>'EngineerConfirmed' OR (confirmed_by IS NOT NULL AND length(trim(confirmed_by))>0))
);
CREATE TABLE design.module_proposal (
    project_id uuid NOT NULL,
    id uuid NOT NULL,
    intake_id uuid NOT NULL,
    responsibility text NOT NULL,
    interface_contract text NOT NULL,
    change_reason text NOT NULL,
    reuse_potential text NOT NULL,
    no_split_rationale text NOT NULL,
    proposed_classification text NOT NULL CHECK(proposed_classification IN ('Internal','SharedCandidate','Shared')),
    PRIMARY KEY (project_id, id)
);
CREATE TABLE design.design_version (
    project_id uuid NOT NULL,
    id uuid NOT NULL,
    intake_id uuid NOT NULL,
    version int NOT NULL CHECK(version>0),
    previous_version_id uuid,
    content_digest text NOT NULL CHECK (content_digest ~ '^[0-9a-f]{64}$'),
    PRIMARY KEY (project_id, id),
    UNIQUE(project_id,intake_id,version),
    CHECK((version=1)=(previous_version_id IS NULL))
);
CREATE TABLE design.version_artifact (
    project_id uuid NOT NULL,
    id uuid NOT NULL,
    design_version_id uuid NOT NULL,
    artifact_id uuid NOT NULL,
    PRIMARY KEY (project_id, id),
    UNIQUE(project_id,design_version_id,artifact_id)
);
CREATE TABLE design.version_proposal (
    project_id uuid NOT NULL,
    id uuid NOT NULL,
    design_version_id uuid NOT NULL,
    proposal_id uuid NOT NULL,
    PRIMARY KEY (project_id, id),
    UNIQUE(project_id,design_version_id,proposal_id)
);
CREATE TABLE design.design_baseline (
    project_id uuid NOT NULL,
    id uuid NOT NULL,
    design_version_id uuid NOT NULL,
    design_digest text NOT NULL CHECK (design_digest ~ '^[0-9a-f]{64}$'),
    approval_id uuid NOT NULL,
    PRIMARY KEY (project_id, id),
    UNIQUE(project_id,approval_id)
);
CREATE TABLE design.design_change_request (
    project_id uuid NOT NULL,
    id uuid NOT NULL,
    conformance_id uuid NOT NULL,
    previous_baseline_id uuid NOT NULL,
    proposed_design_version_id uuid NOT NULL,
    reason text NOT NULL,
    supersedes_request_id uuid,
    PRIMARY KEY (project_id, id)
);
CREATE TABLE reviews.review_case (
    project_id uuid NOT NULL,
    id uuid NOT NULL,
    intake_id uuid NOT NULL,
    gate text NOT NULL CHECK(gate IN ('Gate1','Gate2','Gate3')),
    state text NOT NULL CHECK(state IN ('Draft','InAnalysis','PendingConfirmation','AwaitingHuman','ChangesRequested','Approved','Rejected','Cancelled')),
    row_version bigint NOT NULL DEFAULT 1,
    PRIMARY KEY (project_id, id),
    UNIQUE(project_id,id,gate)
);
CREATE TABLE reviews.review_run (
    project_id uuid NOT NULL,
    id uuid NOT NULL,
    review_case_id uuid NOT NULL,
    gate text NOT NULL CHECK(gate IN ('Gate1','Gate2','Gate3')),
    design_version_id uuid NOT NULL,
    baseline_id uuid NOT NULL,
    design_digest text NOT NULL CHECK (design_digest ~ '^[0-9a-f]{64}$'),
    revision_id uuid,
    tool_manifest_digest text NOT NULL CHECK (tool_manifest_digest ~ '^[0-9a-f]{64}$'),
    code_baseline_id uuid GENERATED ALWAYS AS (CASE WHEN gate='Gate1' THEN NULL ELSE baseline_id END) STORED,
    version int NOT NULL CHECK(version>0),
    previous_run_id uuid,
    prerequisite_approval_id uuid,
    status text NOT NULL CHECK(status IN ('Running','Completed','Failed','Cancelled')),
    result_digest text CHECK(result_digest ~ '^[0-9a-f]{64}$'),
    completed_snapshot_digest text CHECK(completed_snapshot_digest ~ '^[0-9a-f]{64}$'),
    started_at timestamptz NOT NULL,
    completed_at timestamptz,
    PRIMARY KEY (project_id, id),
    UNIQUE(project_id,review_case_id,version),
    FOREIGN KEY(project_id,review_case_id,gate) REFERENCES reviews.review_case(project_id,id,gate),
    CHECK((version=1)=(previous_run_id IS NULL)),
    CHECK((gate='Gate1' AND revision_id IS NULL AND prerequisite_approval_id IS NULL) OR (gate IN ('Gate2','Gate3') AND revision_id IS NOT NULL AND prerequisite_approval_id IS NOT NULL)),
    CHECK((status='Running' AND completed_at IS NULL AND result_digest IS NULL) OR (status<>'Running' AND completed_at IS NOT NULL AND result_digest IS NOT NULL)),
    CHECK(status<>'Completed' OR completed_snapshot_digest IS NOT NULL),
    CHECK(completed_at IS NULL OR completed_at>=started_at)
);
CREATE TABLE reviews.review_rule (
    id uuid NOT NULL,
    code text NOT NULL UNIQUE,
    name text NOT NULL,
    PRIMARY KEY (id)
);
CREATE TABLE reviews.rule_version (
    id uuid NOT NULL,
    rule_id uuid NOT NULL,
    version int NOT NULL CHECK(version>0),
    content text NOT NULL,
    content_digest text NOT NULL CHECK (content_digest ~ '^[0-9a-f]{64}$'),
    applicability text NOT NULL,
    effective_from timestamptz NOT NULL,
    effective_until timestamptz,
    PRIMARY KEY (id),
    UNIQUE(rule_id,version),
    CHECK(effective_until IS NULL OR effective_until>effective_from)
);
CREATE TABLE reviews.rule_set_version (
    id uuid NOT NULL,
    version int NOT NULL CHECK(version>0),
    content_digest text NOT NULL CHECK (content_digest ~ '^[0-9a-f]{64}$'),
    PRIMARY KEY (id)
);
CREATE TABLE reviews.rule_set_member (
    id uuid NOT NULL,
    rule_set_version_id uuid NOT NULL REFERENCES reviews.rule_set_version(id),
    rule_version_id uuid NOT NULL REFERENCES reviews.rule_version(id),
    PRIMARY KEY (id),
    UNIQUE(rule_set_version_id,rule_version_id)
);
CREATE TABLE reviews.run_rule_version (
    project_id uuid NOT NULL,
    id uuid NOT NULL,
    review_run_id uuid NOT NULL,
    rule_version_id uuid NOT NULL REFERENCES reviews.rule_version(id),
    PRIMARY KEY (project_id, id),
    UNIQUE(project_id,review_run_id,rule_version_id)
);
CREATE TABLE reviews.finding (
    project_id uuid NOT NULL,
    id uuid NOT NULL,
    review_run_id uuid NOT NULL,
    rule_version_id uuid NOT NULL,
    summary text NOT NULL,
    severity text NOT NULL CHECK(severity IN ('Informational','Low','Medium','High','Critical')),
    certainty text NOT NULL CHECK(certainty IN ('Verified','Inferred','InsufficientInformation')),
    file_path text,
    start_line int,
    PRIMARY KEY (project_id, id),
    FOREIGN KEY(project_id,review_run_id,rule_version_id) REFERENCES reviews.run_rule_version(project_id,review_run_id,rule_version_id) DEFERRABLE INITIALLY DEFERRED,
    CHECK(start_line IS NULL OR (start_line>0 AND file_path IS NOT NULL))
);
CREATE TABLE reviews.evidence (
    project_id uuid NOT NULL,
    id uuid NOT NULL,
    finding_id uuid NOT NULL,
    kind text NOT NULL CHECK(kind IN ('ProgramFile','Screenshot','OperationVideo','TestRecord','FlowDiagram','DesignDocument','Other')),
    source text NOT NULL,
    store_id text NOT NULL,
    object_key text NOT NULL,
    content_digest text NOT NULL CHECK (content_digest ~ '^[0-9a-f]{64}$'),
    excerpt text NOT NULL,
    captured_at timestamptz NOT NULL,
    file_path text,
    start_line int,
    PRIMARY KEY (project_id, id),
    CHECK(kind<>'ProgramFile' OR (file_path IS NOT NULL AND length(trim(file_path))>0)),
    CHECK(start_line IS NULL OR (start_line>0 AND file_path IS NOT NULL))
);
CREATE TABLE reviews.design_conformance (
    project_id uuid NOT NULL,
    id uuid NOT NULL,
    review_run_id uuid NOT NULL,
    PRIMARY KEY (project_id, id)
);
CREATE TABLE reviews.conformance_difference (
    project_id uuid NOT NULL,
    id uuid NOT NULL,
    conformance_id uuid NOT NULL,
    design_element text NOT NULL,
    actual_behavior text NOT NULL,
    reason text NOT NULL,
    is_major boolean NOT NULL,
    PRIMARY KEY (project_id, id)
);
CREATE TABLE reviews.difference_evidence (
    project_id uuid NOT NULL,
    id uuid NOT NULL,
    difference_id uuid NOT NULL,
    evidence_id uuid NOT NULL,
    PRIMARY KEY (project_id, id),
    UNIQUE(project_id,difference_id,evidence_id)
);
CREATE TABLE reviews.acceptance_session (
    project_id uuid NOT NULL,
    id uuid NOT NULL,
    review_run_id uuid NOT NULL,
    rd_subject_id text NOT NULL,
    scenario text NOT NULL,
    outcome text NOT NULL CHECK(outcome IN ('Pending','Accepted','ChangesRequested')),
    captured_at timestamptz NOT NULL,
    PRIMARY KEY (project_id, id)
);
CREATE TABLE reviews.acceptance_step (
    project_id uuid NOT NULL,
    id uuid NOT NULL,
    session_id uuid NOT NULL,
    sequence int NOT NULL CHECK(sequence>0),
    expected text NOT NULL,
    actual text NOT NULL,
    manual_actions int NOT NULL CHECK(manual_actions>=0),
    repeated_inputs int NOT NULL CHECK(repeated_inputs>=0),
    page_switches int NOT NULL CHECK(page_switches>=0),
    safety_step_required boolean NOT NULL,
    recovery_observation text,
    pain_point text,
    evidence_id uuid,
    PRIMARY KEY (project_id, id),
    UNIQUE(project_id,session_id,sequence)
);
CREATE TABLE reviews.correction_record (
    project_id uuid NOT NULL,
    id uuid NOT NULL,
    finding_id uuid NOT NULL,
    original_revision_id uuid NOT NULL,
    corrected_revision_id uuid NOT NULL,
    verification_run_id uuid,
    description text NOT NULL,
    recorded_at timestamptz NOT NULL,
    PRIMARY KEY (project_id, id)
);
CREATE TABLE governance.approval (
    project_id uuid NOT NULL,
    id uuid NOT NULL,
    purpose text NOT NULL CHECK(purpose IN ('DesignBaseline','Gate2','Gate3','ModulePromotion','RiskAcceptance','FinalRelease')),
    target_id uuid NOT NULL,
    design_version_id uuid NOT NULL,
    baseline_id uuid NOT NULL,
    design_digest text NOT NULL CHECK (design_digest ~ '^[0-9a-f]{64}$'),
    revision_id uuid,
    code_baseline_id uuid GENERATED ALWAYS AS (CASE WHEN purpose IN ('Gate2','Gate3','RiskAcceptance','FinalRelease') THEN baseline_id ELSE NULL END) STORED,
    snapshot_digest text NOT NULL CHECK (snapshot_digest ~ '^[0-9a-f]{64}$'),
    submitted_by text NOT NULL,
    human_subject_id text NOT NULL,
    decision text NOT NULL CHECK(decision IN ('Approved','ChangesRequested','Rejected')),
    reason text NOT NULL,
    decided_at timestamptz NOT NULL,
    PRIMARY KEY (project_id, id),
    CHECK(submitted_by<>human_subject_id),
    CHECK((purpose='DesignBaseline' AND revision_id IS NULL AND target_id=baseline_id) OR purpose<>'DesignBaseline'),
    CHECK(purpose NOT IN ('Gate2','Gate3','RiskAcceptance','FinalRelease') OR revision_id IS NOT NULL)
);
CREATE TABLE governance.approval_prerequisite (
    project_id uuid NOT NULL,
    id uuid NOT NULL,
    approval_id uuid NOT NULL,
    prerequisite_id uuid NOT NULL,
    PRIMARY KEY (project_id, id),
    UNIQUE(project_id,approval_id,prerequisite_id),
    CHECK(approval_id<>prerequisite_id)
);
CREATE TABLE governance.risk_acceptance (
    project_id uuid NOT NULL,
    id uuid NOT NULL,
    finding_id uuid NOT NULL,
    design_version_id uuid NOT NULL,
    baseline_id uuid NOT NULL,
    design_digest text NOT NULL CHECK (design_digest ~ '^[0-9a-f]{64}$'),
    revision_id uuid,
    approval_id uuid NOT NULL,
    reason text NOT NULL,
    compensating_controls text NOT NULL,
    re_review_condition text NOT NULL,
    expires_at timestamptz NOT NULL,
    snapshot_digest text NOT NULL CHECK (snapshot_digest ~ '^[0-9a-f]{64}$'),
    PRIMARY KEY (project_id, id),
    CHECK (revision_id IS NOT NULL)
);
CREATE TABLE governance.final_release_decision (
    project_id uuid NOT NULL,
    id uuid NOT NULL,
    design_version_id uuid NOT NULL,
    baseline_id uuid NOT NULL,
    design_digest text NOT NULL CHECK (design_digest ~ '^[0-9a-f]{64}$'),
    revision_id uuid,
    approval_id uuid NOT NULL,
    decided_at timestamptz NOT NULL,
    snapshot_digest text NOT NULL CHECK (snapshot_digest ~ '^[0-9a-f]{64}$'),
    PRIMARY KEY (project_id, id),
    CHECK (revision_id IS NOT NULL)
);
CREATE TABLE governance.release_gate (
    project_id uuid NOT NULL,
    id uuid NOT NULL,
    decision_id uuid NOT NULL,
    approval_id uuid NOT NULL,
    PRIMARY KEY (project_id, id),
    UNIQUE(project_id,decision_id,approval_id)
);
CREATE TABLE governance.release_risk (
    project_id uuid NOT NULL,
    id uuid NOT NULL,
    decision_id uuid NOT NULL,
    risk_acceptance_id uuid NOT NULL,
    finding_id uuid NOT NULL,
    PRIMARY KEY (project_id, id),
    UNIQUE(project_id,decision_id,finding_id)
);
CREATE TABLE governance.audit_log (
    project_id uuid NOT NULL,
    id uuid NOT NULL,
    actor_subject_id text NOT NULL,
    action text NOT NULL,
    target_id uuid NOT NULL,
    before_digest text,
    after_digest text NOT NULL CHECK (after_digest ~ '^[0-9a-f]{64}$'),
    correlation_id uuid NOT NULL,
    recorded_at timestamptz NOT NULL,
    PRIMARY KEY (project_id, id)
);
CREATE TABLE governance.project_membership (
    project_id uuid NOT NULL,
    id uuid NOT NULL,
    subject_id text NOT NULL,
    role text NOT NULL,
    PRIMARY KEY (project_id, id),
    UNIQUE(project_id,subject_id,role)
);

-- Deferred FKs allow an approved baseline/promotion and its decision to be appended in one transaction.
ALTER TABLE catalog.repository ADD FOREIGN KEY (project_id) REFERENCES catalog.project(id);
ALTER TABLE catalog.revision ADD FOREIGN KEY (project_id) REFERENCES catalog.project(id);
ALTER TABLE catalog.revision ADD FOREIGN KEY (project_id, repository_id) REFERENCES catalog.repository(project_id, id) DEFERRABLE INITIALLY DEFERRED;
ALTER TABLE catalog.module ADD FOREIGN KEY (project_id) REFERENCES catalog.project(id);
ALTER TABLE catalog.capability ADD FOREIGN KEY (project_id) REFERENCES catalog.project(id);
ALTER TABLE catalog.capability ADD FOREIGN KEY (project_id, module_id) REFERENCES catalog.module(project_id, id) DEFERRABLE INITIALLY DEFERRED;
ALTER TABLE catalog.reuse_candidate ADD FOREIGN KEY (project_id) REFERENCES catalog.project(id);
ALTER TABLE catalog.module_promotion ADD FOREIGN KEY (project_id) REFERENCES catalog.project(id);
ALTER TABLE catalog.module_promotion ADD FOREIGN KEY (project_id, module_version_id) REFERENCES catalog.module(project_id, id) DEFERRABLE INITIALLY DEFERRED;
ALTER TABLE catalog.module_promotion ADD FOREIGN KEY (project_id, new_module_version_id) REFERENCES catalog.module(project_id, id) DEFERRABLE INITIALLY DEFERRED;
ALTER TABLE catalog.module_promotion ADD FOREIGN KEY (project_id, approval_id) REFERENCES governance.approval(project_id, id) DEFERRABLE INITIALLY DEFERRED;
ALTER TABLE catalog.promotion_evidence ADD FOREIGN KEY (project_id) REFERENCES catalog.project(id);
ALTER TABLE catalog.promotion_evidence ADD FOREIGN KEY (project_id, promotion_id) REFERENCES catalog.module_promotion(project_id, id) DEFERRABLE INITIALLY DEFERRED;
ALTER TABLE catalog.promotion_evidence ADD FOREIGN KEY (project_id, evidence_id) REFERENCES reviews.evidence(project_id, id) DEFERRABLE INITIALLY DEFERRED;
ALTER TABLE catalog.search_attempt ADD FOREIGN KEY (project_id) REFERENCES catalog.project(id);
ALTER TABLE catalog.search_scope ADD FOREIGN KEY (project_id) REFERENCES catalog.project(id);
ALTER TABLE catalog.search_scope ADD FOREIGN KEY (project_id, search_id) REFERENCES catalog.search_attempt(project_id, id) DEFERRABLE INITIALLY DEFERRED;
ALTER TABLE catalog.search_match ADD FOREIGN KEY (project_id) REFERENCES catalog.project(id);
ALTER TABLE catalog.search_match ADD FOREIGN KEY (project_id, search_scope_id) REFERENCES catalog.search_scope(project_id, id) DEFERRABLE INITIALLY DEFERRED;
ALTER TABLE catalog.reuse_candidate ADD FOREIGN KEY (project_id, search_id) REFERENCES catalog.search_attempt(project_id, id) DEFERRABLE INITIALLY DEFERRED;
ALTER TABLE catalog.index_snapshot ADD FOREIGN KEY (project_id) REFERENCES catalog.project(id);
ALTER TABLE catalog.index_snapshot ADD FOREIGN KEY (project_id, repository_id) REFERENCES catalog.repository(project_id, id) DEFERRABLE INITIALLY DEFERRED;
ALTER TABLE catalog.index_snapshot ADD FOREIGN KEY (project_id, trigger_approval_id) REFERENCES governance.approval(project_id, id) DEFERRABLE INITIALLY DEFERRED;
ALTER TABLE design.requirement_intake ADD FOREIGN KEY (project_id) REFERENCES catalog.project(id);
ALTER TABLE design.requirement ADD FOREIGN KEY (project_id) REFERENCES catalog.project(id);
ALTER TABLE design.requirement ADD FOREIGN KEY (project_id, intake_id) REFERENCES design.requirement_intake(project_id, id) DEFERRABLE INITIALLY DEFERRED;
ALTER TABLE design.design_artifact ADD FOREIGN KEY (project_id) REFERENCES catalog.project(id);
ALTER TABLE design.design_artifact ADD FOREIGN KEY (project_id, intake_id) REFERENCES design.requirement_intake(project_id, id) DEFERRABLE INITIALLY DEFERRED;
ALTER TABLE design.design_artifact ADD FOREIGN KEY (project_id, previous_artifact_id) REFERENCES design.design_artifact(project_id, id) DEFERRABLE INITIALLY DEFERRED;
ALTER TABLE design.module_proposal ADD FOREIGN KEY (project_id) REFERENCES catalog.project(id);
ALTER TABLE design.module_proposal ADD FOREIGN KEY (project_id, intake_id) REFERENCES design.requirement_intake(project_id, id) DEFERRABLE INITIALLY DEFERRED;
ALTER TABLE design.design_version ADD FOREIGN KEY (project_id) REFERENCES catalog.project(id);
ALTER TABLE design.design_version ADD FOREIGN KEY (project_id, intake_id) REFERENCES design.requirement_intake(project_id, id) DEFERRABLE INITIALLY DEFERRED;
ALTER TABLE design.design_version ADD FOREIGN KEY (project_id, previous_version_id) REFERENCES design.design_version(project_id, id) DEFERRABLE INITIALLY DEFERRED;
ALTER TABLE design.version_artifact ADD FOREIGN KEY (project_id) REFERENCES catalog.project(id);
ALTER TABLE design.version_artifact ADD FOREIGN KEY (project_id, design_version_id) REFERENCES design.design_version(project_id, id) DEFERRABLE INITIALLY DEFERRED;
ALTER TABLE design.version_artifact ADD FOREIGN KEY (project_id, artifact_id) REFERENCES design.design_artifact(project_id, id) DEFERRABLE INITIALLY DEFERRED;
ALTER TABLE design.version_proposal ADD FOREIGN KEY (project_id) REFERENCES catalog.project(id);
ALTER TABLE design.version_proposal ADD FOREIGN KEY (project_id, design_version_id) REFERENCES design.design_version(project_id, id) DEFERRABLE INITIALLY DEFERRED;
ALTER TABLE design.version_proposal ADD FOREIGN KEY (project_id, proposal_id) REFERENCES design.module_proposal(project_id, id) DEFERRABLE INITIALLY DEFERRED;
ALTER TABLE design.design_baseline ADD FOREIGN KEY (project_id) REFERENCES catalog.project(id);
ALTER TABLE design.design_baseline ADD FOREIGN KEY (project_id, design_version_id) REFERENCES design.design_version(project_id, id) DEFERRABLE INITIALLY DEFERRED;
ALTER TABLE design.design_baseline ADD FOREIGN KEY (project_id, approval_id) REFERENCES governance.approval(project_id, id) DEFERRABLE INITIALLY DEFERRED;
ALTER TABLE design.design_change_request ADD FOREIGN KEY (project_id) REFERENCES catalog.project(id);
ALTER TABLE design.design_change_request ADD FOREIGN KEY (project_id, conformance_id) REFERENCES reviews.design_conformance(project_id, id) DEFERRABLE INITIALLY DEFERRED;
ALTER TABLE design.design_change_request ADD FOREIGN KEY (project_id, previous_baseline_id) REFERENCES design.design_baseline(project_id, id) DEFERRABLE INITIALLY DEFERRED;
ALTER TABLE design.design_change_request ADD FOREIGN KEY (project_id, proposed_design_version_id) REFERENCES design.design_version(project_id, id) DEFERRABLE INITIALLY DEFERRED;
ALTER TABLE design.design_change_request ADD FOREIGN KEY (project_id, supersedes_request_id) REFERENCES design.design_change_request(project_id, id) DEFERRABLE INITIALLY DEFERRED;
ALTER TABLE reviews.review_case ADD FOREIGN KEY (project_id) REFERENCES catalog.project(id);
ALTER TABLE reviews.review_case ADD FOREIGN KEY (project_id, intake_id) REFERENCES design.requirement_intake(project_id, id) DEFERRABLE INITIALLY DEFERRED;
ALTER TABLE reviews.review_run ADD FOREIGN KEY (project_id) REFERENCES catalog.project(id);
ALTER TABLE reviews.review_run ADD FOREIGN KEY (project_id, design_version_id) REFERENCES design.design_version(project_id, id) DEFERRABLE INITIALLY DEFERRED;
ALTER TABLE reviews.review_run ADD FOREIGN KEY (project_id, code_baseline_id) REFERENCES design.design_baseline(project_id, id) DEFERRABLE INITIALLY DEFERRED;
ALTER TABLE reviews.review_run ADD FOREIGN KEY (project_id, revision_id) REFERENCES catalog.revision(project_id, id) DEFERRABLE INITIALLY DEFERRED;
ALTER TABLE reviews.review_run ADD FOREIGN KEY (project_id, previous_run_id) REFERENCES reviews.review_run(project_id, id) DEFERRABLE INITIALLY DEFERRED;
ALTER TABLE reviews.review_run ADD FOREIGN KEY (project_id, prerequisite_approval_id) REFERENCES governance.approval(project_id, id) DEFERRABLE INITIALLY DEFERRED;
ALTER TABLE reviews.rule_version ADD FOREIGN KEY (rule_id) REFERENCES reviews.review_rule(id) DEFERRABLE INITIALLY DEFERRED;
ALTER TABLE reviews.run_rule_version ADD FOREIGN KEY (project_id) REFERENCES catalog.project(id);
ALTER TABLE reviews.run_rule_version ADD FOREIGN KEY (project_id, review_run_id) REFERENCES reviews.review_run(project_id, id) DEFERRABLE INITIALLY DEFERRED;
ALTER TABLE reviews.finding ADD FOREIGN KEY (project_id) REFERENCES catalog.project(id);
ALTER TABLE reviews.evidence ADD FOREIGN KEY (project_id) REFERENCES catalog.project(id);
ALTER TABLE reviews.evidence ADD FOREIGN KEY (project_id, finding_id) REFERENCES reviews.finding(project_id, id) DEFERRABLE INITIALLY DEFERRED;
ALTER TABLE reviews.design_conformance ADD FOREIGN KEY (project_id) REFERENCES catalog.project(id);
ALTER TABLE reviews.design_conformance ADD FOREIGN KEY (project_id, review_run_id) REFERENCES reviews.review_run(project_id, id) DEFERRABLE INITIALLY DEFERRED;
ALTER TABLE reviews.conformance_difference ADD FOREIGN KEY (project_id) REFERENCES catalog.project(id);
ALTER TABLE reviews.conformance_difference ADD FOREIGN KEY (project_id, conformance_id) REFERENCES reviews.design_conformance(project_id, id) DEFERRABLE INITIALLY DEFERRED;
ALTER TABLE reviews.difference_evidence ADD FOREIGN KEY (project_id) REFERENCES catalog.project(id);
ALTER TABLE reviews.difference_evidence ADD FOREIGN KEY (project_id, difference_id) REFERENCES reviews.conformance_difference(project_id, id) DEFERRABLE INITIALLY DEFERRED;
ALTER TABLE reviews.difference_evidence ADD FOREIGN KEY (project_id, evidence_id) REFERENCES reviews.evidence(project_id, id) DEFERRABLE INITIALLY DEFERRED;
ALTER TABLE reviews.acceptance_session ADD FOREIGN KEY (project_id) REFERENCES catalog.project(id);
ALTER TABLE reviews.acceptance_session ADD FOREIGN KEY (project_id, review_run_id) REFERENCES reviews.review_run(project_id, id) DEFERRABLE INITIALLY DEFERRED;
ALTER TABLE reviews.acceptance_step ADD FOREIGN KEY (project_id) REFERENCES catalog.project(id);
ALTER TABLE reviews.acceptance_step ADD FOREIGN KEY (project_id, session_id) REFERENCES reviews.acceptance_session(project_id, id) DEFERRABLE INITIALLY DEFERRED;
ALTER TABLE reviews.acceptance_step ADD FOREIGN KEY (project_id, evidence_id) REFERENCES reviews.evidence(project_id, id) DEFERRABLE INITIALLY DEFERRED;
ALTER TABLE reviews.correction_record ADD FOREIGN KEY (project_id) REFERENCES catalog.project(id);
ALTER TABLE reviews.correction_record ADD FOREIGN KEY (project_id, finding_id) REFERENCES reviews.finding(project_id, id) DEFERRABLE INITIALLY DEFERRED;
ALTER TABLE reviews.correction_record ADD FOREIGN KEY (project_id, original_revision_id) REFERENCES catalog.revision(project_id, id) DEFERRABLE INITIALLY DEFERRED;
ALTER TABLE reviews.correction_record ADD FOREIGN KEY (project_id, corrected_revision_id) REFERENCES catalog.revision(project_id, id) DEFERRABLE INITIALLY DEFERRED;
ALTER TABLE reviews.correction_record ADD FOREIGN KEY (project_id, verification_run_id) REFERENCES reviews.review_run(project_id, id) DEFERRABLE INITIALLY DEFERRED;
ALTER TABLE governance.approval ADD FOREIGN KEY (project_id) REFERENCES catalog.project(id);
ALTER TABLE governance.approval ADD FOREIGN KEY (project_id, design_version_id) REFERENCES design.design_version(project_id, id) DEFERRABLE INITIALLY DEFERRED;
ALTER TABLE governance.approval ADD FOREIGN KEY (project_id, code_baseline_id) REFERENCES design.design_baseline(project_id, id) DEFERRABLE INITIALLY DEFERRED;
ALTER TABLE governance.approval ADD FOREIGN KEY (project_id, revision_id) REFERENCES catalog.revision(project_id, id) DEFERRABLE INITIALLY DEFERRED;
ALTER TABLE governance.approval_prerequisite ADD FOREIGN KEY (project_id) REFERENCES catalog.project(id);
ALTER TABLE governance.approval_prerequisite ADD FOREIGN KEY (project_id, approval_id) REFERENCES governance.approval(project_id, id) DEFERRABLE INITIALLY DEFERRED;
ALTER TABLE governance.approval_prerequisite ADD FOREIGN KEY (project_id, prerequisite_id) REFERENCES governance.approval(project_id, id) DEFERRABLE INITIALLY DEFERRED;
ALTER TABLE governance.risk_acceptance ADD FOREIGN KEY (project_id) REFERENCES catalog.project(id);
ALTER TABLE governance.final_release_decision ADD FOREIGN KEY (project_id) REFERENCES catalog.project(id);
ALTER TABLE governance.risk_acceptance ADD FOREIGN KEY (project_id, design_version_id) REFERENCES design.design_version(project_id, id) DEFERRABLE INITIALLY DEFERRED;
ALTER TABLE governance.risk_acceptance ADD FOREIGN KEY (project_id, baseline_id) REFERENCES design.design_baseline(project_id, id) DEFERRABLE INITIALLY DEFERRED;
ALTER TABLE governance.risk_acceptance ADD FOREIGN KEY (project_id, revision_id) REFERENCES catalog.revision(project_id, id) DEFERRABLE INITIALLY DEFERRED;
ALTER TABLE governance.risk_acceptance ADD FOREIGN KEY (project_id, approval_id) REFERENCES governance.approval(project_id, id) DEFERRABLE INITIALLY DEFERRED;
ALTER TABLE governance.final_release_decision ADD FOREIGN KEY (project_id, design_version_id) REFERENCES design.design_version(project_id, id) DEFERRABLE INITIALLY DEFERRED;
ALTER TABLE governance.final_release_decision ADD FOREIGN KEY (project_id, baseline_id) REFERENCES design.design_baseline(project_id, id) DEFERRABLE INITIALLY DEFERRED;
ALTER TABLE governance.final_release_decision ADD FOREIGN KEY (project_id, revision_id) REFERENCES catalog.revision(project_id, id) DEFERRABLE INITIALLY DEFERRED;
ALTER TABLE governance.final_release_decision ADD FOREIGN KEY (project_id, approval_id) REFERENCES governance.approval(project_id, id) DEFERRABLE INITIALLY DEFERRED;
ALTER TABLE governance.risk_acceptance ADD FOREIGN KEY (project_id, finding_id) REFERENCES reviews.finding(project_id, id) DEFERRABLE INITIALLY DEFERRED;
ALTER TABLE governance.release_gate ADD FOREIGN KEY (project_id) REFERENCES catalog.project(id);
ALTER TABLE governance.release_gate ADD FOREIGN KEY (project_id, decision_id) REFERENCES governance.final_release_decision(project_id, id) DEFERRABLE INITIALLY DEFERRED;
ALTER TABLE governance.release_gate ADD FOREIGN KEY (project_id, approval_id) REFERENCES governance.approval(project_id, id) DEFERRABLE INITIALLY DEFERRED;
ALTER TABLE governance.release_risk ADD FOREIGN KEY (project_id) REFERENCES catalog.project(id);
ALTER TABLE governance.release_risk ADD FOREIGN KEY (project_id, decision_id) REFERENCES governance.final_release_decision(project_id, id) DEFERRABLE INITIALLY DEFERRED;
ALTER TABLE governance.release_risk ADD FOREIGN KEY (project_id, risk_acceptance_id) REFERENCES governance.risk_acceptance(project_id, id) DEFERRABLE INITIALLY DEFERRED;
ALTER TABLE governance.release_risk ADD FOREIGN KEY (project_id, finding_id) REFERENCES reviews.finding(project_id, id) DEFERRABLE INITIALLY DEFERRED;
ALTER TABLE governance.audit_log ADD FOREIGN KEY (project_id) REFERENCES catalog.project(id);
ALTER TABLE governance.project_membership ADD FOREIGN KEY (project_id) REFERENCES catalog.project(id);

-- Draft append-only protection: application DB roles must not own tables or bypass triggers.
CREATE FUNCTION governance.reject_history_rewrite() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN RAISE EXCEPTION 'Historical snapshots are append-only; append a new version'; END; $$;
CREATE FUNCTION reviews.protect_run_history() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    IF TG_OP='DELETE' THEN RAISE EXCEPTION 'Review runs cannot be deleted'; END IF;
    -- BEFORE UPDATE cannot compare a not-yet-computed stored generated value.
    -- Its gate/baseline input columns remain protected by the comparison.
    IF OLD.status<>'Running' OR
       (to_jsonb(NEW)-ARRAY['status','result_digest','completed_snapshot_digest','completed_at','code_baseline_id']) IS DISTINCT FROM
       (to_jsonb(OLD)-ARRAY['status','result_digest','completed_snapshot_digest','completed_at','code_baseline_id'])
       THEN RAISE EXCEPTION 'Only one terminal completion may update a running snapshot'; END IF;
    IF NEW.status='Running' THEN RAISE EXCEPTION 'Completion must be terminal'; END IF;
    RETURN NEW;
END; $$;
CREATE TRIGGER protect_run BEFORE UPDATE OR DELETE ON reviews.review_run FOR EACH ROW EXECUTE FUNCTION reviews.protect_run_history();
CREATE TRIGGER append_only BEFORE UPDATE OR DELETE ON catalog.revision FOR EACH ROW EXECUTE FUNCTION governance.reject_history_rewrite();
CREATE TRIGGER append_only BEFORE UPDATE OR DELETE ON catalog.module FOR EACH ROW EXECUTE FUNCTION governance.reject_history_rewrite();
CREATE TRIGGER append_only BEFORE UPDATE OR DELETE ON catalog.capability FOR EACH ROW EXECUTE FUNCTION governance.reject_history_rewrite();
CREATE TRIGGER append_only BEFORE UPDATE OR DELETE ON catalog.reuse_candidate FOR EACH ROW EXECUTE FUNCTION governance.reject_history_rewrite();
CREATE TRIGGER append_only BEFORE UPDATE OR DELETE ON catalog.module_promotion FOR EACH ROW EXECUTE FUNCTION governance.reject_history_rewrite();
CREATE TRIGGER append_only BEFORE UPDATE OR DELETE ON catalog.promotion_evidence FOR EACH ROW EXECUTE FUNCTION governance.reject_history_rewrite();
CREATE TRIGGER append_only BEFORE UPDATE OR DELETE ON catalog.search_attempt FOR EACH ROW EXECUTE FUNCTION governance.reject_history_rewrite();
CREATE TRIGGER append_only BEFORE UPDATE OR DELETE ON catalog.search_scope FOR EACH ROW EXECUTE FUNCTION governance.reject_history_rewrite();
CREATE TRIGGER append_only BEFORE UPDATE OR DELETE ON catalog.search_match FOR EACH ROW EXECUTE FUNCTION governance.reject_history_rewrite();
CREATE TRIGGER append_only BEFORE UPDATE OR DELETE ON catalog.index_snapshot FOR EACH ROW EXECUTE FUNCTION governance.reject_history_rewrite();
CREATE TRIGGER append_only BEFORE UPDATE OR DELETE ON design.requirement_intake FOR EACH ROW EXECUTE FUNCTION governance.reject_history_rewrite();
CREATE TRIGGER append_only BEFORE UPDATE OR DELETE ON design.requirement FOR EACH ROW EXECUTE FUNCTION governance.reject_history_rewrite();
CREATE TRIGGER append_only BEFORE UPDATE OR DELETE ON design.design_artifact FOR EACH ROW EXECUTE FUNCTION governance.reject_history_rewrite();
CREATE TRIGGER append_only BEFORE UPDATE OR DELETE ON design.module_proposal FOR EACH ROW EXECUTE FUNCTION governance.reject_history_rewrite();
CREATE TRIGGER append_only BEFORE UPDATE OR DELETE ON design.design_version FOR EACH ROW EXECUTE FUNCTION governance.reject_history_rewrite();
CREATE TRIGGER append_only BEFORE UPDATE OR DELETE ON design.version_artifact FOR EACH ROW EXECUTE FUNCTION governance.reject_history_rewrite();
CREATE TRIGGER append_only BEFORE UPDATE OR DELETE ON design.version_proposal FOR EACH ROW EXECUTE FUNCTION governance.reject_history_rewrite();
CREATE TRIGGER append_only BEFORE UPDATE OR DELETE ON design.design_baseline FOR EACH ROW EXECUTE FUNCTION governance.reject_history_rewrite();
CREATE TRIGGER append_only BEFORE UPDATE OR DELETE ON design.design_change_request FOR EACH ROW EXECUTE FUNCTION governance.reject_history_rewrite();
CREATE TRIGGER append_only BEFORE UPDATE OR DELETE ON reviews.review_rule FOR EACH ROW EXECUTE FUNCTION governance.reject_history_rewrite();
CREATE TRIGGER append_only BEFORE UPDATE OR DELETE ON reviews.rule_version FOR EACH ROW EXECUTE FUNCTION governance.reject_history_rewrite();
CREATE TRIGGER append_only BEFORE UPDATE OR DELETE ON reviews.rule_set_version FOR EACH ROW EXECUTE FUNCTION governance.reject_history_rewrite();
CREATE TRIGGER append_only BEFORE UPDATE OR DELETE ON reviews.rule_set_member FOR EACH ROW EXECUTE FUNCTION governance.reject_history_rewrite();
CREATE TRIGGER append_only BEFORE UPDATE OR DELETE ON reviews.run_rule_version FOR EACH ROW EXECUTE FUNCTION governance.reject_history_rewrite();
CREATE TRIGGER append_only BEFORE UPDATE OR DELETE ON reviews.finding FOR EACH ROW EXECUTE FUNCTION governance.reject_history_rewrite();
CREATE TRIGGER append_only BEFORE UPDATE OR DELETE ON reviews.evidence FOR EACH ROW EXECUTE FUNCTION governance.reject_history_rewrite();
CREATE TRIGGER append_only BEFORE UPDATE OR DELETE ON reviews.design_conformance FOR EACH ROW EXECUTE FUNCTION governance.reject_history_rewrite();
CREATE TRIGGER append_only BEFORE UPDATE OR DELETE ON reviews.conformance_difference FOR EACH ROW EXECUTE FUNCTION governance.reject_history_rewrite();
CREATE TRIGGER append_only BEFORE UPDATE OR DELETE ON reviews.difference_evidence FOR EACH ROW EXECUTE FUNCTION governance.reject_history_rewrite();
CREATE TRIGGER append_only BEFORE UPDATE OR DELETE ON reviews.acceptance_session FOR EACH ROW EXECUTE FUNCTION governance.reject_history_rewrite();
CREATE TRIGGER append_only BEFORE UPDATE OR DELETE ON reviews.acceptance_step FOR EACH ROW EXECUTE FUNCTION governance.reject_history_rewrite();
CREATE TRIGGER append_only BEFORE UPDATE OR DELETE ON reviews.correction_record FOR EACH ROW EXECUTE FUNCTION governance.reject_history_rewrite();
CREATE TRIGGER append_only BEFORE UPDATE OR DELETE ON governance.approval FOR EACH ROW EXECUTE FUNCTION governance.reject_history_rewrite();
CREATE TRIGGER append_only BEFORE UPDATE OR DELETE ON governance.approval_prerequisite FOR EACH ROW EXECUTE FUNCTION governance.reject_history_rewrite();
CREATE TRIGGER append_only BEFORE UPDATE OR DELETE ON governance.risk_acceptance FOR EACH ROW EXECUTE FUNCTION governance.reject_history_rewrite();
CREATE TRIGGER append_only BEFORE UPDATE OR DELETE ON governance.final_release_decision FOR EACH ROW EXECUTE FUNCTION governance.reject_history_rewrite();
CREATE TRIGGER append_only BEFORE UPDATE OR DELETE ON governance.release_gate FOR EACH ROW EXECUTE FUNCTION governance.reject_history_rewrite();
CREATE TRIGGER append_only BEFORE UPDATE OR DELETE ON governance.release_risk FOR EACH ROW EXECUTE FUNCTION governance.reject_history_rewrite();
CREATE TRIGGER append_only BEFORE UPDATE OR DELETE ON governance.audit_log FOR EACH ROW EXECUTE FUNCTION governance.reject_history_rewrite();

-- Deferred verified-finding evidence existence check. Non-code evidence is valid; no code-line requirement.
CREATE FUNCTION reviews.require_verified_evidence() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    IF NEW.certainty='Verified' AND NOT EXISTS
       (SELECT 1 FROM reviews.evidence e WHERE e.project_id=NEW.project_id AND e.finding_id=NEW.id)
       THEN RAISE EXCEPTION 'Verified findings require verifiable evidence'; END IF;
    RETURN NEW;
END; $$;
CREATE CONSTRAINT TRIGGER verified_evidence AFTER INSERT ON reviews.finding DEFERRABLE INITIALLY DEFERRED
FOR EACH ROW EXECUTE FUNCTION reviews.require_verified_evidence();

-- These cross-row checks still require the approved transaction service / integration tests:
-- scope & digest equality, trusted human identity/RBAC/SoD, prerequisite Gate chain,
-- terminal-run result provenance, proposal confirmation, promotion evidence, index freshness,
-- scope observation vs match identity, final risk coverage/expiry/revocation at evidence consumption.
-- Gate 1 baseline_id is a reserved ID until Freeze; only code-baseline references require a stored frozen baseline.
-- Final decisions are evidence only. No deployment, network call or migration runner is defined here.
CREATE INDEX run_history_lookup ON reviews.review_run(project_id,review_case_id,started_at);
CREATE INDEX finding_run_lookup ON reviews.finding(project_id,review_run_id);
CREATE INDEX evidence_finding_lookup ON reviews.evidence(project_id,finding_id);
CREATE INDEX search_history_lookup ON catalog.search_attempt(project_id,searched_at);
CREATE INDEX search_scope_lookup ON catalog.search_scope(project_id,search_id);
CREATE INDEX decision_scope_lookup ON governance.approval(project_id,baseline_id,revision_id,purpose);
CREATE INDEX audit_time_lookup ON governance.audit_log(project_id,recorded_at);
COMMIT;
