namespace AI.SQG.Adapters.Abstractions;
public sealed record SourceIssue(Guid Id,int Rule,string Summary,string Severity,string Certainty,string File,int Line,string Evidence,string Improvement);
public sealed record SourceInspection(string SchemaVersion,string Tool,string Version,string Category,
    string Scope,string[] Files,SourceIssue[] Issues,string[] Limitations);
public interface IControlledSourceInspector { SourceInspection Inspect(byte[] package); }
