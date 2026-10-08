#!/usr/bin/env python3
"""Check production offline geometry/BFS isolation without server or player data."""
import importlib.util
from pathlib import Path

spec = importlib.util.spec_from_file_location('plantation_bfs', Path(__file__).with_name('inspect-plantation-bfs.py'))
m = importlib.util.module_from_spec(spec)
spec.loader.exec_module(m)
checks = 0


def check(ok, label):
    global checks
    checks += 1
    if not ok:
        raise AssertionError(label)


def row(i, x, z, y=0, building=1, support_y=None):
    return dict(Index=i, Building=building, SupportBuilding=0, Position=dict(X=x, Y=y, Z=z),
                SupportPoint=None if support_y is None else dict(Y=support_y),
                Footprint=[dict(X=x+dx, Z=z+dz) for dx, dz in [(-1.4,-1.4),(-1.4,1.4),(1.4,1.4),(1.4,-1.4)]])


def reached(rows, root=1, mode='bounds_gap', threshold=.3, tolerance=.35):
    return m.bfs(root, m.adjacency(rows, mode, threshold), {r['Index']: r for r in rows}, tolerance)


rows = [row(1,0,0),row(2,3,0),row(3,6,0),row(4,6,3),row(5,6,6)]
check(len(reached(rows)) == 5, 'BFS follows a bent farm beyond immediate neighbors')
rows += [row(6,0,0,3),row(7,3,0,3),row(8,6,0,3)]
check(reached(rows) == frozenset(range(1,6)), 'upper floor excluded from lower-root search')
check(reached(rows,6) == frozenset([6,7,8]), 'upper floor independently connected')
rows += [row(9,9,6,building=2)]
check(9 not in reached(rows), 'nearby other building does not join')
rows = [row(1,0,0),row(2,3,0,.3),row(3,6,0,.6)]
check(reached(rows) == frozenset([1,2]), 'height anchored at root prevents staircase drift')
rows = [row(1,0,0,building=0),row(2,3,0,building=0)]
check(reached(rows) == frozenset([1]), 'unknown building association cannot bridge farms')
rows = [row(1,0,0),row(2,3,0,y=.8,support_y=0)]
check(len(reached(rows)) == 2, 'supporting floor height permits different prefab pivot heights')
rows = [row(1,0,0),row(2,3,0)]
check(len(reached(rows,threshold=.15)) == 1, 'tight edge threshold leaves a .2 m aisle disconnected')
check(len(reached(rows)) == 2, 'edge threshold includes .2 m spacing')
check(len(reached(rows,mode='center',threshold=2.5)) == 1, 'center threshold differs from edge threshold')
check(len(reached(rows,mode='center',threshold=3)) == 2, 'center threshold includes exact boundary')
a = m.hull([(0,0),(2,0),(2,2),(0,2)])
check(m.polygon_gap(a,m.hull([(1,1),(3,1),(3,3),(1,3)])) == 0, 'overlapping footprint gap zero')
check(m.polygon_gap(a,m.hull([(.5,.5),(1,.5),(1,1),(.5,1)])) == 0, 'contained footprint gap zero')
check(abs(m.polygon_gap(a,m.hull([(3,3),(4,3),(4,4),(3,4)]))-2**.5) < 1e-6, 'diagonal gap is Euclidean')
check(m.polygon_gap(a,m.hull([(2,0),(3,1),(2,2),(1,1)])) == 0, 'rotated footprint handled')
print(f'{checks} offline PlantationSurvey geometry/BFS checks passed; no runtime mutation.')
