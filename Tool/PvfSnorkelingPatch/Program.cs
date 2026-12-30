using System.Text;
using System.Security.Cryptography;
using PvfPackageContentRepair;
using Dfo.Pvf.Tokens;
using Dfo.Server.Abstractions.Events;
using Dfo.Server.Data.Events;
using Dfo.Server.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

if (args.Length != 3 || !int.TryParse(args[2], out var phase) || phase is < 1 or > 3)
{
    Console.Error.WriteLine("Usage: PvfSnorkelingPatch <source.pvf> <new.pvf> <phase 1..3>");
    return 1;
}

var input = Path.GetFullPath(args[0]);
var output = Path.GetFullPath(args[1]);
if (File.Exists(output) || input.Equals(output, StringComparison.OrdinalIgnoreCase))
    throw new IOException("Refuse to overwrite an archive.");

if (!File.Exists(input)) throw new FileNotFoundException("Missing source archive.", input);
var tickets = LoadDefinition(input)
    ?? throw new InvalidDataException("Missing, ambiguous or inconsistent snorkeling tickets and fish rewards.");
Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
using var patch = new Engine(input);
var paths = patch.Archive.ReadList("stackable/stackable.lst").Paths(prefix: "stackable/");
if (!tickets.Phases.TryGetValue(phase, out var selected)
    || !tickets.Phases.TryGetValue(3, out var original))
    throw new InvalidDataException("Missing or ambiguous snorkeling ticket declarations.");
var chanceTicket = selected.ChanceTicket;
var originalTicket = original.ChanceTicket;
var edits = 0;
var sharkMapPath = $"map/{SnorkelingContent.SharkRegularMapPath}";
var alternateSharkMapPath = $"map/{SnorkelingContent.SharkAlternateMapPath}";
const string sharkNpcPath = "npc/chn_summer_shark.npc";
const string shopPath = "itemshop/chn_summer_shark.shp";
const string eventPath = "event/chn_event/chn_snorkeling.evt";
var originalCoral = tickets.Regular.Rewards[0].ItemId;
var coral = OfferCurrency(selected.MainOffer);
if (OfferCurrency(original.MainOffer) != originalCoral)
    throw new InvalidDataException("The base shop and reward list use different currencies.");
var sharkMap = Read(sharkMapPath);
const int npcWidth = 5;
var sharkRow = NpcRows(sharkMap)
    .Single(start => sharkMap[start] == Number(SnorkelingContent.NpcId));
if (sharkMap[sharkRow + 1] is not { Kind: PvfTokenKind.QuotedString } direction
    || direction.Text != "[left]"
    || sharkMap[sharkRow + 2] != Number(SnorkelingContent.SharkX)
    || sharkMap[sharkRow + 3] != Number(SnorkelingContent.SharkY)
    || sharkMap[sharkRow + 4] != Number(0))
    throw new InvalidDataException("The shark placement has changed in the source archive.");
RequireInt(Read(sharkNpcPath), "[open visible event]", SnorkelingContent.EventId);

// Use the original native point and activity gate in either regional Seria room script.
var alternateMap = Read(alternateSharkMapPath);
var alternateRows = NpcRows(alternateMap);
var placement = sharkMap.GetRange(sharkRow, npcWidth);
var alternatePlacement = alternateRows.Where(start => alternateMap[start] == Number(SnorkelingContent.NpcId)).ToArray();
if (alternatePlacement.Length == 0)
{
    alternateMap.InsertRange(Find(alternateMap, "[/NPC]"), placement);
    Save(alternateSharkMapPath, alternateMap);
}
else if (alternatePlacement is not [var row] || !Same(alternateMap.GetRange(row, npcWidth), placement))
    throw new InvalidDataException("The alternate Seria room has a different shark placement.");

int[] common = [tickets.Upgrade, 490002426, 490002427, 490002435, 490002436];
int[] phaseOffers = phase switch
{
    1 => [selected.MainOffer, 490002434],
    2 => [coral, 490002429, selected.MainOffer],
    _ => [coral, 490002431, selected.MainOffer],
};

var shop = Read(shopPath);
RequireInt(shop, "[NPC]", SnorkelingContent.NpcId);
ReplaceList(shop, "[item list]", [common[0], chanceTicket, .. phaseOffers, .. common.Skip(1)]);
Save(shopPath, shop);

var ticketPath = Stackable(chanceTicket);
var ticket = Read(ticketPath);
if (ticket.Any(token => IsTag(token, "[need material]") || IsTag(token, "[daily purchase limit]")
    || IsTag(token, "[reset daily purchase item]")))
    throw new InvalidDataException("The chance ticket already declares a shop price or limit.");
var upgradeTemplate = Read(Stackable(tickets.Upgrade));
var materialTerms = upgradeTemplate.GetRange(Find(upgradeTemplate, "[need material]"), 4);
if (!IsTag(materialTerms[3], "[/need material]"))
    throw new InvalidDataException("Expected one material in the upgrade ticket price template.");
SetInt(materialTerms, 1, coral);
const int defaultTicketPrice = 3;
SetInt(materialTerms, 2, defaultTicketPrice);
var dailyLimit = upgradeTemplate.GetRange(Find(upgradeTemplate, "[daily purchase limit]"), 3);
SetInt(dailyLimit, 2, 1);
var firstExtension = ticket.FindIndex(token => token.Kind == PvfTokenKind.Identifier
    && token.Text.StartsWith("[server ", StringComparison.OrdinalIgnoreCase));
ticket.InsertRange(firstExtension < 0 ? ticket.Count : firstExtension,
    [.. materialTerms, .. dailyLimit, Tag("[reset daily purchase item]")]);
// Shop terms change the script fingerprint. Preserve its role explicitly in the derived archive.
if (!ticket.Any(token => IsTag(token, "[server snorkeling phase]")))
{
    ticket.Add(Tag("[server snorkeling phase]"));
    ticket.Add(Number(phase));
    ticket.Add(Number(selected.MainOffer));
}
Save(ticketPath, ticket);

foreach (var id in common)
{
    var path = Stackable(id);
    var item = Read(path);
    RequireInt(item, "[need material]", originalCoral);
    SetInt(item, Find(item, "[need material]") + 1, coral);
    Save(path, item);
}

var activity = Read(eventPath);
var rewardStart = Find(activity, "[reward list]") + 1;
foreach (var offset in new[] { 0, 10 })
{
    if (activity[rewardStart + offset] != Number(originalCoral))
        throw new InvalidDataException("The base snorkeling reward table has changed.");
    SetInt(activity, rewardStart + offset, coral);
}
Save(eventPath, activity);

var fishBoxes = new[] { tickets.Regular, tickets.Outfitted }
    .SelectMany(group => group.Rewards.Skip(1).Select((reward, index) =>
        (reward.ItemId, Rare: index == group.Rewards.Length - 2)));
foreach (var (id, rare) in fishBoxes.Distinct())
{
    var path = Stackable(id);
    var fish = Read(path);
    // Only replace the reward item in each guaranteed pool. Identical integers in
    // quantities, weights, prices and other fields are independent of the season.
    var end = Find(fish, "[/booster info]");
    var corals = 0;
    var chances = 0;
    for (var i = Find(fish, "[booster info]") + 1; i < end; i += 6)
    {
        if (end - i < 6 || !IsTag(fish[i], "[etc]") || fish[i + 1] != Number(1)
            || fish[i + 2] is not { Kind: PvfTokenKind.Int32, Value: > 0 } prize
            || fish[i + 3] is not { Kind: PvfTokenKind.Int32, Value: > 0 }
            || fish[i + 4] is not { Kind: PvfTokenKind.Int32, Value: > 0 } || !IsTag(fish[i + 5], "[/etc]"))
            throw new InvalidDataException($"Unexpected fish reward pool in {path}.");
        if (prize.Value == originalCoral) { SetInt(fish, i + 2, coral); corals++; }
        if (prize.Value == originalTicket) { SetInt(fish, i + 2, chanceTicket); chances++; }
    }
    if (corals != 1 || chances != (rare ? 1 : 0))
        throw new InvalidDataException($"Unexpected phase rewards in {path}.");
    Save(path, fish);
}

foreach (var id in phaseOffers.Where(id => id != coral))
    RequireInt(Read(Stackable(id)), "[need material]", coral);
if (phase > 1)
    RequireInt(Read(Stackable(coral)), "[need material]", OfferCurrency(tickets.Phases[phase - 1].MainOffer));
if (edits == 0)
    throw new InvalidDataException("Source already matches the requested patch.");

var staged = output + $".{Guid.NewGuid():N}.pvf";
try
{
    patch.Write(staged);
    // Reopen through the server reader, including both groups and every fish's inner prizes,
    // before publishing a file that can be selected as an activity archive.
    if (LoadDefinition(staged) is not { } patched || patched.Upgrade != tickets.Upgrade
        || patched.Regular.Rewards[0].ItemId != coral || patched.Outfitted.Rewards[0].ItemId != coral
        || !patched.Phases.OrderBy(row => row.Key).SequenceEqual(tickets.Phases.OrderBy(row => row.Key)))
        throw new InvalidDataException("The derived archive has inconsistent snorkeling tickets or fish rewards.");
    File.Move(staged, output);
}
finally
{
    File.Delete(staged);
}
using (var generated = File.OpenRead(output))
    Console.WriteLine($"Phase {phase}: {edits} changed scripts, SHA-256 {Convert.ToHexString(SHA256.HashData(generated))}");
return 0;

static SnorkelingDefinition? LoadDefinition(string path)
{
    var services = new ServiceCollection();
    new InfrastructureModule().ConfigureServices(services, new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?> { ["Pvf:ArchivePath"] = path }).Build());
    using var provider = services.BuildServiceProvider();
    return provider.GetRequiredService<ISnorkelingContentSource>().Load();
}

int OfferCurrency(int id)
{
    var offer = Read(Stackable(id));
    var index = Find(offer, "[need material]");
    if (offer[index + 1] is not { Kind: PvfTokenKind.Int32, Value: > 0 } item
        || offer[index + 2] is not { Kind: PvfTokenKind.Int32, Value: > 0 }
        || !IsTag(offer[index + 3], "[/need material]"))
        throw new InvalidDataException("The representative offer must have exactly one material currency.");
    return item.Value;
}

string Stackable(int itemId) => paths[itemId];
static Sym Number(int value) => Sym.Int(value);
static Sym Tag(string name) => new(PvfTokenKind.Identifier, 0, Narrow: Encoding.UTF8.GetBytes(name));

static bool IsTag(Sym token, string name) => token.Kind == PvfTokenKind.Identifier && token.Text == name;

int Find(List<Sym> tokens, string name) =>
    Enumerable.Range(0, tokens.Count).Single(index => IsTag(tokens[index], name));

IEnumerable<int> NpcRows(List<Sym> tokens)
{
    var start = Find(tokens, "[NPC]") + 1;
    var length = Find(tokens, "[/NPC]") - start;
    if (length < 0 || length % npcWidth != 0)
        throw new InvalidDataException("Incomplete NPC placement rows.");
    return Enumerable.Range(0, length / npcWidth).Select(row => start + row * npcWidth);
}

void RequireInt(List<Sym> tokens, string field, int expected)
{
    if (tokens[Find(tokens, field) + 1] != Number(expected))
        throw new InvalidDataException($"Unexpected {field}, expected {expected}.");
}

static void SetInt(List<Sym> tokens, int index, int value) => tokens[index] = Number(value);

void ReplaceList(List<Sym> tokens, string field, IReadOnlyList<int> values)
{
    var begin = Find(tokens, field) + 1;
    var end = Find(tokens, "[/item list]");
    if (end < begin || tokens.GetRange(begin, end - begin).Any(token => token.Kind != PvfTokenKind.Int32))
        throw new InvalidDataException("Unreadable NPC shop item list.");
    tokens.RemoveRange(begin, end - begin);
    tokens.InsertRange(begin, values.Select(Number));
}

List<Sym> Read(string path) => patch.Read(path);

static bool Same(List<Sym> first, List<Sym> second) =>
    first.Count == second.Count && first.Zip(second).All(pair => pair.First.SameAs(pair.Second));

void Save(string path, List<Sym> tokens)
{
    if (Same(Read(path), tokens)) return;
    patch.Replace(path, tokens, $"Configure snorkeling phase {phase}");
    edits++;
}
