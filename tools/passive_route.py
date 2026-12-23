"""가이드에 나온 주요 패시브를 가까운 것부터 가장 짧게 잇는 길을 계산한다.

data/builds.json의 passives[].route를 만들거나 고칠 때 쓴다.

    python tools/passive_route.py Ranger 28992 42781 50884
    python tools/passive_route.py Ranger 12611 31433 --have 28992,42781,50884,...

첫 인자는 시작 직업, 나머지는 찍을 노드 번호다. --have에는 이미 찍은 노드를 넣는다.
"""

import argparse
import heapq
import json
from pathlib import Path

TREE = Path(__file__).resolve().parent.parent / "data" / "passive-tree.json"
START_KIND = 4


def load():
    tree = json.loads(TREE.read_text(encoding="utf-8"))
    ids = [node[0] for node in tree["nodes"]]
    kinds = {node[0]: node[3] for node in tree["nodes"]}
    links = {node: set() for node in ids}
    for a, b in tree["edges"]:
        links[ids[a]].add(ids[b])
        links[ids[b]].add(ids[a])
    return tree["starts"], kinds, links


def shortest(have, goal, kinds, links):
    distance = {node: 0 for node in have}
    previous = {}
    queue = [(0, node) for node in sorted(have)]
    while queue:
        steps, node = heapq.heappop(queue)
        if node == goal:
            path = []
            while node not in have:
                path.append(node)
                node = previous[node]
            return path[::-1]
        if steps > distance[node]:
            continue
        for other in sorted(links[node]):
            # 다른 직업의 시작 칸은 지나갈 수 없다.
            if other in have or kinds[other] == START_KIND:
                continue
            if steps + 1 < distance.get(other, 1 << 30):
                distance[other] = steps + 1
                previous[other] = node
                heapq.heappush(queue, (steps + 1, other))
    raise SystemExit(f"{goal}까지 가는 길이 없습니다.")


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("start")
    parser.add_argument("nodes", nargs="+", type=int)
    parser.add_argument("--have", default="")
    args = parser.parse_args()

    starts, kinds, links = load()
    have = {starts[args.start], *(int(node) for node in args.have.split(",") if node)}
    order, route = [], []
    left = [node for node in args.nodes if node not in have]
    while left:
        length, goal = min((len(shortest(have, node, kinds, links)), node) for node in left)
        path = shortest(have, goal, kinds, links)
        have.update(path)
        route += path
        order += [node for node in path if node in left]
        left = [node for node in left if node not in have]
    print("순서:", order)
    print(f"길({len(route)}포인트):", route)


if __name__ == "__main__":
    main()
