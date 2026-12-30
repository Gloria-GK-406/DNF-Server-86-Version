using System.Collections.Frozen;
using Dfo.Pvf;
using Dfo.Pvf.Container;
using Dfo.Pvf.Schema;
using Dfo.Pvf.Tokens;
using Dfo.Server.Abstractions.Content;

namespace Dfo.Server.Infrastructure.Content;

/// <summary>Indexes native actions once for all activity reverse lookups. A candidate
/// still needs a unique, root-level action and a matching activity declaration.</summary>
internal sealed class PvfActivityStackableIndex(PvfArchiveProvider provider) : IContentWarmup
{
    internal sealed record ActionItem(int ItemId, IReadOnlyList<PvfToken> Action, PvfSection? Extension);

    private readonly Lazy<IReadOnlyDictionary<int, string>> stackables = new(() =>
        Paths(provider.Archive, "stackable/stackable.lst"));
    private readonly Lazy<IReadOnlyDictionary<int, string>> equipment = new(() =>
        Paths(provider.Archive, "equipment/equipment.lst"));
    private readonly Lock gate = new();
    private sealed record Candidates(ILookup<string, int> Actions, IReadOnlyCollection<int> Extensions);
    private Candidates? candidates;

    public string Name => "activity-stackable-index";

    public ValueTask<int> WarmAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!provider.IsConfigured) return ValueTask.FromResult(0);
        var lookup = Lookup(provider.Archive, cancellationToken);
        _ = equipment.Value;
        return ValueTask.FromResult(lookup.Actions.Count + lookup.Extensions.Count);
    }

    private static IReadOnlyDictionary<int, string> Paths(PvfArchive archive, string list)
    {
        var file = archive.FindFile(list);
        if (file < 0 || archive.GetEntry(file).DataSize == 0) return FrozenDictionary<int, string>.Empty;
        try { return PvfListFile.Paths(archive, list); }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException)
        {
            throw new InvalidDataException($"Missing or duplicate item definitions in {list}.", error);
        }
    }

    private Candidates Lookup(PvfArchive archive, CancellationToken ct = default)
    {
        lock (gate) return candidates ??= Index(archive, stackables.Value, ct);
    }

    internal IEnumerable<ActionItem> Find(string name, string stackableType = "[waste]") =>
        FindItems(name, stackableType, byExtension: false);

    internal IEnumerable<ActionItem> FindByExtension(string name, string type) =>
        FindItems(name, type, byExtension: true);

    /// <summary>Raw declarations may reserve their referenced items even when malformed.
    /// Only FindByExtension can supply eligible activity items.</summary>
    internal IEnumerable<(int ItemId, IReadOnlyList<PvfSection> Sections)> MarkedRoots(string name)
    {
        if (!provider.IsConfigured) yield break;
        var archive = provider.Archive;
        foreach (var id in Lookup(archive).Extensions)
        {
            IReadOnlyList<PvfSection>? sections;
            try
            {
                var path = "stackable/" + stackables.Value[id];
                sections = PvfDocument.TryOpen(archive, path, PvfPreamble.Ignore)?.AtRoot().Sections;
            }
            catch (Exception error) when (Unavailable(error)) { continue; }
            if (sections is not null && sections.Any(s => s.Name == name)) yield return (id, sections);
        }
    }

    private IReadOnlyList<ActionItem> FindItems(string name, string type, bool byExtension)
    {
        if (!provider.IsConfigured) return [];
        try
        {
            var archive = provider.Archive;
            var lookup = Lookup(archive);
            var found = new List<ActionItem>();
            foreach (var id in byExtension ? lookup.Extensions : lookup.Actions[name])
            {
                if (equipment.Value.ContainsKey(id)) continue;
                var path = "stackable/" + stackables.Value[id];
                var root = PvfDocument.TryOpen(archive, path, PvfPreamble.Ignore)?.AtRoot();
                if (root is null || !PvfStackableExtensions.PlainConsumable(archive, root.Sections, type,
                    allowAction: !byExtension)) continue;
                var extension = PvfStackableExtensions.Read(archive, path, root.Sections);
                if (byExtension)
                {
                    if (extension?.Name == name)
                        found.Add(new(id, [], extension));
                }
                else if (root.Sections.Where(s => s.Name == "[action type]").ToArray() is
                    [{ Values: [{ IsString: true } action, ..] values }] && archive.ResolveString(action.Value) == name)
                    found.Add(new(id, values, extension));
            }
            return found;
        }
        // This index is also queried by the ordinary item dispatcher and the GM activity list.
        // A missing, broken or synthetic archive must not turn unrelated items into activity boxes.
        catch (Exception error) when (Unavailable(error)) { return []; }
    }

    internal static bool Unavailable(Exception error) => error is InvalidDataException or PvfFormatException or IOException;

    internal bool IsPassiveMaterial(int itemId) => IsStackable(itemId, "[material]", passive: true);

    internal PvfDocument? OpenStackable(int itemId) =>
        provider.IsConfigured && stackables.Value.TryGetValue(itemId, out var path) && !equipment.Value.ContainsKey(itemId)
            ? PvfDocument.TryOpen(provider.Archive, "stackable/" + path, PvfPreamble.Ignore) : null;

    internal bool IsStackable(int itemId, string? type = null, bool passive = false)
    {
        try
        {
            if (OpenStackable(itemId) is not { } document) return false;
            if (type is null) return true;
            var archive = provider.Archive;
            var root = document.AtRoot();
            return passive
                ? PvfStackableExtensions.PlainConsumable(archive, root.Sections, type)
                    && PvfStackableExtensions.Read(archive, "stackable/" + stackables.Value[itemId], root.Sections) is null
                : PvfStackableExtensions.HasType(archive, root.Sections, type);
        }
        catch (Exception error) when (Unavailable(error)) { return false; }
    }

    // Only a one-material recipe with an unrestricted, explicit link back to this product
    // identifies the material to award. The craft domain charges the quantities from the plan.
    internal int? SingleMaterial(int productId)
    {
        if (!provider.IsConfigured) return null;
        try
        {
            var plan = PvfRecipeContentSource.ReadCompoundProduct(provider.Archive, productId, stackables.Value, equipment.Value);
            return plan is { Required: [{ ItemId: var material }] } ? material : null;
        }
        catch (Exception error) when (Unavailable(error)) { return null; }
    }

    private static Candidates Index(PvfArchive archive, IReadOnlyDictionary<int, string> paths, CancellationToken ct)
    {
        var tag = archive.GetTag(PvfField.Tokens("[action type]", optional: true));
        var matches = new HashSet<(string Name, int Id)>();
        var marked = new HashSet<int>();
        var extensionTags = new Dictionary<int, bool>();
        foreach (var (id, path) in paths)
        {
            ct.ThrowIfCancellationRequested();
            var fullPath = "stackable/" + path;
            var index = archive.FindFile(fullPath);
            if (id <= 0 || index < 0 || !archive.GetEntry(index).IsScript) continue;
            if (PvfStackableExtensions.HasStock(fullPath)) marked.Add(id);
            var reader = archive.OpenScript(index);
            while (reader.Read(out var token))
            {
                if (token.Kind != PvfTokenKind.Identifier) continue;
                if (tag.Matches(token) && reader.TryReadSectionValue(out var value) && value.IsString)
                    matches.Add((archive.ResolveString(value.Value), id));
                if (!extensionTags.TryGetValue(token.Value, out var extension))
                    extensionTags[token.Value] = extension =
                        archive.ResolveString(token.Value).StartsWith("[server ", StringComparison.OrdinalIgnoreCase);
                if (extension) marked.Add(id);
            }
        }
        return new(matches.ToLookup(row => row.Name, row => row.Id, StringComparer.Ordinal), marked);
    }
}
