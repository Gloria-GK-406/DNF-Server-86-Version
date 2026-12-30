using Dfo.Pvf;
using Dfo.Pvf.Schema;
using Dfo.Pvf.Tokens;
using Dfo.Server.Abstractions.Content;

namespace Dfo.Server.Infrastructure.Content;

/// <summary>Distinguishes A21 direct purchases from fixed targets carried as items.</summary>
internal static class PvfStackableShopServices
{
    internal enum Kind { None, ClientService, InventoryKit, Disabled, Invalid }

    internal readonly record struct Binding(Kind Source, InventoryExpansionGrant? Expansion = null)
    {
        // Malformed or retired services must not fall through to ordinary physical delivery.
        internal bool IsService => Source != Kind.None;
        internal bool Invalid => Source == Kind.Invalid;
        internal InventoryExpansionGrant? DirectPurchase => Source == Kind.ClientService ? Expansion : null;
    }

    internal static Binding Decode(PvfArchive archive, int itemId, IReadOnlyList<PvfSection> root, PvfSection? declaration)
    {
        // The client checks the catalog template. An added server effect must not repurpose it.
        if (A21CeraShopServices.IsBound(itemId))
            return declaration is null && Compatible(archive, root, itemId == A21CeraShopServices.CharacterRenameCard)
                ? new(Kind.ClientService, A21CeraShopServices.FixedExpansion(itemId)) : new(Kind.Invalid);

        if (declaration is null) return default;
        if (declaration.Name != "[server expansion]")
            return root.Any(s => s.Name == "[server expansion]") ? new(Kind.Invalid) : default;
        if (declaration.Values is not [{ Kind: PvfTokenKind.Int32, Value: var kind },
            { Kind: PvfTokenKind.Int32, Value: var target }]) return new(Kind.Invalid);

        // A retired kit may still carry an incompatible native upgrade action.
        if (kind == 0 && target == 0)
            return PvfStackableExtensions.HasType(archive, root, "[etc]") ? new(Kind.Disabled) : new(Kind.Invalid);
        return kind switch
        {
            1 when target is >= 24 and <= 200 && (target - 8) % 16 == 0
                && CompatibleKit(archive, root, "[upgrade cargo]") =>
                new(Kind.InventoryKit, new(InventoryExpansionKind.PersonalCargo, target)),
            2 when target is 8 or 16 or 24 && CompatibleKit(archive, root, "[upgrade inventory]") =>
                new(Kind.InventoryKit, new(InventoryExpansionKind.Main, target)),
            _ => new(Kind.Invalid),
        };
    }

    private static bool CompatibleKit(PvfArchive archive, IReadOnlyList<PvfSection> root, string action)
    {
        // A matching action gives A21 its right-click entry. The declared target replaces the
        // one-step effect. Actionless silver/gold kits remain deliverable as package rewards.
        var actions = root.Where(s => s.Name == "[action type]").ToArray();
        if (actions.Length == 0) return Compatible(archive, root, rename: false);
        if (actions is not [{ Values: [{ IsString: true } name] }] || archive.ResolveString(name.Value) != action)
            return false;
        var places = root.Where(s => s.Name == "[action usable place]").ToArray();
        if (places.Length != 0 && (places is not [{ Values: [{ IsString: true } first, { IsString: true } second] }]
            || (archive.ResolveString(first.Value), archive.ResolveString(second.Value)) is not
                (("[village]", "[seria room]") or ("[seria room]", "[village]"))))
            return false;
        return Compatible(archive, root.Where(s => s.Name is not ("[action type]" or "[action usable place]")).ToArray(),
            rename: false);
    }

    private static bool Compatible(PvfArchive archive, IReadOnlyList<PvfSection> root, bool rename)
    {
        if (!PvfStackableExtensions.PlainConsumable(archive, root, "[etc]")) return false;
        int? minimum = null, maximum = null;
        foreach (var section in root)
        {
            switch (section.Name)
            {
                case "[usable job]":
                    if (section.Values is not [{ IsString: true } job] || archive.ResolveString(job.Value) != "[all]")
                        return false;
                    break;
                case "[minimum level]":
                    if (minimum is not null || section.Values is not [{ Kind: PvfTokenKind.Int32, Value: >= 0 } min])
                        return false;
                    minimum = min.Value;
                    break;
                case "[maximum level]":
                    if (maximum is not null || section.Values is not [{ Kind: PvfTokenKind.Int32, Value: > 0 } max])
                        return false;
                    maximum = max.Value;
                    break;
                case "[package data]" or "[disguise appendage]" or "[action usable place]" or "[action usable dungeon]"
                    or "[usable dungeon]" or "[limit dungeon]" or "[total usable count]" or "[expiration date]":
                    return false;
            }
        }
        // Only the rename flow evaluates a character's level when the card is redeemed.
        return rename ? minimum is > 0 && (maximum is null || maximum >= minimum)
            : minimum is null or <= 1 && maximum is null or >= 86;
    }
}
