#!/usr/bin/env python3
"""Import a GTL "Run starting-kitchen sweep" file (Sweeps/KitchenSweep_*.txt, v1.14.42+).

Writes two things:
  data/settings/starting-kitchen.json
      The starting-dish "recipes": what the game's HandleNewDish + HandleNewIngredients do to the layout's ingredient slots for
      a dish (+ sub-option card) at heat 0 (normal starters) or heat >=1 (weak starters), for a kitchen with N slots.
      The sweep proved a recipe depends ONLY on (dish, sub, weak, slot count) - identical across every setting with the same slot
      count and every seed - so one table covers everything. Each entry lists, in the game's order:
        creates   appliances placed on an original slot (slot = index in the layout's slot placement order; "destroyed" = the dish
                  blocks that provider, DestroyBlockedProviders removes it again)
        applianceParcels  appliance parcels that overflow to the post tiles (the first is always the Booking Desk envelope)
        ingredientParcels ingredient parcels that overflow (item id + the provider it stands for)
  tests/PlateUpSeedTools.Engine.Tests/Fixtures/StartingKitchen_1_6.json.gz
      Per run ground truth for StartingKitchenGroundTruthTests (positions, post tiles, weak-variant placements).

Usage: import_kitchen_sweep.py <KitchenSweep.txt> [<repo root>]
Check the file's "# env" header first (game version, mods) - see CLAUDE.md "Session 27".
"""
import collections
import gzip
import json
import os
import re
import sys

SLOT_ID = 1270423542
# Appliances the heat swap touches (normal id -> weak id); only these PLACED lines go into the fixture.
WEAK = {
    -1248669347: 1521405905, 1154757341: -703157650, -1068749602: 179021494,
    380220741: -951016989, 209074140: -995798081, -266993023: 307023830,
}
WEAK_IDS = set(WEAK) | set(WEAK.values())

pos_re = re.compile(r'x=(\S+) y=\S+ z=(\S+)')


def p(l):
    m = pos_re.search(l)
    return float(m.group(1)), float(m.group(2))


def main():
    src = sys.argv[1]
    root = sys.argv[2] if len(sys.argv) > 2 else '.'
    runs = []
    cur = None
    header = []
    for l in open(src, encoding='utf-8'):
        l = l.rstrip('\n')
        if l.startswith('#'):
            header.append(l)
            continue
        w = l.split(' ', 1)[0]
        if w == 'KITCHEN_SWEEP_BEGIN':
            m = dict(re.findall(r'(\w+)=("[^"]*"|\S+)', l))
            cur = {
                'setting': m['setting'].strip('"'), 'seed': m['seed'].strip('"'), 'dishId': int(m['dishId']),
                'sub': int(m['sub']), 'heat': int(m['heat']), 'weak': m['weak'] == 'True',
                'slots': [], 'weakPlaced': [], 'creates': [], 'destroyed': [], 'applianceParcels': [],
                'ingredientParcels': [], 'envelope': None, 'frontDoor': None, 'postTiles': [], 'blocked': [],
            }
            runs.append(cur)
        elif cur is None:
            continue
        elif w == 'KITCHEN_PLACED':
            i = int(re.search(r'id=(-?\d+)', l).group(1))
            x, z = p(l)
            if i == SLOT_ID:
                cur['slots'].append([x, z])
            elif i in WEAK_IDS:
                cur['weakPlaced'].append([i, x, z, int(re.search(r'rot=(-?\d+)', l).group(1))])
        elif w == 'KITCHEN_CREATE':
            x, z = p(l)
            cur['creates'].append([int(re.search(r'id=(-?\d+)', l).group(1)), x, z])
        elif w == 'KITCHEN_DESTROYED_BLOCKED':
            x, z = p(l)
            cur['destroyed'].append([int(re.search(r'id=(-?\d+)', l).group(1)), x, z])
        elif w == 'KITCHEN_APPLIANCE_PARCEL':
            x, z = p(l)
            cur['applianceParcels'].append([int(re.search(r'id=(-?\d+)', l).group(1)), x, z])
        elif w == 'KITCHEN_INGREDIENT_PARCEL':
            x, z = p(l)
            m = re.search(r'item=(-?\d+) provider=(-?\d+)', l)
            cur['ingredientParcels'].append([int(m.group(1)), int(m.group(2)), x, z])
        elif w == 'KITCHEN_STARTING_ENVELOPE':
            cur['envelope'] = list(p(l))
        elif w == 'KITCHEN_FRONT_DOOR':
            cur['frontDoor'] = list(p(l))
        elif w == 'KITCHEN_BLOCKED_ITEMS':
            cur['blocked'] = [int(v) for v in l.split(' ', 1)[1].split(',') if v.strip()]
        elif w == 'KITCHEN_POST_TILES':
            cur['postTiles'] = [[int(a), int(b), int(c)] for a, b, c in re.findall(r'\((-?\d+),(-?\d+)\) occ=(\d+)', l)]

    # ---- recipes -------------------------------------------------------------------------------------------------------
    recipes = {}
    for r in runs:
        key = (r['dishId'], r['sub'], r['weak'], len(r['slots']))
        slot_index = {(s[0], s[1]): i for i, s in enumerate(r['slots'])}
        destroyed_pos = {(d[1], d[2]): d[0] for d in r['destroyed']}
        creates = []
        for cid, x, z in r['creates']:
            creates.append({'id': cid, 'slot': slot_index[(x, z)]})
        for d in r['destroyed']:
            # the destroyed provider was created first (it is not in KITCHEN_CREATE), record it on its slot
            creates.append({'id': d[0], 'slot': slot_index[(d[1], d[2])], 'destroyed': True})
        creates.sort(key=lambda c: c['slot'])
        rec = {
            'dishId': r['dishId'], 'sub': r['sub'], 'weak': r['weak'], 'slots': len(r['slots']),
            'creates': creates,
            'applianceParcels': [a[0] for a in r['applianceParcels']],
            'ingredientParcels': [{'item': i[0], 'provider': i[1]} for i in r['ingredientParcels']],
            'blockedItems': r['blocked'],
        }
        if key in recipes and recipes[key] != rec:
            sys.exit(f'recipe for {key} differs between runs ({r["setting"]}/{r["seed"]}): the sweep is not consistent')
        recipes[key] = rec
    out = {'source': os.path.basename(src), 'recipes': [recipes[k] for k in sorted(recipes)]}
    path = os.path.join(root, 'data/settings/starting-kitchen.json')
    json.dump(out, open(path, 'w'), separators=(',', ':'))
    print(f'{len(recipes)} recipes -> {path} ({os.path.getsize(path)} bytes)')

    # ---- fixture -------------------------------------------------------------------------------------------------------
    fx = os.path.join(root, 'tests/PlateUpSeedTools.Engine.Tests/Fixtures/StartingKitchen_1_6.json.gz')
    payload = {'header': header[:3], 'runs': runs}
    with gzip.open(fx, 'wt', encoding='utf-8', compresslevel=9) as f:
        json.dump(payload, f, separators=(',', ':'))
    print(f'{len(runs)} runs -> {fx} ({os.path.getsize(fx)} bytes)')
    print(collections.Counter((r['setting']) for r in runs))


if __name__ == '__main__':
    main()
