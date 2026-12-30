namespace Dfo.Server.Abstractions.Events;

public sealed record BeanstalkItems(int PotionId, int LeafId);

public interface IBeanstalkItemContentSource
{
    BeanstalkItems? Load();
}
