using AI.SQG.SharedKernel;

namespace AI.SQG.Catalog.Application;

public sealed record ProjectView(Guid Id, string Name);
public sealed record CapabilityView(Guid ProjectId,string ProjectName,Guid Id,string Name,string Version,string Digest);
public sealed record SearchView(Guid Id,string Conclusion,string Scope,string Method,IReadOnlyList<CapabilityView> Matches);
public sealed class ProjectCatalog(IDataSessions sessions,ICurrentActor actor,IWorkspaceAuthorization authorization)
{
    public IReadOnlyList<ProjectView> List()
    {
        using var s=sessions.Open(authorization.Require(actor,WorkspaceAction.Read));
        return s.Query("SELECT id::text,name FROM catalog.project ORDER BY name").Select(r=>new ProjectView(Guid.Parse(r[0]!),r[1]!)).ToArray();
    }
    public Guid Create(string name)
    {
        authorization.Require(actor,WorkspaceAction.AuthorDraft);Contract.Text(name);
        using var s=sessions.Open(actor.Subject);
        var id=Guid.Parse(s.Query("SELECT catalog.create_dev_project($1)::text",name.Trim())[0][0]!);s.Commit();return id;
    }
    public void Rename(Guid project,string name)
    {
        authorization.Require(actor,WorkspaceAction.AuthorDraft);Contract.Text(name);
        using var s=sessions.Open(actor.Subject);
        if(s.Query("UPDATE catalog.project SET name=$2 WHERE id=$1::uuid RETURNING id",project.ToString(),name.Trim()).Count!=1) throw new UnauthorizedAccessException();
        s.Query("SELECT governance.record_dev_event($1::uuid,'ProjectRenamed',$1::uuid,$2)",project.ToString(),Contract.Hash(name));s.Commit();
    }
    public void Register(Guid project,string name,string version,string responsibility,string contract)
    {
        authorization.Require(actor,WorkspaceAction.AuthorDraft);Contract.Text(name);Contract.Text(version);Contract.Text(responsibility);Contract.Text(contract);
        using var s=sessions.Open(actor.Subject);var id=Guid.NewGuid();
        s.Query("INSERT INTO catalog.module(project_id,id,logical_id,name,version,classification,owner_subject_id,external_interfaces,maintenance_risks) VALUES($1::uuid,$2::uuid,$2::uuid,$3,$4,'Internal',$5,$6,$7)",project.ToString(),id.ToString(),name,version,actor.Subject,contract,responsibility);
        s.Query("INSERT INTO catalog.capability(project_id,id,module_id,name,version,contract_digest) VALUES($1::uuid,$2::uuid,$3::uuid,$4,$5,$6)",project.ToString(),Guid.NewGuid().ToString(),id.ToString(),name,version,Contract.Hash(contract));
        s.Query("SELECT governance.record_dev_event($1::uuid,'CapabilityRegistered',$2::uuid,$3)",project.ToString(),id.ToString(),Contract.Hash(name,version,contract));s.Commit();
    }
    public SearchView Search(Guid project,string query,Guid[] sourceProjects)
    {
        Contract.Text(query);ArgumentNullException.ThrowIfNull(sourceProjects); if(sourceProjects.Length==0) throw new ArgumentException("請選擇查詢範圍。");
        using var s=sessions.Open(authorization.Require(actor,WorkspaceAction.Read));
        if(s.Query("SELECT id FROM catalog.project WHERE id=$1::uuid",project.ToString()).Count!=1) throw new UnauthorizedAccessException();
        var allowed=s.Query("SELECT id::text FROM catalog.project").Select(r=>Guid.Parse(r[0]!)).ToHashSet();
        var id=Guid.NewGuid();
        if(sourceProjects.Any(p=>!allowed.Contains(p))) {
            s.Query("INSERT INTO catalog.search_attempt(project_id,id,query,searched_at,conclusion) VALUES($1::uuid,$2::uuid,$3,clock_timestamp(),'Incomplete')",project.ToString(),id.ToString(),query);
            s.Query("SELECT governance.record_dev_event($1::uuid,'CatalogScopeDenied',$2::uuid,$3)",project.ToString(),id.ToString(),Contract.Hash(string.Join(',',sourceProjects.Order())));
            s.Commit();throw new UnauthorizedAccessException("查詢範圍未獲授權；沒有推定該專案不存在或沒有相似能力。");
        }
        var matches=new List<CapabilityView>();var scopes=new List<(Guid Project,Guid Repo,int Count)>();var incomplete=false;
        foreach(var source in sourceProjects.Distinct()) {
            var rows=s.Query("SELECT c.project_id::text,p.name,c.id::text,c.name,c.version,c.contract_digest FROM catalog.capability c JOIN catalog.project p ON p.id=c.project_id WHERE c.project_id=$1::uuid AND c.name ILIKE '%'||$2||'%' ORDER BY c.name",source.ToString(),query);
            matches.AddRange(rows.Select(r=>new CapabilityView(Guid.Parse(r[0]!),r[1]!,Guid.Parse(r[2]!),r[3]!,r[4]!,r[5]!)));
            var repos=s.Query("SELECT id::text FROM catalog.repository WHERE project_id=$1::uuid AND remote_uri LIKE 'urn:ai-sqg:manual:%'",source.ToString());
            if(repos.Count==0)incomplete=true;
            foreach(var repo in repos) scopes.Add((source,Guid.Parse(repo[0]!),rows.Count));
        }
        var conclusion=incomplete?"Incomplete":matches.Count==0 ? "NoMatches" : "MatchesFound";
        s.Query("INSERT INTO catalog.search_attempt(project_id,id,query,searched_at,conclusion) VALUES($1::uuid,$2::uuid,$3,clock_timestamp(),$4)",project.ToString(),id.ToString(),query,conclusion);
        foreach(var scope in scopes) {
            var scopeId=Guid.NewGuid();
            s.Query("INSERT INTO catalog.search_scope(project_id,id,search_id,source_project_id,repository_id,\"authorization\",outcome,index_version,freshness,indexed_at) VALUES($1::uuid,$2::uuid,$3::uuid,$4::uuid,$5::uuid,'Allowed',$6,'dev-catalog-direct/1','Fresh',clock_timestamp())",project.ToString(),scopeId.ToString(),id.ToString(),scope.Project.ToString(),scope.Repo.ToString(),scope.Count==0 ? "NoMatches":"Matches");
            foreach(var match in matches.Where(m=>m.ProjectId==scope.Project))
                s.Query("INSERT INTO catalog.search_match(project_id,id,search_scope_id,source_project_id,capability_id,version,contract_digest) VALUES($1::uuid,$2::uuid,$3::uuid,$4::uuid,$5::uuid,$6,$7)",project.ToString(),Guid.NewGuid().ToString(),scopeId.ToString(),match.ProjectId.ToString(),match.Id.ToString(),match.Version,match.Digest);
        }
        s.Commit();return new(id,conclusion,string.Join(", ",sourceProjects),"僅DEV已登錄目錄即時快照；不是企業Repo索引完整性證明",matches);
    }
}
