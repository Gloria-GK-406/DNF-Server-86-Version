namespace Dfo.Server.Abstractions.Events;

public interface ISeriaDecorationMaterialSource
{
    // Ordered by stage, starting at stage one.
    IReadOnlyList<int>? Load();
}
