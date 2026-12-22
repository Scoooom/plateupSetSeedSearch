using PlateUpSeedTools.Engine.Data;
using PlateUpSeedTools.Engine.Layouts;
using PlateUpSeedTools.Engine.Seeding;
using Xunit;

namespace PlateUpSeedTools.Engine.Tests;

/// <summary>
/// data/settings/appliance-catalog.json (tools/icons/import_icons.py) and what North Pole's conveyor decorator puts in a layout.
/// SBGD is the layout from the in-game screenshot that exposed the site hiding grabbers and output huts.
/// </summary>
public class ApplianceCatalogTests
{
    private static GameDataRepository CreateRepository() =>
        new(Path.Combine(AppContext.BaseDirectory, "data", "settings"));

    [Fact]
    public void CatalogKnowsTheLayoutRoles()
    {
        var repo = CreateRepository();

        Assert.Equal(ApplianceRoles.IngredientSlot, repo.GetApplianceCatalogEntry(1270423542)!.Role);
        Assert.Equal(ApplianceRoles.Grabber, repo.GetApplianceCatalogEntry(-697441390)!.Role);
        Assert.Equal(ApplianceRoles.Belt, repo.GetApplianceCatalogEntry(-667884240)!.Role);
        Assert.Equal(ApplianceRoles.ShedInput, repo.GetApplianceCatalogEntry(369884364)!.Role);
        Assert.Equal(ApplianceRoles.ShedOutput, repo.GetApplianceCatalogEntry(-699013948)!.Role);
        Assert.Equal(ApplianceRoles.Normal, repo.GetApplianceCatalogEntry(-1248669347)!.Role);
    }

    [Fact]
    public void WeakStartingVariantsAreInTheCatalog()
    {
        var repo = CreateRepository();

        Assert.Equal(1521405905, repo.GetApplianceCatalogEntry(-1248669347)!.WeakVariantId); // Counter
        Assert.Equal(307023830, repo.GetApplianceCatalogEntry(-266993023)!.WeakVariantId);   // Starter Sink
        Assert.Equal(-995798081, repo.GetApplianceCatalogEntry(209074140)!.WeakVariantId);   // Dining Table
        Assert.Null(repo.GetApplianceCatalogEntry(481495292)!.WeakVariantId);                // Starter Bin has none
    }

    [Fact]
    public void EveryAppliancePlacedInANorthPoleLayoutHasACatalogEntryAndAnIconOrIsDrawn()
    {
        var repo = CreateRepository();
        var seed = new Seed("sbgd");
        var (profile, graph) = repo.ResolveLayout("santa-workshop", seed);
        var layout = CreateLayoutHelper.ConstructLayout(graph, profile, LayoutSeed.ConstructionSeed(seed));

        foreach (var placement in layout.Decorations)
        {
            var entry = repo.GetApplianceCatalogEntry(placement.ApplianceId);
            Assert.NotNull(entry);
            Assert.True(entry!.IconFile is not null || entry.Drawn || entry.Invisible || entry.Role == ApplianceRoles.IngredientSlot,
                $"{entry.Name} ({placement.ApplianceId}) has no icon and is not drawn");
        }
    }

    [Fact]
    public void SbgdNorthPoleHasGrabbersAndThreePairsOfSheds()
    {
        var repo = CreateRepository();
        var seed = new Seed("sbgd");
        var (profile, graph) = repo.ResolveLayout("santa-workshop", seed);
        var layout = CreateLayoutHelper.ConstructLayout(graph, profile, LayoutSeed.ConstructionSeed(seed));

        int Count(string role) => layout.Decorations.Count(d => repo.GetApplianceCatalogEntry(d.ApplianceId)?.Role == role);

        Assert.Equal(3, Count(ApplianceRoles.ShedInput));
        Assert.Equal(3, Count(ApplianceRoles.ShedOutput));
        Assert.Equal(7, Count(ApplianceRoles.Grabber));
        Assert.Equal(13, Count(ApplianceRoles.Belt));
    }
}
