#!/usr/bin/env python3
"""data/unique-names.json(고유 아이템 한글 이름 → 영어 이름)을 만든다.

카카오 거래소에는 한글 이름만 있고 poe.ninja 시세표에는 영어 이름만 있어서, 둘을 이을 때 쓴다.
이름은 게임 자료를 뽑아 둔 RePoE(https://repoe-fork.github.io/poe2/)에서 받는다. 새 패치로 고유 아이템이 늘면 다시 돌린다.
"""
import json
import pathlib
import urllib.request

SOURCE = "https://repoe-fork.github.io/poe2/"
OUT = pathlib.Path(__file__).resolve().parent.parent / "data" / "unique-names.json"

# RePoE에 없는 서판, 유물 등. poe2db의 한글 이름과 베이스 유형으로 확인했다(2026-12-26).
EXTRA = {
    "피의 성유": "Anoint in Blood",
    "맑은 하늘": "Clear Skies",
    "잔혹한 헤게모니": "Cruel Hegemony",
    "신념의 자유": "Freedom of Faith",
    "금을 빚는 자": "Goldshaper",
    "통달한 영토": "Mastered Domain",
    "사냥철": "Season of the Hunt",
    "통솔의 짐": "The Burden of Leadership",
    "변화하는 계절": "The Changing Seasons",
    "필사적인 동맹": "The Desperate Alliance",
    "대공사": "The Grand Project",
    "마지막 불길": "The Last Flame",
    "대가의 깜냥": "The Master's Reach",
    "평화주의자의 영약": "The Peacemaker's Draught",
    "예기치 못한 결과": "Unforeseen Consequences",
    "낙원의 환영": "Visions of Paradise",
    "포위당한 레이클라스트": "Wraeclast Besieged",
}


def load(path):
    request = urllib.request.Request(SOURCE + path, headers={"User-Agent": "poe2-price-checker-tools"})
    with urllib.request.urlopen(request, timeout=60) as response:
        return json.load(response)


english, korean = load("uniques.json"), load("Korean/uniques.json")
names = dict(EXTRA)
for key, item in korean.items():
    if key in english and item["name"] != english[key]["name"]:
        names[item["name"]] = english[key]["name"]

OUT.write_text(json.dumps(dict(sorted(names.items())), ensure_ascii=False, indent=0) + "\n", encoding="utf-8")
print(f"{len(names)}개를 {OUT}에 저장")
