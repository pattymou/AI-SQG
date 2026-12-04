using AI.SQG.SharedKernel;

namespace AI.SQG.Governance.Contracts;

public interface IGateDecisions
{
    ApprovalReceipt? Record(IDataSession session, Guid project, Guid target, Guid version, string digest,
        string submittedBy, HumanDecision decision, string reason);
}
