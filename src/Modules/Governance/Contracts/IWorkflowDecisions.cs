using AI.SQG.SharedKernel;
namespace AI.SQG.Governance.Contracts;
public interface IWorkflowDecisions
{
    ApprovalReceipt Read(IDataSession session,Guid project,Guid approval);
    EngineerDesignBasis? EngineerBasis(IDataSession session,ReviewScope scope);
    ApprovalReceipt? Record(IDataSession session,ApprovalPurpose purpose,Guid target,ReviewScope scope,
        string snapshot,string submittedBy,HumanDecision decision,string reason,Guid[] prerequisites);
    Guid Close(IDataSession session,ReviewScope scope,Guid[] gates,string reason);
    void ReturnFinal(IDataSession session,ReviewScope scope,Guid[] gates,string reason);
}
