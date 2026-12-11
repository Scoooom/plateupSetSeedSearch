using PlateUpSeedTools.Engine.Random;

namespace PlateUpSeedTools.Engine.Layouts.Decorators;

/// <summary>
/// Port of Kitchen.LayoutDecorator.AttemptDecoration. Models only Bakery's setting decorators (profile.Decorators); every other
/// per-setting custom decorators loop (RestaurantSetting.Decorators, e.g. BanquetDecorator's Christmas exterior props) -
/// that data lives in an Odin/BinaryFormatter-serialized blob not yet decoded (see technical_findings
/// memory), and skipping it only drops cosmetic extras, not room/appliance placement.
/// </summary>
public static class LayoutDecorator
{
    public static List<AppliancePlacement> AttemptDecoration(LayoutBlueprint blueprint, LayoutProfileInfo profile, UnityRandom rng)
    {
        var decorations = new List<AppliancePlacement>();

        foreach (var room in blueprint.Rooms())
        {
            if (room.Type == RoomType.Dining)
            {
                var attempts = 5;
                var success = false;
                while (attempts > 0 && !success)
                {
                    attempts--;
                    success = DiningDecorator.Decorate(room, blueprint, profile, rng, decorations);
                }

                if (!success)
                {
                    throw new LayoutFailureException("Failed to decorate dining room");
                }
            }

            if (room.Type == RoomType.Kitchen)
            {
                KitchenDecorator.Decorate(room, blueprint, profile, rng, decorations);
            }
        }

        // RestaurantSetting.Decorators, in order. Modeled: Bakery's and North Pole's lists (see SettingDecoratorInfo).
        if (profile.Decorators is { } settingDecorators)
        {
            try
            {
                // AppliancePlacerDecorator: fixed appliances, no RNG.
                foreach (var placed in settingDecorators.PlacedAppliances)
                {
                    decorations.Add(new AppliancePlacement(new LayoutPosition(placed.X, placed.Y), placed.ApplianceId, 0));
                }

                if (settingDecorators.CountrysideScatterProbabilities.Count > 0)
                {
                    CountrysideDecorator.Decorate(blueprint, settingDecorators, rng, decorations);
                }

                if (settingDecorators.BakeryIngredientIds.Count > 0)
                {
                    BakeryDecorator.Decorate(blueprint, profile, settingDecorators, rng, decorations);
                }

                if (settingDecorators.Conveyor is { } conveyor)
                {
                    ConveyorDecorator.Decorate(blueprint, conveyor, rng, decorations);
                }
            }
            catch (Exception e) when (e is not LayoutFailureException)
            {
                // The original wraps ANY exception from a setting decorator into a LayoutFailureException.
                throw new LayoutFailureException($"Failed to apply decorator: {e}");
            }
        }

        // CountrysideDecorator's Ground prop only marks tile (0,0) as used for the decorator after it; it is not a real placement.
        decorations.RemoveAll(d => d.ApplianceId == CountrysideDecorator.GroundMarkerId);
        return decorations;
    }
}
