using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using AI.SQG.SharedKernel;
[assembly: InternalsVisibleTo("AI.SQG.Governance.Application")]
namespace AI.SQG.Governance.Domain;

// Internal server persistence mapping; never a request DTO or public receipt constructor.
internal static class ApprovalMaterializer
{
    internal static ApprovalReceipt Restore(Guid id,ApprovalPurpose purpose,Guid target,ReviewScope scope,
        string digest,string subject,DateTimeOffset at,IEnumerable<Guid> prerequisites)
    {
        return new(Contract.Id(id),Contract.Defined(purpose),Contract.Id(target),scope,Contract.Digest(digest),
            Contract.Text(subject),at,prerequisites.Select(Contract.Id).ToImmutableArray());
    }
}
