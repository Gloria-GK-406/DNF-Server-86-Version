using Dfo.Pvf.Tests.Support;
using Dfo.Server.Infrastructure.Content;

namespace Dfo.Server.Infrastructure.Tests.Content;

internal sealed class EquipmentContentArchive : IDisposable
{
    private readonly string path = Path.Combine(Path.GetTempPath(),
        $"dfo-equipment-{Guid.NewGuid():N}.pvf");

    public PvfArchiveProvider Provider { get; }

    public EquipmentContentArchive(PvfArchiveBuilder builder)
    {
        File.WriteAllBytes(path, builder.Build());
        Provider = new(new PvfContentOptions { ArchivePath = path });
    }

    public void Dispose()
    {
        Provider.Dispose();
        File.Delete(path);
    }
}
