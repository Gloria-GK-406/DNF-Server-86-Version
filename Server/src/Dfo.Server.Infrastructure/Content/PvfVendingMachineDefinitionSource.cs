using System.Collections.Frozen;
using System.Collections.Immutable;
using Dfo.Pvf.Schema;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Data.Inventory;

namespace Dfo.Server.Infrastructure.Content;

internal sealed class PvfVendingMachineDefinitionSource(PvfArchiveProvider provider, PvfActivityStackableIndex items)
    : IVendingMachineDefinitionSource
{
    private static class Fields
    {
        internal static readonly PvfField<bool> ItemGroupField = PvfField.Marker("[item group]");
        internal static readonly PvfField<int> GroupNumField = PvfField.Int32("[group num]");
        internal static readonly PvfField<IReadOnlyList<int>> MaterialField = PvfField.Int32List("[material]");
        internal static readonly PvfField<IReadOnlyList<int>> OutputField = PvfField.Int32List("[output]");
        internal static readonly PvfField<bool> CloseOutputField = PvfField.Marker("[/output]");
        internal static readonly PvfField<bool> CloseItemGroupField = PvfField.Marker("[/item group]");
    }

    private FrozenDictionary<(int, int), VendingMachineDefinition>? definitions;
    private readonly Lock gate = new();
    public int Initialize()
    {
        lock (gate)
        {
            if (definitions is not null) return definitions.Count;
            // Only captured ordinary (1) and advanced (3) black-diamond machines are enabled.
            // Event machines still require their own policy and evidence.
            var parsed = new Dictionary<(int, int), VendingMachineDefinition>();
            var rows = PvfListFile.Read(provider.Archive, "etc/vendingmachine.lst");
            foreach (var machineId in new[] { 1, 3 })
            {
                if (rows.Where(row => row.Id == machineId).ToArray() is not [var row])
                    throw new InvalidDataException($"Expected one entry for black diamond machine {machineId}.");
                var machine = ReadMachine("etc/" + row.RelativePath, machineId);
                parsed.Add((machineId, machine.GroupId), machine);
            }
            definitions = parsed.ToFrozenDictionary();
            return definitions.Count;
        }
    }

    private VendingMachineDefinition ReadMachine(string path, int machineId)
    {
        var archive = provider.Archive;
        var document = PvfDocument.Open(archive, path);
        var sections = document.Sections;
        var next = 0;
        // A21 copies the first group's cost (VA 02349C88), then writes literal group 1
        // (0234969E). Do not make additional, event-specific groups addressable via CMD 00D7.
        Read(Fields.ItemGroupField);
        int? group = null;
        IReadOnlyList<int>? material = null;
        ImmutableArray<VendingReward> rewards = [];
        while (next < sections.Count && !Fields.CloseItemGroupField.Matches(sections[next].Name))
        {
            var name = sections[next].Name;
            if (group is null && Fields.GroupNumField.Matches(name))
                group = Read(Fields.GroupNumField);
            else if (material is null && Fields.MaterialField.Matches(name))
                material = Read(Fields.MaterialField);
            else if (rewards.IsEmpty && Fields.OutputField.Matches(name))
            {
                rewards = ParseRewards(Read(Fields.OutputField));
                Read(Fields.CloseOutputField);
            }
            else throw new InvalidDataException($"Unexpected or repeated vending field {name} in {path}.");
        }
        Read(Fields.CloseItemGroupField);
        if (group != 1 || document.ReadAll(Fields.GroupNumField).Count(id => id == 1) != 1
            || next < sections.Count && !Fields.ItemGroupField.Matches(sections[next].Name)
            || material is not [> 0, 1] || rewards.IsEmpty || !items.IsPassiveMaterial(material[0]))
            throw new InvalidDataException($"Invalid or ambiguous black diamond machine group in {path}.");
        return new(machineId, group.Value, material[0], material[1], rewards);

        T Read<T>(PvfField<T> field)
        {
            if (next == sections.Count || !field.Matches(sections[next].Name))
                throw new InvalidDataException($"Expected vending field {field.Name} in {path}.");
            return field.Decode(archive, sections[next++].Values, path);
        }
    }

    internal static ImmutableArray<VendingReward> ParseRewards(IReadOnlyList<int> values)
    {
        if (values.Count == 0 || values.Count % 4 != 0) throw new InvalidDataException("Invalid vending output rows.");
        var result = ImmutableArray.CreateBuilder<VendingReward>();
        long total = 0;
        for (var i = 0; i < values.Count; i += 4)
        {
            if (values[i] <= 0 || values[i + 1] < 0 || values[i + 2] <= 0 || values[i + 3] is < 0 or > 1)
                throw new InvalidDataException("Invalid vending output value.");
            total = checked(total + values[i + 1]);
            result.Add(new(new(values[i], values[i + 2]), total, values[i + 3] == 1));
        }
        if (total <= 0) throw new InvalidDataException("Empty vending probability mass.");
        return result.ToImmutable();
    }
    public VendingMachineDefinition GetRequired(int machineId, int groupId) =>
        (definitions ?? throw new InvalidOperationException("Vending cache is not initialized."))
        .TryGetValue((machineId, groupId), out var definition) ? definition
        : throw new OpeningRejectedException(OpeningRejection.InvalidRequest, $"Unknown vending machine/group {machineId}/{groupId}.");
}
