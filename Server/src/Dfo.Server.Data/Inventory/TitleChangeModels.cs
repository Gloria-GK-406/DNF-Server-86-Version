using Dfo.Server.Data.World;

namespace Dfo.Server.Data.Inventory;

public enum TitleChangeRejection
{
    None,
    NoSession,
    InvalidRequest,
    ItemUnavailable,
    UnsupportedContent,
}

/// <summary>Values staged within the command transaction; publish only after commit.</summary>
public sealed record TitleChangeReceipt(
    SelectedSessionIdentity Session,
    BusinessSlot SourceSlot,
    BusinessSlot TargetSlot,
    int SourceItemId,
    int TargetItemId,
    int ResultItemId,
    bool IsSuccessBranch,
    ItemSnapshot? SourceRemaining,
    ItemSnapshot Target,
    IReadOnlyList<BusinessSlot> ChangedSlots,
    DateTimeOffset PreparedAt);

public sealed record TitleChangeResult(TitleChangeRejection Rejection, TitleChangeReceipt? Receipt = null);
