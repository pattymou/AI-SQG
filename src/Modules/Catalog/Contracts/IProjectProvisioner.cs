using AI.SQG.SharedKernel;
namespace AI.SQG.Catalog.Contracts;
public interface IProjectProvisioner { Guid Create(IDataSession session,string name); }
