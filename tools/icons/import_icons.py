#!/usr/bin/env python3
"""Builds data/settings/appliance-catalog.json and imports the appliance icons.

Inputs (all outside the repo, never committed):
  --zip        a "Top-Down Appliances <version>.zip" icon dump: files named "<Name>_<applianceId>.png"
  --assets     AssetRipper's ExportedProject/Assets/MonoBehaviour dir (only used to read each appliance's WeakVariant)
Inputs inside the repo: data/settings/shop/appliances.json (every appliance, id + name).

Outputs:
  data/settings/appliance-catalog.json   id -> name, iconFile, weakVariantId, role, drawn
  src/PlateUpSeedTools.Web/wwwroot/images/appliances/<id>.png   (cropped to the sprite, max 128px)

Run: python3 -I tools/icons/import_icons.py --zip "/opt/Top-Dpwn Appliances 1.6.1.zip" --assets <.../MonoBehaviour>
Icons are named by appliance ID (not name) so renames/mods can never break a lookup.
"""
import argparse, io, json, os, re, sys, zipfile
from PIL import Image

ROLES = {
    1270423542: ("ingredientSlot", "Ingredient Slot"),
    -697441390: ("grabber", None),
    -667884240: ("belt", None),
    369884364: ("shedInput", "Shed Input Placeholder"),
    -699013948: ("shedOutput", None),
    # The real sheds ChristmasPlaceSheds turns the placeholders into. Their localised name is a copy of "Safety Hob" (game data quirk);
    # the asset names are the truth: "Shed - Magic Everything" (input) and "Shed - Teleport Target" (output, the CConveyTeleport target).
    -349733673: ("shedInput", "Shed (input)"),
    1836107598: ("shedOutput", "Shed (output)"),
}
MAX_PX = 128


def weak_variants(assets_dir):
    g2f = {}
    for f in os.listdir(assets_dir):
        if f.endswith(".asset.meta"):
            m = re.search(r"guid: ([0-9a-f]{32})", open(os.path.join(assets_dir, f), errors="ignore").read())
            if m:
                g2f[m.group(1)] = f[:-5]

    def id_of(fn):
        m = re.search(r"^  ID: (-?\d+)", open(os.path.join(assets_dir, fn), errors="ignore").read(), re.M)
        return int(m.group(1)) if m else None

    out = {}
    for fn in os.listdir(assets_dir):
        if not fn.endswith(".asset"):
            continue
        m = re.search(r"^  WeakVariant: \{fileID: \d+, guid: ([0-9a-f]{32})", open(os.path.join(assets_dir, fn), errors="ignore").read(), re.M)
        if m and m.group(1) in g2f:
            a, b = id_of(fn), id_of(g2f[m.group(1)])
            if a is not None and b is not None:
                out[a] = b
    return out


def is_blank(im):
    """A sprite that is a (nearly) white opaque square - the top-down hut renders are like this."""
    raw = im.convert("RGBA").resize((32, 32)).tobytes()
    px = [raw[i:i + 4] for i in range(0, len(raw), 4)]
    white = sum(1 for r, g, b, a in px if a > 200 and r > 235 and g > 235 and b > 235)
    return white > 0.9 * len(px)


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--zip", required=True)
    ap.add_argument("--assets", required=True)
    ap.add_argument("--repo", default=os.path.join(os.path.dirname(__file__), "..", ".."))
    a = ap.parse_args()
    repo = os.path.abspath(a.repo)
    shop = json.load(open(os.path.join(repo, "data/settings/shop/appliances.json")))
    names = {x["id"]: x["name"] for x in shop}
    order = [x["id"] for x in shop]
    weak = weak_variants(a.assets)

    z = zipfile.ZipFile(a.zip)
    sprites = {}
    for n in z.namelist():
        m = re.match(r"(.*)_(-?\d+)\.png$", os.path.basename(n))
        if m:
            sprites[int(m.group(2))] = (m.group(1), n)
    for i, (nm, _) in sprites.items():
        if i not in names:
            names[i] = nm
            order.append(i)

    icon_dir = os.path.join(repo, "src/PlateUpSeedTools.Web/wwwroot/images/appliances")
    os.makedirs(icon_dir, exist_ok=True)
    for f in os.listdir(icon_dir):
        if f.endswith(".png"):
            os.remove(os.path.join(icon_dir, f))

    catalog, missing, blank, invisible = {}, [], [], []
    for i in order:
        role, role_name = ROLES.get(i, ("normal", None))
        entry = {"name": role_name or names[i], "role": role, "iconFile": None, "drawn": role in ("shedInput", "shedOutput")}
        if i in weak:
            entry["weakVariantId"] = weak[i]
        if i in sprites:
            im = Image.open(io.BytesIO(z.read(sprites[i][1]))).convert("RGBA")
            bbox = im.getchannel("A").getbbox()
            if bbox is None or max(bbox[2] - bbox[0], bbox[3] - bbox[1]) < 16:
                invisible.append(names[i])
                entry["invisible"] = True
            elif is_blank(im):
                blank.append(names[i])
                entry["drawn"] = True
            else:
                im = im.crop(im.getchannel("A").getbbox())
                im.thumbnail((MAX_PX, MAX_PX), Image.LANCZOS)
                im.save(os.path.join(icon_dir, f"{i}.png"), optimize=True)
                entry["iconFile"] = f"{i}.png"
        else:
            missing.append(names[i])
        catalog[str(i)] = entry

    json.dump(catalog, open(os.path.join(repo, "data/settings/appliance-catalog.json"), "w"), indent=1)
    print(f"catalog: {len(catalog)} appliances, {sum(1 for c in catalog.values() if c['iconFile'])} icons, {len(weak)} weak variants")
    print("no icon in dump:", missing)
    print(f"invisible logic appliances (no icon, never drawn): {len(invisible)}")
    print("blank top-down render (drawn by us):", blank)


if __name__ == "__main__":
    sys.exit(main())
