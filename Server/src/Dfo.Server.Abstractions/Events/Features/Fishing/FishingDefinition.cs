using System.Collections.Immutable;
using Dfo.Server.Abstractions.Content;

namespace Dfo.Server.Abstractions.Events;

public static class FishingClient
{
    public const int MerchantNpcId = 20204;
    public const int MerchantShopId = 101215;
    // The A21 0x01B2 response handler tests this exact template at RVA 0x00B32D11.
    public const int MusicBox = 10002928;
}

public sealed record FishingTier(int BaitId, OpeningPackageDefinition Pool);
public sealed record FishingBaitStep(int AtSeconds, int BaitId, int Count);
public sealed record FishingDefinition(ImmutableArray<FishingTier> Tiers, ImmutableArray<FishingBaitStep> Steps,
    ImmutableArray<int> Fish, int Can, int RareBag, int NoCatch);

public interface IFishingContentSource
{
    ValueTask<FishingDefinition?> LoadAsync(CancellationToken ct);
}
