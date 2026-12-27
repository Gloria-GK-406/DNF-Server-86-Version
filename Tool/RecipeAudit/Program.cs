using System.Globalization;
using System.Security.Cryptography;
using Dfo.Server.Infrastructure.Content;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
Dependencies.Test();
if (args is ["--self-test"])
{
    Console.WriteLine("Dependency checks passed.");
    return;
}
if (args is ["--inspect" or "--fields" or "--event", ..])
{
    await InspectRecipes.RunAsync(args);
    return;
}
if (args.Length != 1 || Environment.GetEnvironmentVariable("PVF_ARCHIVE_PATH") is not { Length: > 0 } path)
    throw new ArgumentException("Set PVF_ARCHIVE_PATH and pass a new output directory.");
var output = Path.GetFullPath(args[0]);
if (Directory.Exists(output) && Directory.EnumerateFileSystemEntries(output).Any())
    throw new IOException("Output directory must be empty.");
using var input = File.OpenRead(path);
var hash = Convert.ToHexString(SHA256.HashData(input));
Console.WriteLine(hash);
var options = new PvfContentOptions { ArchivePath = path };
using var provider = new PvfArchiveProvider(options);
var placement = new PvfItemPlacementDefinitionSource(provider);
var cera = new PvfCeraShopDefinitionSource(provider);
var packages = new PvfPackageOpeningDefinitionSource(provider, cera, placement);
var stackables = provider.Archive.ReadList("stackable/stackable.lst").EntriesById();
var scan = new Sources(provider, placement, packages, cera);
var sources = await scan.ReadAsync(stackables.Keys);
Console.WriteLine(string.Join(", ", scan.Scanned));
var drawings = await new Drawings(provider, options, placement, packages).ReadAsync(stackables, sources);
var graph = new Dependencies(sources);
new Report(drawings, graph).Write(output, hash, scan.Scanned, provider.Archive);
