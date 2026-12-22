Appliance icons in this folder are the top-down appliance renders from the project owner's own
PlateUp! 1.6.1 asset dump ("Top-Down Appliances" zip: one 1024px PNG per appliance, named
`<Name>_<applianceId>.png`). They are cropped to the sprite and downscaled to at most 128px by
`tools/icons/import_icons.py`, which also writes `data/settings/appliance-catalog.json`.

Files are named by appliance ID (`<id>.png`), never by display name, so a renamed appliance (or a
mod that renames them) can't break a lookup. Re-run the script after a game update with the new zip.

This replaces the five icons that used to live here (sourced from the PlateUp! Planner community
project, which has no license file).
