namespace AI.SQG.Adapters.Abstractions;

public sealed record DocumentReading(string Status,string Text,string[] Unrecognized,string Tool,string Version);
public interface IDocumentReader { DocumentReading Read(string extension,byte[] bytes); }
