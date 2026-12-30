using Dfo.Server.Abstractions.Content;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.Content;

namespace Dfo.Server.Application.Characters;

/// <summary>The cera shop's skill build expansion ticket, which unlocks a character's second skill build.</summary>
internal static class SkillBuildExpansionRule
{
    internal static readonly SkillBuildId Unlocks = new(1);

    internal static bool Sells(CeraShopProductDefinition product) => product is
    {
        ItemId: A21CeraShopServices.SkillBuildTicket, Category: "[premium]", IsService: true, Count: 1, NotStackableBuy: true, Price.Period: 0,
    };
}
