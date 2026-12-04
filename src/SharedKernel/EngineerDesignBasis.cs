namespace AI.SQG.SharedKernel;

// Versioned design input, NOT an ApprovalReceipt or company quality approval.
// Application loads it from the role-guarded DEV baseline; never bind from request JSON.
public sealed class EngineerDesignBasis
{
    public ReviewScope Scope {get;}
    public string ConfirmedBy {get;}
    public DateTimeOffset ConfirmedAt {get;}
    public string ConfirmationDigest {get;}
    public EngineerDesignBasis(ReviewScope scope,string subject,DateTimeOffset at,string digest)
    {
        if(scope.Source is not null)throw new ArgumentException("Engineering confirmation is design-only.");
        Scope=scope;ConfirmedBy=Contract.Text(subject);ConfirmedAt=at;ConfirmationDigest=Contract.Digest(digest);
    }
    public void Require(ReviewScope target,DateTimeOffset at)
    {
        if(!Scope.SameDesign(target)||ConfirmedAt>at)throw new InvalidOperationException("Engineer confirmation belongs to another version or future time.");
    }
}
