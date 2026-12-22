#!/usr/bin/env python3
"""Converts a GroundTruthLogger "Run weekly speedrun dump" (Sweeps/SpeedrunWeekly_*.txt) into
  data/settings/seeded-runs.json  (adds "speedrunDishIds": the IsSpeedrunDish dishes in GameData order; everything else is kept)
  tests/.../Fixtures/Speedrun_1_6.json  (every SPEEDRUN_WEEK row: the game's seed + setting + dish per leaderboard week, the oracle for SpeedrunTests)
Usage: import_speedrun.py <SpeedrunWeekly_*.txt> <data/settings/seeded-runs.json> <fixture .json>
"""
import json, re, sys

def main(src, data_path, fixture_dst):
    dishes, weeks, now = [], [], None
    for line in open(src, encoding="utf-8"):
        line = line.rstrip("\n")
        if line.startswith("SPEEDRUN_DISHES "):
            dishes = [int(t.split(":")[0]) for t in line.split(" ")[1:]]
        elif line.startswith("SPEEDRUN_NOW "):
            now = dict(re.findall(r"(\w+)=(\S+)", line))
        elif line.startswith("SPEEDRUN_WEEK "):
            m = re.match(r'SPEEDRUN_WEEK week=(\d+) seed="(.*?)" seedHash=(-?\d+) layoutId=(-?\d+) settingId=(-?\d+) setting="(.*?)" dishId=(-?\d+)', line)
            weeks.append({"week": int(m[1]), "seed": m[2], "settingId": int(m[5]), "dishId": int(m[7])})
    if not dishes or not weeks:
        sys.exit("not a SpeedrunWeekly file")
    data = json.load(open(data_path))
    data["speedrunDishIds"] = dishes
    json.dump(data, open(data_path, "w"), indent=2); open(data_path, "a").write("\n")
    json.dump({"now": now, "weeks": weeks}, open(fixture_dst, "w")); open(fixture_dst, "a").write("\n")
    print(f"wrote {len(dishes)} speedrun dishes, {len(weeks)} week rows")

if __name__ == "__main__":
    if len(sys.argv) != 4:
        sys.exit(__doc__)
    main(*sys.argv[1:])
