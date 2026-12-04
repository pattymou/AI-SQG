using AI.SQG.Adapters.Abstractions;

namespace AI.SQG.Adapters.Disabled;

// No HTTP client, model endpoint, credential access, fabricated output or outbound traffic.
public sealed class UnavailableAiAnalysis : IAiAnalysis
{
    public AiAvailability Availability=>new(false,false,["Company authorization reference and data scope","Internal service endpoint and protocol","Text/vision model IDs and limits","Controlled credential reference","Retention/TLS/logging policy and non-sensitive smoke authorization"]);
    public Task<AdapterResult> AnalyzeAsync(AiAnalysisRequest request,CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(new AdapterResult(request.CorrelationId,AdapterStatus.Disabled,"UNCONFIGURED","Real AI unavailable","1.0",request.InputDigest,null,"BLOCKED: no authorized model; no document or source was transmitted."));
    }
}
