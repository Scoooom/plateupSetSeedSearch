#!/usr/bin/env python3
"""Converts a GroundTruthLogger "Run seeded-run dump" (Sweeps/SeededRuns_*.txt) into
  data/settings/seeded-runs.json   (RestaurantSetting list in GameData order + FixedRunSetting pool)
  tests/.../Fixtures/SeededRuns_1_6.json   (every SEEDED_WEEK row: the game's weekly seed + setting per season/week, the oracle for SeededRunTests)
Usage: import_seeded_runs.py <SeededRuns_*.txt> <data/settings/seeded-runs.json> <fixture .json>
"""
import json, re, sys

def main(src, data_dst, fixture_dst):
    settings, pool, weeks, now = [], [], [], None
    for line in open(src, encoding="utf-8"):
        line = line.rstrip("\n")
        if line.startswith("SEEDED_SETTINGS "):
            for tok in line.split(" ")[1:]:
                i, season, force, name = tok.split(":", 3)
                settings.append({"id": int(i), "fixedRunSeason": int(season), "forceLayoutId": int(force), "name": name.replace("_", " ")})
        elif line.startswith("SEEDED_FIXED_RUN_SETTINGS "):
            pool = [int(x) for x in line.split(" ")[1].split(",")]
        elif line.startswith("SEEDED_NOW "):
            now = dict(re.findall(r"(\w+)=(\S+)", line))
        elif line.startswith("SEEDED_WEEK "):
            m = re.match(r'SEEDED_WEEK season=(\d+) week=(\d+) source=(\d+) seed="(.*?)" seedHash=(-?\d+) layoutId=(-?\d+) seasonalOverride=(\w+) settingId=(-?\d+) setting="(.*?)"', line)
            weeks.append({"season": int(m[1]), "week": int(m[2]), "source": int(m[3]), "seed": m[4], "seasonalOverride": m[7] == "True", "settingId": int(m[8])})
    if not settings or not weeks:
        sys.exit("not a SeededRuns file")
    json.dump({"settings": settings, "fixedRunSettings": pool}, open(data_dst, "w"), indent=2); open(data_dst, "a").write("\n")
    json.dump({"weeks": weeks}, open(fixture_dst, "w")); open(fixture_dst, "a").write("\n")
    print(f"wrote {len(settings)} settings, {len(weeks)} week rows")

if __name__ == "__main__":
    if len(sys.argv) != 4:
        sys.exit(__doc__)
    main(*sys.argv[1:])
