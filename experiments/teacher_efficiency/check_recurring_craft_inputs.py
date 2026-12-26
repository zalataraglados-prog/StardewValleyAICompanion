"""Check the shipped projection against private raw Data/CraftingRecipes and Data/Objects exports."""
import argparse
import json
from collections import defaultdict
from pathlib import Path
import re

SOURCE = Path(__file__).resolve().parents[2] / 'src/StardewAI.Core/Infrastructure/RecurringCraftInputs.cs'


def project(recipes, objects):
    outputs = defaultdict(set)
    for raw in recipes.values():
        parts = raw.split('/')
        ingredients, products = parts[0].split(), parts[2].split()
        if len(ingredients) % 2 or not products:
            raise ValueError('incomplete recipe')
        if parts[3] != 'false' or len(products) > 2:
            continue
        output = products[0]
        if objects.get(output, {}).get('Category') not in (-19, -21, -22, -74):
            continue
        for item in ingredients[::2]:
            if not item.startswith('-'):
                outputs[item, objects[item]['Category']].add(output)
    return outputs


def verify(expected, source):
    actual = {}
    for item, category, row in re.findall(r'\[\("\(O\)([^"]+)", (-?\d+)\)\] = (\[.+?\]),', source):
        key = item, int(category)
        ids = json.loads(row)
        if key in actual or len(ids) != len(set(ids)):
            raise ValueError('duplicate input or output')
        actual[key] = set(ids)
    if not expected or expected != actual:
        different = sum(expected.get(k) != actual.get(k) for k in set(expected) | set(actual))
        raise ValueError(f'empty or mismatched projection, differing inputs: {different}')
    return dict(inputs=len(actual), relations=sum(map(len, actual.values())),
                multi_use=sum(len(s) > 1 for s in actual.values()))


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('crafting_recipes', type=Path)
    parser.add_argument('objects', type=Path)
    args = parser.parse_args()
    table = project(json.loads(args.crafting_recipes.read_bytes()), json.loads(args.objects.read_bytes()))
    print(json.dumps(verify(table, SOURCE.read_text(encoding='utf8'))))
