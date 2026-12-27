#!/usr/bin/env python3
"""data/remnant-rewards.json(베리시움 유적의 룬형태 조합 보상 목록)을 만든다.

보상 고르기는 화면의 글자를 읽어 이 목록과 맞춘다. 이름은 poe2db의 한국어와 영어 "룬형태 조합" 페이지에서,
거래소 id는 카카오 거래소의 data/static에서, 고유 아이템의 부위는 poe.ninja 시세표에서 가져온다.
가격은 담지 않는다. 새 패치로 보상이나 고유 아이템이 늘면 리그 이름을 주고 다시 돌린다.

    python3 tools/make_remnant_rewards.py "Conquerors of Wraeclast"
"""
import datetime
import html
import json
import pathlib
import re
import sys
import urllib.parse
import urllib.request

OUT = pathlib.Path(__file__).resolve().parent.parent / "data" / "remnant-rewards.json"
PAGE = "https://poe2db.tw/{}/Runeshape_Combinations"
STATIC = "https://poe.kakaogames.com/api/trade2/data/static"
ITEMS = "https://poe.kakaogames.com/api/trade2/data/items"
NINJA = "https://poe.ninja/poe2/api/economy/stash/current/item/overview?league={}&type={}"

# "고유 반지"처럼 부위만 정해진 보상 → poe.ninja의 부위 이름
POOLS = {
    "Unique Ring": ["Ring"],
    "Unique Belt": ["Belt"],
    "Unique Amulet": ["Amulet"],
    "Unique Jewellery": ["Ring", "Belt", "Amulet"],
    "Unique Sword": ["One Hand Sword", "Two Hand Sword"],
    "Unique Wand": ["Wand"],
    "Unique Two Hand Mace": ["Two Hand Mace"],
    "Unique One Hand Mace": ["One Hand Mace"],
    "Unique Talisman": ["Talisman"],
    "Unique Staff": ["Staff"],
    "Unique Spear": ["Spear"],
    "Unique Shield": ["Tower Shield", "Crest Shield", "Targe", "Buckler"],
    "Unique Sceptre": ["Sceptre"],
    "Unique Quiver": ["Quiver"],
    "Unique Quarterstaff": ["Quarterstaff"],
    "Unique Focus": ["Focus"],
    "Unique Crossbow": ["Crossbow"],
    "Unique Bow": ["Bow"],
    "Unique Helmet": ["Helmet"],
    "Unique Gloves": ["Gloves"],
    "Unique Boots": ["Boots"],
    "Unique Body Armour": ["Body Armour"],
}
GROUPS = {"UniqueAccessories": "accessory", "UniqueArmours": "armour", "UniqueWeapons": "weapon"}


def load(url):
    request = urllib.request.Request(url, headers={"User-Agent": "Mozilla/5.0 poe2-price-checker-tools"})
    with urllib.request.urlopen(request, timeout=60) as response:
        return response.read().decode("utf-8")


def page_rewards(language):
    """페이지에 나온 순서대로 (이름, 개수)."""
    found = []
    for box in load(PAGE.format(language)).split('<div class="col"><div class="d-flex border-top rounded">')[1:]:
        match = re.search(r'<div><span>(.*?)</span>\s*<span class="default small">', box, re.S)
        if not match:
            continue
        text = re.sub(r"\s+", " ", html.unescape(re.sub("<[^>]+>", "", match[1]))).strip()
        count = re.search(r" x(\d+)$", text)
        name = text[: count.start()] if count else text
        # poe2db가 덧붙인 스킬 레벨. 게임 화면의 이름은 레벨 없이도 맞춘다.
        name = re.sub(r"\s*\(Level \d+\)$", "", name.strip())
        found.append((name, int(count[1]) if count else 1))
    return found


league = sys.argv[1]
korean, english = page_rewards("kr"), page_rewards("us")
assert len(korean) == len(english), "두 언어의 보상 수가 다르다"
ids = {entry["text"]: entry["id"] for group in json.loads(load(STATIC))["result"] for entry in group["entries"]}
gems = {entry["type"] for group in json.loads(load(ITEMS))["result"] if group["id"] == "gem" for entry in group["entries"]}

uniques = {}
for kind, group in GROUPS.items():
    for line in json.loads(load(NINJA.format(urllib.parse.quote(league), kind)))["lines"]:
        # "[Mace|Two Hand Mace]" → "Two Hand Mace"
        slot = line["category"].strip("[]").split("|")[-1]
        uniques.setdefault(slot, {"group": group, "names": set()})["names"].add(line["name"])

rewards = {}
for (ko, count), (en, _) in zip(korean, english):
    reward = rewards.setdefault(ko, {"ko": ko, "en": en, "counts": set()})
    reward["counts"].add(count)
    if ko in ids:
        reward["kind"], reward["id"] = "exchange", ids[ko]
    elif en in POOLS:
        reward["kind"], reward["slots"] = "unique", POOLS[en]
    elif ko in gems:
        reward["kind"] = "skill"
    elif "unique item" in en.lower():
        # "희귀한 고유 아이템"은 부위를 몰라 값을 매길 수 없지만, 비쌀 수 있다고 알려야 한다.
        reward["kind"], reward["slots"] = "unique", []
    else:
        reward["kind"] = "other"

used = sorted({slot for slots in POOLS.values() for slot in slots})
data = {
    "checkedOn": datetime.date.today().isoformat(),
    "rewards": [{**reward, "counts": sorted(reward["counts"])} for reward in rewards.values()],
    "uniques": {slot: {"group": uniques[slot]["group"], "names": sorted(uniques[slot]["names"])} for slot in used},
}

# 보상마다 한 줄씩 써서 바뀐 곳을 보기 쉽게 한다.
lines = ",\n".join("  " + json.dumps(reward, ensure_ascii=False) for reward in data["rewards"])
slots = ",\n".join(f"  {json.dumps(slot)}: {json.dumps(value, ensure_ascii=False)}" for slot, value in data["uniques"].items())
OUT.write_text(f'{{\n"checkedOn": "{data["checkedOn"]}",\n"rewards": [\n{lines}\n],\n"uniques": {{\n{slots}\n}}\n}}\n', encoding="utf-8")
kinds = [reward["kind"] for reward in data["rewards"]]
print(f"{len(kinds)}개를 {OUT}에 저장:", {kind: kinds.count(kind) for kind in sorted(set(kinds))})
