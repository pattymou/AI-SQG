namespace AI.SQG.Adapters.Abstractions;

public interface IArtifactStore
{
    string Put(Guid project, Guid intake, Guid id, string extension, byte[] bytes);
    byte[] Read(string key, string expectedDigest);
}
public sealed record ModuleAdvice(string Responsibility, string InterfaceContract, string ChangeReason,
    string ReusePotential, string NoSplitRationale, string Classification);
public sealed record DesignAdvice(string SchemaVersion, bool IsTestDouble, string InputDigest, ModuleAdvice[] Proposals,
    string SourceIdentifier="DEV-TEST-DOUBLE",string ToolName="Deterministic design fixture",string ToolVersion="1.0",
    string InputSummary="Text-only requirement; no external repository execution",
    string OutputSummary="Editable deterministic proposals; no real AI inference");
