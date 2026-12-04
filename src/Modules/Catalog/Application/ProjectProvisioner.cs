using AI.SQG.SharedKernel;
using AI.SQG.Catalog.Contracts;
namespace AI.SQG.Catalog.Application;
public sealed class ProjectProvisioner(ICurrentActor actor,IWorkspaceAuthorization authorization) : IProjectProvisioner
{
    public Guid Create(IDataSession session,string name)
    {
        authorization.Require(actor,WorkspaceAction.AuthorDraft);Contract.Text(name);
        return Guid.Parse(session.Query("SELECT catalog.create_dev_project($1)::text",name.Trim())[0][0]!);
    }
}
