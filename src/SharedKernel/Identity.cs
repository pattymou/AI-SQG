using System.Security.Claims;

namespace AI.SQG.SharedKernel;

// Supplied only by a trusted server composition, never bound from incoming JSON.
public interface ICurrentActor
{
    ClaimsPrincipal Principal { get; }
    string Subject { get; }
}
public enum WorkspaceAction { Read, AuthorDraft, ReviewGate1, AcceptUse, CloseCase }
public interface IWorkspaceAuthorization
{
    // Returns the trusted subject after authorization; implementations are composition-owned.
    string Require(ICurrentActor actor,WorkspaceAction operation);
}

public static class WorkspaceOperationContext
{
    private static readonly AsyncLocal<WorkspaceAction?> CurrentAction = new();
    public static WorkspaceAction? Current => CurrentAction.Value;
    public static void Set(WorkspaceAction action) => CurrentAction.Value = action;
}
