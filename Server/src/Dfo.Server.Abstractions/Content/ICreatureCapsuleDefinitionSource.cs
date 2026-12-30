using Dfo.Server.Data.Content;

namespace Dfo.Server.Abstractions.Content;

public interface ICreatureCapsuleDefinitionSource
{
    CreatureSealTool? SealTool(int itemId);
    ValueTask<CreatureCapsuleTables> GetAsync(CancellationToken cancellationToken);
}
