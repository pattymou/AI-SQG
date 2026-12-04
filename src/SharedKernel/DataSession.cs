namespace AI.SQG.SharedKernel;

// Minimal shared transaction boundary for same-process module composition.
// SQL belongs to its owning module; all external values are bound parameters.
public interface IDataSession : IDisposable
{
    List<string?[]> Query(string sql, params string?[] values);
    void Commit();
}
public interface IDataSessions { IDataSession Open(string verifiedSubject); }
public sealed class StaleVersionException(string? message=null) : Exception(message??"資料版本或狀態已變更，請重新載入。");
public static class DevSubjects
{
    public static string Require(ICurrentActor actor)
    {
        if(actor.Principal.Identity?.IsAuthenticated!=true || actor.Principal.Identity.AuthenticationType!="AI-SQG-DEV-TEST" ||
           actor.Principal.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value!=actor.Subject ||
           actor.Subject is not ("dev-engineer" or "dev-reviewer" or "dev-observer" or "dev-acceptance" or "dev-release"))
            throw new UnauthorizedAccessException("請先選擇DEV測試身分。");
        return actor.Subject;
    }
    public static void Engineer(ICurrentActor actor) { if(Require(actor)!="dev-engineer") throw new UnauthorizedAccessException("此DEV操作需要工程師身分。"); }
}
