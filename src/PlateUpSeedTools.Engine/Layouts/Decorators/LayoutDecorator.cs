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

        // RestaurantSetting.Decorators, in order. Only Bakery's pair is modeled (see SettingDecoratorInfo).
        if (profile.Decorators is { } settingDecorators)
        {
            try
            {
                CountrysideDecorator.Decorate(blueprint, settingDecorators, rng, decorations);
                BakeryDecorator.Decorate(blueprint, profile, settingDecorators, rng, decorations);
            }
            catch (Exception e) when (e is not LayoutFailureException)
            {
                // The original wraps ANY exception from a setting decorator into a LayoutFailureException.
                throw new LayoutFailureException($"Failed to apply decorator: {e}");
            }
        }

        return decorations;
    }
}
