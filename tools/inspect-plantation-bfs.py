#!/usr/bin/env python3
"""Run offline BFS sensitivity checks on PlantationSurvey's read-only snapshot.

Outputs anonymous counts only; snapshot geometry stays in the ignored runtime directory.
Planter bounds are oriented rectangles, an approximation for triangular planters.
"""
import argparse
from collections import Counter, deque
import json
import math
from pathlib import Path


def cross(a, b, c):
    return (b[0]-a[0])*(c[1]-a[1])-(b[1]-a[1])*(c[0]-a[0])


def hull(points):
    points = sorted(set(points))
    if len(points) <= 1:
        return points
    def half(sequence):
        result = []
        for point in sequence:
            while len(result) >= 2 and cross(result[-2], result[-1], point) <= 0:
                result.pop()
            result.append(point)
        return result
    return half(points)[:-1] + half(reversed(points))[:-1]


def point_segment(p, a, b):
    dx, dz = b[0]-a[0], b[1]-a[1]
    length = dx*dx + dz*dz
    t = 0 if length == 0 else max(0, min(1, ((p[0]-a[0])*dx+(p[1]-a[1])*dz)/length))
    return math.hypot(p[0]-a[0]-t*dx, p[1]-a[1]-t*dz)


def polygon_gap(a, b):
    # Convex SAT includes containment and intersection; then nearest edges.
    separated = False
    for poly in (a, b):
        for i, p in enumerate(poly):
            q = poly[(i+1) % len(poly)]
            axis = (q[1]-p[1], p[0]-q[0])
            pa = [v[0]*axis[0]+v[1]*axis[1] for v in a]
            pb = [v[0]*axis[0]+v[1]*axis[1] for v in b]
            if max(pa) < min(pb) or max(pb) < min(pa):
                separated = True
    if not separated:
        return 0.0
    return min(point_segment(p, poly[i], poly[(i+1) % len(poly)])
               for points, poly in ((a, b), (b, a)) for p in points for i in range(len(poly)))


def building(p):
    return p['Building'] or p['SupportBuilding']


def height(p):
    return (p['SupportPoint'] or p['Position'])['Y']


def adjacency(rows, mode, threshold):
    graph = {p['Index']: [] for p in rows}
    polygons = {p['Index']: hull((v['X'], v['Z']) for v in p['Footprint']) for p in rows}
    for i, a in enumerate(rows):
        if not building(a):
            continue  # Unresolved building association cannot bridge farms.
        for b in rows[i+1:]:
            if building(a) != building(b):
                continue
            if mode == 'center':
                distance = math.hypot(a['Position']['X']-b['Position']['X'], a['Position']['Z']-b['Position']['Z'])
            else:
                distance = polygon_gap(polygons[a['Index']], polygons[b['Index']])
            if distance <= threshold + 1e-6:
                graph[a['Index']].append(b['Index'])
                graph[b['Index']].append(a['Index'])
    return graph


def bfs(root, graph, rows, tolerance):
    seen = {root}
    queue = deque([root])
    root_height = height(rows[root])
    while queue:
        current = queue.popleft()
        for other in graph[current]:
            if other not in seen and abs(height(rows[other])-root_height) <= tolerance + 1e-6:
                seen.add(other)
                queue.append(other)
    return frozenset(seen)


def groups(rows, mode, threshold, tolerance):
    graph = adjacency(rows, mode, threshold)
    lookup = {p['Index']: p for p in rows}
    return sorted({bfs(p['Index'], graph, lookup, tolerance) for p in rows}, key=lambda s: (-len(s), min(s)))


def summary(snapshot):
    all_rows = snapshot['Planters']
    # Broad PlanterBox type discovery, not a prefab whitelist; report exclusions.
    rows = [p for p in all_rows if not p['Static'] and not p['Pot'] and p['Owner']]
    lookup = {p['Index']: p for p in rows}
    types = Counter((p['Prefab'].split('/')[-1], p['Skin'], len(p['Slots'])) for p in all_rows)
    result = {
        'captured_utc': snapshot['CapturedUtc'], 'all_planters': len(all_rows),
        'farm_planters': len(rows), 'unresolved_building': sum(not building(p) for p in rows),
        'support_surface_found': sum(p['Support'] != 0 for p in rows),
        'native_support_building_disagreement': sum(p['Building'] and p['SupportBuilding'] and p['Building'] != p['SupportBuilding'] for p in rows),
        'types': [dict(prefab=t[0], skin=t[1], slots=t[2], count=c) for t, c in sorted(types.items())],
        'experiments': [], 'farms': []
    }
    for mode, thresholds in (('center', [2, 2.5, 3, 3.5, 4]), ('bounds_gap', [.15, .3, .5, .75, 1, 1.5])):
        for distance in thresholds:
            found = groups(rows, mode, distance, .35)
            result['experiments'].append(dict(mode=mode, threshold_m=distance, root_height_tolerance_m=.35,
                largest_counts=[len(s) for s in found[:12]], groups=len(found),
                max_height_span_m=round(max((max(height(lookup[i]) for i in s)-min(height(lookup[i]) for i in s) for s in found), default=0), 3)))
    for label in sorted({building(p) for p in rows if building(p)}):
        selected = sorted((p for p in rows if building(p) == label), key=height)
        levels = []
        for p in selected:
            if not levels or height(p)-height(levels[-1][0]) > .35:
                levels.append([])
            levels[-1].append(p)
        if len(selected) < 6:
            continue
        farm = dict(anonymous_building=label, total=len(selected), levels=[])
        for level in levels:
            base_height = height(level[0])
            candidates = [p for p in selected if abs(height(p)-base_height) <= .35]
            farm['levels'].append(dict(count=len(level), relative_height_m=round(base_height-height(selected[0]), 3),
                prefabs=dict(Counter(p['Prefab'].split('/')[-1] for p in level)),
                origin_height_span_m=round(max(p['Position']['Y'] for p in level)-min(p['Position']['Y'] for p in level), 3),
                edge_gaps={str(g): [len(s) for s in groups(candidates, 'bounds_gap', g, .35)] for g in [.15, .3, .5, .75, 1, 1.5]},
                center_distances={str(d): [len(s) for s in groups(candidates, 'center', d, .35)] for d in [2.5, 3, 3.5, 4]}))
        result['farms'].append(farm)
    result['farms'].sort(key=lambda f: -f['total'])
    return result


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('snapshot', type=Path)
    args = parser.parse_args()
    print(json.dumps(summary(json.loads(args.snapshot.read_text())), ensure_ascii=False, indent=2))


if __name__ == '__main__':
    main()
