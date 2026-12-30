using System.Collections.Frozen;
using Dfo.Pvf;
using Dfo.Pvf.Schema;
using Dfo.Pvf.Tokens;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Data.Inventory;
using static Dfo.Server.Infrastructure.Content.PvfEquipmentReinforcementDefinitionSource;

namespace Dfo.Server.Infrastructure.Content;

/// <summary>The Phoenix upgrade tool replaces the level of a phoenix weapon within the range its script names.</summary>
internal sealed class PvfPhoenixWeaponUpgradeTicketReader : IPvfUpgradeTicketReader
{
    private static readonly PvfField<IReadOnlyList<PvfToken>> Rewards = PvfField.Tokens("[reward item index]");
    private static readonly PvfField<IReadOnlyList<PvfToken>> Tools = PvfField.Tokens("[phoenix weapon upgrade item]");

    public IEnumerable<(int ItemId, bool UseReader)> Bindings(PvfArchive archive)
    {
        if (PvfDocument.TryOpen(archive, PvfPhoenixWeaponDefinitionSource.WeaponPath)?.AtRoot() is not { } activity)
            yield break;
        // Inconsistent or duplicate rows must not turn the free tool into an unrestricted portable upgrade.
        var ticket = ResolveTicket(activity);
        foreach (var id in activity.Sections.Where(row => row.Name == Rewards.Name || row.Name == Tools.Name)
                     .SelectMany(row => row.Values).Where(item => item is { Kind: PvfTokenKind.Int32, Value: > 0 })
                     .Select(item => item.Value).Distinct())
            yield return (id, id == ticket);
    }

    private static int? ResolveTicket(PvfDocument activity)
    {
        // The reward row names the duration voucher first, then the free tool. The upgrade list also
        // contains fixed-level tickets, which must continue to use their own ticket declarations.
        if (!activity.TryRead(Rewards, PvfRepeats.AsUndeclared, out var rewards)
            || rewards is not [{ Kind: PvfTokenKind.Int32, Value: > 0 } voucher, { Kind: PvfTokenKind.Int32, Value: > 0 } tool]
            || voucher.Value == tool.Value
            || PvfPhoenixWeaponDefinitionSource.VoucherId(activity) != voucher.Value
            || !activity.TryRead(Tools, PvfRepeats.AsUndeclared, out var tools)
            || tools.Any(item => item is not { Kind: PvfTokenKind.Int32, Value: > 0 })
            || tools.Contains(voucher) || tools.Count(item => item == tool) != 1)
            return null;
        return tool.Value;
    }

    public EquipmentUpgradeTicketDefinition? Read(PvfArchive archive, string path, PvfDocument document)
    {
        var sections = document.AtRoot().Sections;
        if (!PvfStackableExtensions.HasType(archive, sections, "[town and dungeon]")
            || PvfStackableExtensions.Read(archive, path, sections) is not null) return null;
        var action = PvfSections.Single(sections, Fields.ActionTypeField, PvfRepeats.AsUndeclared, path);
        if (action?.Values is not { Count: 3 } values || !TryName(archive, values[0], out var actionName)
            || actionName != "portable upgrade" || !TryInt(values[1], out var minimum) || minimum is < 0 or > 30
            || !TryInt(values[2], out var maximum) || maximum < minimum || maximum > 30)
            return null;
        var index = document.Sections.ToList().IndexOf(action);
        if (index + 1 >= document.Sections.Count || document.Sections[index + 1] is not { Name: "[/action type]", Values.Count: 0 }
            || PvfSections.Single(sections, PortableItemLevels, PvfRepeats.AsUndeclared, path)?.Values is not { Count: 2 } levels
            || !TryInt(levels[0], out var minimumEquipment) || minimumEquipment < 1
            || !TryInt(levels[1], out var maximumEquipment) || maximumEquipment < minimumEquipment)
            return null;
        if (PvfDocument.TryOpen(archive, PvfPhoenixWeaponDefinitionSource.WeaponPath)?.AtRoot() is not { } activity
            || PvfPhoenixWeaponDefinitionSource.ReadWeaponPairs(activity) is not { Count: > 0 } weapons) return null;

        // The Phoenix item describes a replacement level. Its original distribution is undocumented.
        return new(EquipmentUpgradeKind.Reinforcement, 0, 100, "random", -1)
        {
            RandomLevels = Array.AsReadOnly(Enumerable.Range(minimum + 1, maximum - minimum + 1)
                .Select(level => new EquipmentUpgradeTicketLevel((byte)level, 1)).ToArray()),
            AllowedRarities = Rarities.Values.Order().ToArray(),
            AllowedTargetItemIds = weapons.Keys.Concat(weapons.Values).ToFrozenSet(),
            AllowedEquipmentLevels = (minimumEquipment, maximumEquipment),
            AllowedCurrentUpgradeLevels = (minimum, maximum),
            SlotRestriction = 1,
        };
    }
}
