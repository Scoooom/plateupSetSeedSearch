#!/usr/bin/env python3
"""Converts a GroundTruthLogger "Run dish dump" file (Sweeps/DishDump_*.txt) into data/settings/shop/dishes.json.

Why a dump and not the extractor: Dish.MinimumIngredients / RequiredProcesses / BeneficialIngredients and Item.DedicatedProvider
live in Odin-serialized blobs that DataExtractor cannot read from the AssetRipper YAML. GTL reads them from GameData.Main
restaurant-free (see GroundTruthLogger/README.md, v1.14.19+). Re-run this after each game update with a fresh dump.

Usage: import_dish_dump.py <DishDump_*.txt> <output dishes.json>
"""
import json
import re
import sys


def ids(s):
    return [int(x) for x in s.split(",") if x != ""]


def pairs(s):
    out = []
    for x in s.split(","):
        if x:
            a, b = x.split(":")
            out.append((int(a), int(b)))
    return out


def fields(line):
    d = {}
    for m in re.finditer(r'(\w+)=(".*?"|\[.*?\]|\S+)', line):
        v = m.group(2)
        d[m.group(1)] = v[1:-1] if v[0] in '"[' else v
    return d


def main(src, dst):
    clean = None
    dishes, themes, processes, effects = [], [], [], []
    for line in open(src, encoding="utf-8"):
        line = line.rstrip("\n")
        if line.startswith("# DISH_DUMP constants"):
            clean = int(re.search(r"cleanProcess=(-?\d+)", line).group(1))
        elif line.startswith("DISH "):
            f = fields(line)
            dishes.append({
                "id": int(f["id"]), "name": f["name"], "type": int(f["type"]),
                "requiresCleaning": f["requiresCleaning"] == "True",
                "isMainThatDoesNotNeedPlates": f["isMainThatDoesNotNeedPlates"] == "True",
                "minimumIngredientIds": ids(f["minimumIngredients"]),
                "beneficialIngredientIds": ids(f["beneficialIngredients"]),
                "requiredProcesses": [{"id": a, "pseudoFor": b} for a, b in pairs(f["requiredProcesses"])],
                "menu": [{"itemId": a, "phase": b} for a, b in pairs(f["menu"])],
                "dedicatedProviderIds": ids(f["dedicatedProviders"]),
                "processAppliances": [{"applianceId": a, "count": b} for a, b in pairs(f["processAppliances"])],
                "alsoAddRecipeIds": ids(f["alsoAddRecipes"]),
            })
        elif line.startswith("THEME_SOURCE "):
            f = fields(line)
            themes.append({"kind": f["kind"], "id": int(f["id"]), "name": f["name"], "addsTheme": int(f["addsTheme"])})
        elif line.startswith("SHOP_EFFECT "):
            f = fields(line)
            effects.append({
                "kind": f["kind"], "id": int(f["id"]), "name": f["name"], "addStaple": int(f["addStaple"]),
                "blueprintDeskAddition": int(f["blueprintDeskAddition"]), "extraShopBlueprints": int(f["extraShopBlueprints"]),
                "shopCostDecrease": float(f["shopCostDecrease"]), "randomiseShopPrices": f["randomiseShopPrices"] == "True",
                "extraStartingBlueprints": int(f["extraStartingBlueprints"]),
                "blueprintRebuyableChance": float(f["blueprintRebuyableChance"]),
                "blueprintRefreshChance": float(f["blueprintRefreshChance"]), "upgradedShopChance": float(f["upgradedShopChance"]),
            })
        elif line.startswith("PROCESS "):
            f = fields(line)
            processes.append({"id": int(f["id"]), "name": f["name"], "pseudoFor": int(f["pseudoFor"]),
                              "basicEnablingApplianceId": int(f["basicEnablingAppliance"]), "enablingCount": int(f["enablingCount"])})
    if clean is None or not dishes:
        sys.exit("not a DishDump file")
    with open(dst, "w", encoding="utf-8") as out:
        json.dump({"cleanProcessId": clean, "dishes": dishes, "themeSources": themes, "processes": processes, "shopEffects": effects}, out, indent=2)
        out.write("\n")
    print(f"wrote {len(dishes)} dishes, {len(themes)} theme sources, {len(effects)} shop effects, {len(processes)} processes -> {dst}")


if __name__ == "__main__":
    if len(sys.argv) != 3:
        sys.exit(__doc__)
    main(sys.argv[1], sys.argv[2])
