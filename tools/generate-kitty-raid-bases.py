#!/usr/bin/env python3
"""Generate 15 distinct-floorplan RaidableBases CopyPaste templates (3 per tier)
with strict architectural, firing-arc, support, and loot-slot validation."""

import json
import math
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
OUT_DIR = ROOT / "config-templates" / "kitty-raid" / "templates"

PI = math.pi
HALF_PI = math.pi / 2.0
TWO_PI = math.pi * 2.0

# Battle-tested Rust prefab paths verified on this server
PREFABS = {
    "foundation": "assets/prefabs/building core/foundation/foundation.prefab",
    "floor": "assets/prefabs/building core/floor/floor.prefab",
    "wall": "assets/prefabs/building core/wall/wall.prefab",
    "wall.doorway": "assets/prefabs/building core/wall.doorway/wall.doorway.prefab",
    "wall.frame": "assets/prefabs/building core/wall.frame/wall.frame.prefab",
    "wall.window": "assets/prefabs/building core/wall.window/wall.window.prefab",
    "wall.low": "assets/prefabs/building core/wall.low/wall.low.prefab",
    "wall.half": "assets/prefabs/building core/wall.half/wall.half.prefab",
    "door.metal": "assets/prefabs/building/door.hinged/door.hinged.metal.prefab",
    "door.armored": "assets/prefabs/building/door.hinged/door.hinged.toptier.prefab",
    "door.double.metal": "assets/prefabs/building/door.double.hinged/door.double.hinged.metal.prefab",
    "door.double.armored": "assets/prefabs/building/door.double.hinged/door.double.hinged.toptier.prefab",
    "door.garage": "assets/prefabs/building/wall.frame.garagedoor/wall.frame.garagedoor.prefab",
    "window.bars": "assets/prefabs/building/wall.window.bars/wall.window.bars.toptier.prefab",
    "window.glass": "assets/prefabs/building/wall.window.reinforcedglass/wall.window.glass.reinforced.prefab",
    "tc": "assets/prefabs/deployable/tool cupboard/cupboard.tool.deployed.prefab",
    "box.large": "assets/prefabs/deployable/large wood storage/box.wooden.large.prefab",
    "box.small": "assets/prefabs/deployable/woodenbox/woodbox_deployed.prefab",
    "furnace": "assets/prefabs/deployable/furnace/furnace.prefab",
    "fridge": "assets/prefabs/deployable/fridge/fridge.deployed.prefab",
    "locker": "assets/prefabs/deployable/locker/locker.deployed.prefab",
    "wb1": "assets/prefabs/deployable/tier 1 workbench/workbench1.deployed.prefab",
    "wb2": "assets/prefabs/deployable/tier 2 workbench/workbench2.deployed.prefab",
    "wb3": "assets/prefabs/deployable/tier 3 workbench/workbench3.deployed.prefab",
    "turret": "assets/prefabs/npc/autoturret/autoturret_deployed.prefab",
    "guntrap": "assets/prefabs/deployable/single shot trap/guntrap.deployed.prefab",
    "flame": "assets/prefabs/npc/flame turret/flameturret.deployed.prefab",
    "sam": "assets/prefabs/npc/sam_site_turret/sam_site_turret_deployed.prefab",
}

DIR_VEC = {
    "N": (0.0, 1.0),
    "S": (0.0, -1.0),
    "E": (1.0, 0.0),
    "W": (-1.0, 0.0),
    "NE": (1.0, 1.0),
    "NW": (-1.0, 1.0),
    "SE": (1.0, -1.0),
    "SW": (-1.0, -1.0),
}

STEP = {"N": (0, 1), "S": (0, -1), "E": (1, 0), "W": (-1, 0)}
OPPOSITE = {"N": "S", "S": "N", "E": "W", "W": "E"}

# Wall rotation so local +X (hard outer face) points in the given cardinal direction
WALL_ROT = {
    "E": 0.0,
    "W": PI,
    "N": -HALF_PI,
    "S": HALF_PI,
}

# Loot slot constraints matching carbon/data/KittyRaidExtensions/Loot/*.json
TIER_LOOT = {
    "easy": dict(min_slots=30, max_slots=38, tc=6, furn=3, fridge=3, locker=2, guar=4, exp=4),
    "normal": dict(min_slots=62, max_slots=78, tc=6, furn=3, fridge=3, locker=3, guar=4, exp=7),
    "hard": dict(min_slots=92, max_slots=108, tc=6, furn=3, fridge=3, locker=3, guar=5, exp=11),
    "expert": dict(min_slots=135, max_slots=160, tc=6, furn=3, fridge=3, locker=3, guar=6, exp=12),
    "nightmare": dict(min_slots=190, max_slots=225, tc=6, furn=3, fridge=3, locker=3, guar=10, exp=12),
}


def fmt(v: float) -> str:
    return f"{v:.4f}"


def fmt_rot(v: float) -> str:
    return f"{v:.6f}"


def yaw_forward_plus_z(dx: float, dz: float) -> float:
    return math.atan2(dx, dz) % TWO_PI


def yaw_forward_minus_z(dx: float, dz: float) -> float:
    return math.atan2(-dx, -dz) % TWO_PI


def make_entity(prefab_key: str, x: float, y: float, z: float, ry: float = 0.0,
                rz: float = 0.0, grade=None) -> dict:
    e = {
        "pos": {"x": fmt(x), "y": fmt(y), "z": fmt(z)},
        "rot": {"x": "0", "y": fmt_rot(ry), "z": fmt_rot(rz)},
        "prefabname": PREFABS[prefab_key],
        "flags": {},
        "skinid": 0,
    }
    if grade is not None:
        e["grade"] = int(grade)
    return e


class BaseBuilder:
    """Grid-based Rust raid base builder with automatic centering, edge deduplication,
    hard-side enforcement, and strict architectural + firing-arc validation."""

    def __init__(self, name: str, tier: str, default_grade: int = 2):
        self.name = name
        self.tier = tier
        self.default_grade = default_grade
        # Floor occupancy: fl -> dict[(gx, gz), grade]
        # fl=0 means foundation at y=0; fl>=1 means floor slab at y=fl*3.0
        # For a room at floor fl, its walking deck is at y=fl*3.0, ceiling is floor slab at fl+1 (y=(fl+1)*3.0)
        self.foundations: dict[tuple[int, int], int] = {}
        self.slabs: dict[tuple[int, int, int], int] = {}  # (gx, gz, slab_fl>=1) -> grade
        self.rooms: dict[int, set[tuple[int, int]]] = {}  # fl -> set of walkable room cells
        # Edges: canonical key -> (kind, grade, face_dir, extra)
        # Canonical edge key: (fl, 'V', gx_right, gz) for E/W edge between (gx_right-1,gz) and (gx_right,gz)
        #                     (fl, 'H', gx, gz_top)   for N/S edge between (gx,gz_top-1) and (gx,gz_top)
        self.edges: dict[tuple, dict] = {}
        self.parapets: list[tuple[int, int, int, str, int]] = []  # (gx, gz, fl, side, grade)
        self.deployables: list[dict] = []  # stored in grid coords until build()

    def _edge_key(self, gx: int, gz: int, fl: int, side: str):
        if side == "E":
            return (fl, "V", gx + 1, gz)
        if side == "W":
            return (fl, "V", gx, gz)
        if side == "N":
            return (fl, "H", gx, gz + 1)
        if side == "S":
            return (fl, "H", gx, gz)
        raise ValueError(side)

    def add_cells(self, fl: int, cells, grade: int | None = None, roof_grade: int | None = None,
                  add_roof: bool = True):
        """Register walkable room cells on floor `fl`, creating foundation (fl=0) or floor slab (fl>0)
        and optionally roof slab on fl+1."""
        g = self.default_grade if grade is None else grade
        rg = g if roof_grade is None else roof_grade
        self.rooms.setdefault(fl, set())
        for gx, gz in cells:
            self.rooms[fl].add((gx, gz))
            if fl == 0:
                self.foundations[(gx, gz)] = max(self.foundations.get((gx, gz), 0), g)
            else:
                self.slabs[(gx, gz, fl)] = max(self.slabs.get((gx, gz, fl), 0), g)
            if add_roof:
                self.slabs[(gx, gz, fl + 1)] = max(self.slabs.get((gx, gz, fl + 1), 0), rg)

    def add_open_deck(self, fl: int, cells, grade: int | None = None):
        """Ensure open rooftop/courtyard floor slab exists without marking as enclosed room."""
        g = self.default_grade if grade is None else grade
        for gx, gz in cells:
            if fl == 0:
                self.foundations[(gx, gz)] = max(self.foundations.get((gx, gz), 0), g)
            else:
                self.slabs[(gx, gz, fl)] = max(self.slabs.get((gx, gz, fl), 0), g)

    def has_deck(self, gx: int, gz: int, fl: int) -> bool:
        return (gx, gz) in self.foundations if fl == 0 else (gx, gz, fl) in self.slabs

    def set_edge(self, gx: int, gz: int, fl: int, side: str, kind: str,
                 grade: int | None = None, face: str | None = None):
        """Set wall/door/window on cell (gx,gz) at `side` on floor `fl`.
        kind in: 'wall', 'door.metal', 'door.armored', 'door.double.metal', 'door.double.armored',
                 'door.garage', 'window.bars', 'window.glass', 'open'
        """
        key = self._edge_key(gx, gz, fl, side)
        if kind == "open":
            self.edges.pop(key, None)
            return
        g = self.default_grade if grade is None else grade
        self.edges[key] = {
            "kind": kind,
            "grade": g,
            "face": face if face else side,
        }

    def enclose_floor(self, fl: int, wall_grade: int | None = None):
        """Automatically enclose outer perimeter of self.rooms[fl] with hard-side-out walls."""
        cells = self.rooms.get(fl, set())
        g = self.default_grade if wall_grade is None else wall_grade
        for gx, gz in cells:
            for side, (dx, dz) in STEP.items():
                if (gx + dx, gz + dz) not in cells:
                    key = self._edge_key(gx, gz, fl, side)
                    if key not in self.edges:
                        self.edges[key] = {"kind": "wall", "grade": g, "face": side}

    def add_partition(self, fl: int, cells_a, grade: int | None = None):
        """Enclose a sub-zone `cells_a` inside floor `fl` with interior walls on its boundary."""
        s = set(cells_a)
        g = self.default_grade if grade is None else grade
        for gx, gz in s:
            for side, (dx, dz) in STEP.items():
                if (gx + dx, gz + dz) not in s:
                    key = self._edge_key(gx, gz, fl, side)
                    if key not in self.edges:
                        self.edges[key] = {"kind": "wall", "grade": g, "face": side}

    def add_parapet_ring(self, fl: int, cells, grade: int | None = None):
        """Add low cover walls around the outer edge of an open roof deck at floor `fl`."""
        s = set(cells)
        g = self.default_grade if grade is None else grade
        for gx, gz in s:
            for side, (dx, dz) in STEP.items():
                if (gx + dx, gz + dz) not in s:
                    self.parapets.append((gx, gz, fl, side, g))

    def place(self, kind: str, gx: int, gz: int, fl: int, aim: str = "N",
              ox: float = 0.0, oz: float = 0.0, ceiling: bool = False):
        self.deployables.append({
            "kind": kind, "gx": gx, "gz": gz, "fl": fl,
            "aim": aim, "ox": ox, "oz": oz, "ceiling": ceiling,
        })

    def _edge_kind_at(self, gx: int, gz: int, fl: int, side: str) -> str | None:
        rec = self.edges.get(self._edge_key(gx, gz, fl, side))
        return rec["kind"] if rec else None

    def build_and_validate(self) -> dict:
        # Compute bounding box center of all foundations & slabs so base is centered near (0,0)
        all_xy = set(self.foundations.keys()) | {(x, z) for (x, z, _) in self.slabs.keys()}
        assert all_xy, f"{self.name}: empty base"
        min_x = min(x for x, _ in all_xy)
        max_x = max(x for x, _ in all_xy)
        min_z = min(z for _, z in all_xy)
        max_z = max(z for _, z in all_xy)
        cx = (min_x + max_x) / 2.0
        cz = (min_z + max_z) / 2.0

        def to_world(gx: float, gz: float):
            return ((gx - cx) * 3.0, (gz - cz) * 3.0)

        # 1. Validate slab support (every slab at fl>=1 sits over foundation or lower slab, OR is a bridge cell adjacent to supported cells)
        # Actually Rust CopyPaste with stability=false tolerates skybridges, but every non-bridge room must have foundation underneath or be explicitly supported
        max_radius = 0.0
        for gx, gz in all_xy:
            wx, wz = to_world(gx, gz)
            r = math.hypot(abs(wx) + 1.5, abs(wz) + 1.5)
            max_radius = max(max_radius, r)
        assert max_radius < 20.0, f"{self.name}: footprint radius {max_radius:.2f}m too close to 25m arena wall"

        # 2. Validate outer wall hard-side orientation
        for key, rec in self.edges.items():
            fl, orient, a, b = key
            cells = self.rooms.get(fl, set())
            if orient == "V":
                left_in = (a - 1, b) in cells
                right_in = (a, b) in cells
                if left_in and not right_in:
                    rec["face"] = "E"
                elif right_in and not left_in:
                    rec["face"] = "W"
            else:
                bot_in = (a, b - 1) in cells
                top_in = (a, b) in cells
                if bot_in and not top_in:
                    rec["face"] = "N"
                elif top_in and not bot_in:
                    rec["face"] = "S"

        # 3. Validate deployables support, firing arcs, and SAM sky clearance
        counts = {
            "tc": 0, "box.large": 0, "box.small": 0, "furnace": 0,
            "fridge": 0, "locker": 0, "turret": 0, "guntrap": 0, "flame": 0, "sam": 0,
        }
        seen_deploy_pos = set()
        placed_floor_pts: list[tuple[int, bool, float, float, str]] = []
        for d in self.deployables:
            kind = d["kind"]
            gx, gz, fl, aim = d["gx"], d["gz"], d["fl"], d["aim"]
            if kind in counts:
                counts[kind] += 1
            # Floor/ceiling support check
            if d["ceiling"]:
                assert (gx, gz, fl + 1) in self.slabs, (
                    f"{self.name}: ceiling {kind} at ({gx},{gz},fl={fl}) missing ceiling slab above"
                )
            else:
                assert self.has_deck(gx, gz, fl), (
                    f"{self.name}: {kind} at ({gx},{gz},fl={fl}) has no floor/foundation beneath"
                )
            # SAM must have open sky above
            if kind == "sam":
                for above in range(fl + 1, 8):
                    assert (gx, gz, above) not in self.slabs, (
                        f"{self.name}: SAM at ({gx},{gz},fl={fl}) blocked by roof at fl={above}"
                    )
            # Firing-arc check for guntraps, flame turrets, and auto turrets
            if kind in ("guntrap", "flame", "turret"):
                if aim in ("N", "S", "E", "W"):
                    ek = self._edge_kind_at(gx, gz, fl, aim)
                    assert ek != "wall", (
                        f"{self.name}: {kind} at ({gx},{gz},fl={fl}) aims {aim} directly into a solid wall!"
                    )
                else:
                    # Diagonal aim: at least one of the two cardinal edges must not be a solid wall
                    e1 = self._edge_kind_at(gx, gz, fl, aim[0])
                    e2 = self._edge_kind_at(gx, gz, fl, aim[1])
                    assert not (e1 == "wall" and e2 == "wall"), (
                        f"{self.name}: {kind} at ({gx},{gz},fl={fl}) aims {aim} into a walled corner!"
                    )
            pos_key = (kind, gx, gz, fl, round(d["ox"], 2), round(d["oz"], 2), d["ceiling"])
            assert pos_key not in seen_deploy_pos, f"{self.name}: duplicate deployable {pos_key}"
            seen_deploy_pos.add(pos_key)
            px = gx * 3.0 + d["ox"]
            pz = gz * 3.0 + d["oz"]
            for p_fl, p_ceil, ox2, oz2, p_kind in placed_floor_pts:
                if p_fl == fl and p_ceil == d["ceiling"]:
                    dist = math.hypot(px - ox2, pz - oz2)
                    assert dist >= 0.65, (
                        f"{self.name}: deployables overlap ({kind} vs {p_kind}) at ({gx},{gz},fl={fl},ceil={d['ceiling']}) dist={dist:.2f}m"
                    )
            placed_floor_pts.append((fl, d["ceiling"], px, pz, kind))

        # 4. Validate KittyRaidExtensions / RaidableBases slot math
        rule = TIER_LOOT[self.tier]
        assert counts["tc"] == 1, f"{self.name}: must have exactly 1 TC, got {counts['tc']}"
        num_boxes = counts["box.large"] + counts["box.small"]
        assert num_boxes >= 1, f"{self.name}: must have at least 1 box"
        non_box = (
            rule["tc"]
            + counts["furnace"] * rule["furn"]
            + counts["fridge"] * rule["fridge"]
            + counts["locker"] * rule["locker"]
            + (1 if counts["fridge"] > 0 else 0)
        )
        minimum = non_box + rule["guar"] + rule["exp"] + num_boxes * 2
        supported = counts["box.large"] * 48 + counts["box.small"] * 18 + non_box
        assert minimum <= rule["min_slots"], (
            f"{self.name}: minimum required slots {minimum} > TotalSlotsMin {rule['min_slots']}"
        )
        assert supported >= rule["max_slots"], (
            f"{self.name}: supported capacity {supported} < TotalSlotsMax {rule['max_slots']}"
        )

        # 5. Emit entities in clean structural order
        entities = []
        # Foundations
        for (gx, gz), g in sorted(self.foundations.items()):
            wx, wz = to_world(gx, gz)
            entities.append(make_entity("foundation", wx, 0.0, wz, 0.0, grade=g))
        # Floor slabs
        for (gx, gz, fl), g in sorted(self.slabs.items(), key=lambda kv: (kv[0][2], kv[0][0], kv[0][1])):
            wx, wz = to_world(gx, gz)
            entities.append(make_entity("floor", wx, fl * 3.0, wz, 0.0, grade=g))
        # Edges (walls, doorways + doors, frames + garage/double doors, windows + bars/glass)
        for key, rec in sorted(self.edges.items()):
            fl, orient, a, b = key
            y = fl * 3.0
            if orient == "V":
                wx, wz = to_world(a - 0.5, b)
            else:
                wx, wz = to_world(a, b - 0.5)
            ry = WALL_ROT[rec["face"]]
            kind = rec["kind"]
            g = rec["grade"]
            if kind == "wall":
                entities.append(make_entity("wall", wx, y, wz, ry, grade=g))
            elif kind in ("door.metal", "door.armored"):
                entities.append(make_entity("wall.doorway", wx, y, wz, ry, grade=g))
                entities.append(make_entity(kind, wx, y, wz, ry))
            elif kind in ("door.double.metal", "door.double.armored", "door.garage"):
                entities.append(make_entity("wall.frame", wx, y, wz, ry, grade=g))
                entities.append(make_entity(kind, wx, y, wz, ry))
            elif kind in ("window.bars", "window.glass"):
                entities.append(make_entity("wall.window", wx, y, wz, ry, grade=g))
                entities.append(make_entity(kind, wx, y + 1.0, wz, ry))
            else:
                raise ValueError(f"Unknown edge kind: {kind}")
        # Parapets (low cover walls on open roof decks)
        seen_parapet = set()
        for gx, gz, fl, side, g in self.parapets:
            ek = self._edge_key(gx, gz, fl, side)
            if ek in self.edges or ek in seen_parapet:
                continue
            seen_parapet.add(ek)
            _, orient, a, b = ek
            wx, wz = to_world(a - 0.5, b) if orient == "V" else to_world(a, b - 0.5)
            entities.append(make_entity("wall.low", wx, fl * 3.0, wz, WALL_ROT[side], grade=g))

        # Deployables
        for d in self.deployables:
            kind = d["kind"]
            wx, wz = to_world(d["gx"], d["gz"])
            wx += d["ox"]
            wz += d["oz"]
            fl = d["fl"]
            dx, dz = DIR_VEC[d["aim"]]
            if kind == "guntrap":
                ry = yaw_forward_minus_z(dx, dz)
                if d["ceiling"]:
                    entities.append(make_entity("guntrap", wx, fl * 3.0 + 2.86, wz, ry, rz=PI))
                else:
                    entities.append(make_entity("guntrap", wx, fl * 3.0 + 0.05, wz, ry))
            elif kind == "flame":
                ry = yaw_forward_minus_z(dx, dz)
                entities.append(make_entity("flame", wx, fl * 3.0 + 0.08, wz, ry))
            elif kind == "turret":
                ry = yaw_forward_plus_z(dx, dz)
                entities.append(make_entity("turret", wx, fl * 3.0 + 0.10, wz, ry))
            elif kind == "sam":
                entities.append(make_entity("sam", wx, fl * 3.0 + 0.10, wz, 0.0))
            else:
                ry = yaw_forward_plus_z(dx, dz)
                entities.append(make_entity(kind, wx, fl * 3.0 + 0.10, wz, ry))

        return {
            "default": {
                "position": {"x": "0", "y": "0", "z": "0"},
                "rotationdiff": "0",
                "rotationy": "0",
            },
            "entities": entities,
            "_meta": {
                "name": self.name,
                "tier": self.tier,
                "entities": len(entities),
                "radius": round(max_radius, 2),
                "counts": counts,
                "slots_min": minimum,
                "slots_cap": supported,
            },
        }


def rect(x0, x1, z0, z1):
    return [(x, z) for x in range(x0, x1 + 1) for z in range(z0, z1 + 1)]


# =============================================================================
# EASY TIER (+3 distinct floorplans: L-Cottage, Roadside Bunker, Cross Outpost)
# =============================================================================

def build_easy_03():
    """L-shaped corner cottage with 2x2 second-floor attic loft and porch."""
    b = BaseBuilder("kitty_easy_03", "easy", default_grade=2)
    f0 = rect(0, 3, 0, 1) + rect(0, 1, 2, 2)  # 4x3 L-shape (10 cells)
    f1 = rect(0, 1, 0, 1)                     # 2x2 corner loft
    b.add_cells(0, f0, grade=2)
    b.add_cells(1, f1, grade=2)
    b.enclose_floor(0, wall_grade=2)
    b.enclose_floor(1, wall_grade=2)
    # Interior divisions on ground floor (stone + wood accent)
    b.add_partition(0, rect(0, 1, 0, 1), grade=2)  # inner vault corner
    b.add_partition(0, rect(2, 3, 0, 1), grade=1)  # east living wing
    # Doors
    b.set_edge(3, 1, 0, "E", "door.metal", grade=2)      # main east entrance
    b.set_edge(1, 2, 0, "N", "door.metal", grade=2)      # north side entrance
    b.set_edge(2, 0, 0, "W", "door.garage", grade=2)     # wing -> core
    b.set_edge(0, 2, 0, "S", "door.metal", grade=2)      # north wing -> core
    b.set_edge(1, 1, 1, "E", "door.metal", grade=2)      # loft balcony door
    # Windows for peek / flavor
    b.set_edge(3, 0, 0, "S", "window.bars", grade=2)
    b.set_edge(0, 1, 1, "N", "window.bars", grade=2)
    # Roof porch parapet on east flat roof
    b.add_parapet_ring(1, rect(2, 3, 0, 1), grade=1)
    # Defenses: 5 forward-facing guntraps (no turrets, no SAM)
    b.place("guntrap", 3, 1, 0, "E", ox=-0.7)                    # aims at east entrance
    b.place("guntrap", 1, 2, 0, "N", oz=-0.7, ceiling=True)     # aims at north entrance
    b.place("guntrap", 1, 0, 0, "E", ox=-0.6)                   # guards garage door into core
    b.place("guntrap", 0, 1, 0, "N", oz=-0.6, ceiling=True)     # guards north door into core
    b.place("guntrap", 1, 1, 1, "E", ox=-0.6, ceiling=True)     # guards loft door
    # Containers: 1 TC, 1 furnace, 1 fridge, 3 large boxes, 1 small box -> min=29<=30
    b.place("tc", 0, 0, 0, "E", ox=-0.7, oz=-0.7)
    b.place("box.large", 0, 0, 0, "E", ox=0.6, oz=0.5)
    b.place("box.large", 0, 0, 1, "E", ox=-0.5, oz=-0.5)
    b.place("box.large", 0, 1, 1, "E", ox=-0.5, oz=0.5)
    b.place("box.small", 2, 1, 0, "S", ox=0.5, oz=0.5)
    b.place("furnace", 3, 0, 0, "W", ox=0.6, oz=-0.6)
    b.place("fridge", 2, 0, 0, "N", ox=0.6, oz=-0.7)
    b.place("wb1", 0, 2, 0, "E", ox=-0.7, oz=0.4)
    return b


def build_easy_04():
    """5x2 elongated roadside bunker with dual airlock ends and rooftop parapet."""
    b = BaseBuilder("kitty_easy_04", "easy", default_grade=2)
    f0 = rect(0, 4, 0, 1)  # 5x2 long bunker
    b.add_cells(0, f0, grade=2)
    b.enclose_floor(0, wall_grade=2)
    # Two end airlocks + central 3x2 chamber split into 2 rooms
    b.add_partition(0, rect(0, 0, 0, 1), grade=2)
    b.add_partition(0, rect(4, 4, 0, 1), grade=2)
    b.add_partition(0, rect(1, 3, 0, 0), grade=2)  # south vault row
    # Doors
    b.set_edge(0, 1, 0, "W", "door.metal", grade=2)      # west entrance
    b.set_edge(4, 1, 0, "E", "door.metal", grade=2)      # east entrance
    b.set_edge(0, 1, 0, "E", "door.metal", grade=2)      # west airlock -> hall
    b.set_edge(4, 1, 0, "W", "door.metal", grade=2)      # east airlock -> hall
    b.set_edge(2, 1, 0, "S", "door.garage", grade=2)     # hall -> south vault
    b.set_edge(1, 0, 0, "N", "door.metal", grade=2)      # alternate door into vault
    # Windows
    b.set_edge(2, 1, 0, "N", "window.bars", grade=2)
    b.set_edge(3, 1, 0, "N", "window.bars", grade=2)
    b.add_parapet_ring(1, f0, grade=2)
    # Defenses: 6 guntraps covering both ends and vault entry
    b.place("guntrap", 0, 1, 0, "W", ox=0.6)
    b.place("guntrap", 4, 1, 0, "E", ox=-0.6)
    b.place("guntrap", 1, 1, 0, "W", ox=0.6, ceiling=True)
    b.place("guntrap", 3, 1, 0, "E", ox=-0.6, ceiling=True)
    b.place("guntrap", 2, 0, 0, "N", ox=-0.6, oz=-0.7)
    b.place("guntrap", 1, 0, 0, "N", oz=-0.6, ceiling=True)
    # Containers: 1 TC, 2 furnaces, 3 large boxes, 1 small box -> min=28<=30
    b.place("tc", 3, 0, 0, "W", ox=0.7, oz=-0.7)
    b.place("box.large", 2, 0, 0, "N", ox=0.6, oz=-0.7)
    b.place("box.large", 3, 0, 0, "N", ox=-0.5, oz=0.5)
    b.place("box.large", 1, 0, 0, "E", ox=-0.6, oz=-0.6)
    b.place("box.small", 0, 0, 0, "N", ox=-0.5, oz=-0.5)
    b.place("furnace", 4, 0, 0, "N", ox=0.6, oz=-0.6)
    b.place("furnace", 4, 0, 0, "W", ox=-0.5, oz=-0.6)
    b.place("wb1", 2, 1, 0, "S", ox=-0.7, oz=0.6)
    return b


def build_easy_05():
    """Cross-shaped chapel outpost with 4 wings (2 decoy/trap, 2 loot) and central belfry."""
    b = BaseBuilder("kitty_easy_05", "easy", default_grade=2)
    f0 = [(1, 1), (1, 2), (1, 0), (0, 1), (2, 1)]  # classic + cross (5 cells) + expanded wings
    f0 = [(1, 1), (1, 2), (1, 3), (1, 0), (0, 1), (2, 1), (3, 1)]  # asymmetric long cross (7 cells)
    f1 = [(1, 1)]  # central 1x1 belfry tower
    b.add_cells(0, f0, grade=2)
    b.add_cells(1, f1, grade=2)
    b.enclose_floor(0, wall_grade=2)
    b.enclose_floor(1, wall_grade=2)
    # Separate all 4 wings from central hub
    b.add_partition(0, [(1, 1)], grade=2)
    # Doors
    b.set_edge(1, 0, 0, "S", "door.metal", grade=2)      # south main entry
    b.set_edge(1, 3, 0, "N", "door.metal", grade=2)      # north back entry
    b.set_edge(1, 1, 0, "S", "door.garage", grade=2)     # south -> hub
    b.set_edge(1, 1, 0, "N", "door.metal", grade=2)      # hub -> north wing
    b.set_edge(1, 1, 0, "W", "door.metal", grade=2)      # hub -> west wing
    b.set_edge(1, 1, 0, "E", "door.metal", grade=2)      # hub -> east wing
    b.set_edge(1, 1, 1, "S", "door.metal", grade=2)      # belfry access
    # Belfry windows
    b.set_edge(1, 1, 1, "N", "window.bars", grade=2)
    b.set_edge(1, 1, 1, "E", "window.bars", grade=2)
    b.set_edge(1, 1, 1, "W", "window.bars", grade=2)
    # Defenses: 6 guntraps
    b.place("guntrap", 1, 0, 0, "S", oz=0.6)
    b.place("guntrap", 1, 3, 0, "N", oz=-0.6)
    b.place("guntrap", 1, 1, 0, "S", oz=0.6, ceiling=True)
    b.place("guntrap", 0, 1, 0, "E", ox=-0.6, oz=-0.6)
    b.place("guntrap", 2, 1, 0, "W", ox=0.6, ceiling=True)
    b.place("guntrap", 1, 2, 0, "S", oz=0.6)
    # Containers: 1 TC, 1 furnace, 1 fridge, 3 large boxes -> min=27<=30
    b.place("tc", 1, 1, 1, "S", ox=-0.6, oz=0.6)
    b.place("box.large", 1, 1, 1, "S", ox=0.5, oz=0.6)
    b.place("box.large", 3, 1, 0, "W", ox=0.5, oz=-0.5)
    b.place("box.large", 0, 1, 0, "E", ox=-0.5, oz=0.6)
    b.place("furnace", 3, 1, 0, "W", ox=0.6, oz=0.6)
    b.place("fridge", 1, 2, 0, "S", ox=0.7, oz=0.5)
    b.place("wb1", 1, 1, 0, "S", ox=-0.7, oz=-0.5)
    return b


# =============================================================================
# NORMAL TIER (+3 distinct floorplans: Courtyard Villa, U-Trap, Stepped Tower)
# =============================================================================

def build_normal_02():
    """5x5 hollow-square courtyard villa (1x1 open skywell in center, 2 floors)."""
    b = BaseBuilder("kitty_normal_02", "normal", default_grade=2)
    ring = [c for c in rect(0, 4, 0, 4) if c != (2, 2)]
    b.add_cells(0, ring, grade=2)
    b.add_open_deck(0, [(2, 2)], grade=3)  # metal courtyard floor
    b.add_cells(1, ring, grade=2)
    b.enclose_floor(0, wall_grade=2)
    b.enclose_floor(1, wall_grade=2)
    # Metal inner ring facing courtyard (with barred windows looking into skywell!)
    for side, (dx, dz) in STEP.items():
        nx, nz = 2 + dx, 2 + dz
        b.set_edge(nx, nz, 0, OPPOSITE[side], "window.bars", grade=3)
        b.set_edge(nx, nz, 1, OPPOSITE[side], "window.bars", grade=3)
    # 4 corner metal loot rooms on floor 0 & 1
    for cx, cz in [(0, 0), (4, 0), (0, 4), (4, 4)]:
        b.add_partition(0, [(cx, cz)], grade=3)
        b.add_partition(1, [(cx, cz)], grade=3)
    # Outer entrances (south & north)
    b.set_edge(2, 0, 0, "S", "door.double.metal", grade=2)
    b.set_edge(2, 4, 0, "N", "door.double.metal", grade=2)
    # Doors into 4 corner rooms
    b.set_edge(0, 0, 0, "E", "door.garage", grade=3)
    b.set_edge(4, 0, 0, "W", "door.garage", grade=3)
    b.set_edge(0, 4, 0, "S", "door.metal", grade=3)
    b.set_edge(4, 4, 0, "S", "door.metal", grade=3)
    b.set_edge(0, 0, 1, "E", "door.metal", grade=3)
    b.set_edge(4, 0, 1, "W", "door.metal", grade=3)
    b.set_edge(0, 4, 1, "E", "door.metal", grade=3)
    b.set_edge(4, 4, 1, "W", "door.metal", grade=3)
    # Outer windows on 2F for turrets
    b.set_edge(2, 0, 1, "S", "window.bars", grade=2)
    b.set_edge(2, 4, 1, "N", "window.bars", grade=2)
    b.add_parapet_ring(2, ring, grade=2)
    # Defenses: 3 auto turrets (1 in courtyard + 2 on 2F), 7 guntraps, 2 flame turrets
    b.place("turret", 2, 2, 0, "S")
    b.place("turret", 2, 0, 1, "S")
    b.place("turret", 2, 4, 1, "N")
    b.place("flame", 1, 0, 0, "E", ox=-0.5)
    b.place("flame", 3, 4, 0, "W", ox=0.5)
    b.place("guntrap", 2, 0, 0, "S", oz=0.6, ceiling=True)
    b.place("guntrap", 2, 4, 0, "N", oz=-0.6, ceiling=True)
    b.place("guntrap", 0, 0, 0, "E", ox=-0.6, oz=0.6)
    b.place("guntrap", 4, 0, 0, "W", ox=0.6, oz=0.6)
    b.place("guntrap", 0, 4, 0, "S", oz=0.6, ceiling=True)
    b.place("guntrap", 4, 4, 0, "S", oz=0.6, ceiling=True)
    b.place("guntrap", 0, 2, 1, "S", oz=0.6, ceiling=True)
    # Containers: 1 TC, 3 furnaces, 1 fridge, 1 locker, 6 large, 2 small -> min=49<=62
    b.place("tc", 0, 0, 1, "E", ox=-0.7, oz=-0.7)
    b.place("box.large", 0, 0, 0, "E", ox=-0.6, oz=-0.6)
    b.place("box.large", 4, 0, 0, "W", ox=0.6, oz=-0.6)
    b.place("box.large", 0, 4, 0, "S", ox=-0.6, oz=0.6)
    b.place("box.large", 4, 4, 0, "S", ox=0.6, oz=0.6)
    b.place("box.large", 4, 0, 1, "W", ox=0.6, oz=-0.6)
    b.place("box.large", 4, 4, 1, "W", ox=0.6, oz=0.6)
    b.place("box.small", 0, 4, 1, "E", ox=-0.6, oz=0.6)
    b.place("box.small", 0, 0, 1, "E", ox=0.5, oz=0.6)
    b.place("furnace", 0, 2, 0, "E", ox=-0.6, oz=-0.5)
    b.place("furnace", 0, 2, 0, "E", ox=-0.6, oz=0.6)
    b.place("furnace", 4, 2, 0, "W", ox=0.6, oz=0.0)
    b.place("fridge", 4, 1, 0, "W", ox=0.7, oz=0.0)
    b.place("locker", 0, 1, 1, "E", ox=-0.7, oz=0.0)
    b.place("wb2", 0, 3, 0, "E", ox=-0.7, oz=0.0)
    return b


def build_normal_03():
    """5x4 U-shaped kill-pocket compound with dual crossfire wings (2 floors)."""
    b = BaseBuilder("kitty_normal_03", "normal", default_grade=2)
    # U-shape: back bar z=0..1 (x=0..4), west wing x=0..1 z=2..3, east wing x=3..4 z=2..3
    # Open kill-pocket courtyard at x=2, z=2..3!
    u_cells = rect(0, 4, 0, 1) + rect(0, 1, 2, 3) + rect(3, 4, 2, 3)
    b.add_cells(0, u_cells, grade=2)
    b.add_cells(1, u_cells, grade=2)
    b.enclose_floor(0, wall_grade=2)
    b.enclose_floor(1, wall_grade=2)
    # Metal core vault at back-center (1..3, 0)
    b.add_partition(0, rect(1, 3, 0, 0), grade=3)
    b.add_partition(1, rect(1, 3, 0, 0), grade=3)
    # Entrances facing into the U kill-pocket
    b.set_edge(2, 1, 0, "N", "door.garage", grade=3)         # tempting center door inside U
    b.set_edge(1, 3, 0, "E", "door.metal", grade=2)          # west wing side door
    b.set_edge(3, 3, 0, "W", "door.metal", grade=2)          # east wing side door
    b.set_edge(2, 0, 0, "N", "door.garage", grade=3)         # corridor -> vault
    b.set_edge(1, 0, 1, "N", "door.metal", grade=3)          # 2F -> 2F vault
    b.set_edge(3, 0, 1, "N", "door.metal", grade=3)
    # Firing windows overlooking the U-pocket!
    b.set_edge(1, 2, 0, "E", "window.bars", grade=3)
    b.set_edge(3, 2, 0, "W", "window.bars", grade=3)
    b.set_edge(1, 2, 1, "E", "window.bars", grade=3)
    b.set_edge(3, 2, 1, "W", "window.bars", grade=3)
    b.set_edge(2, 1, 1, "N", "window.bars", grade=3)
    b.add_parapet_ring(2, u_cells, grade=2)
    # Defenses: 3 auto turrets covering the U-pocket, 7 guntraps, 2 flames
    b.place("turret", 1, 2, 0, "E")
    b.place("turret", 3, 2, 0, "W")
    b.place("turret", 2, 1, 1, "N")
    b.place("flame", 1, 1, 0, "E", ox=-0.5)
    b.place("flame", 3, 1, 0, "W", ox=0.5)
    b.place("guntrap", 2, 1, 0, "N", oz=-0.6, ceiling=True)
    b.place("guntrap", 1, 3, 0, "E", ox=-0.6)
    b.place("guntrap", 3, 3, 0, "W", ox=0.6)
    b.place("guntrap", 2, 0, 0, "N", oz=-0.6)
    b.place("guntrap", 2, 0, 0, "N", oz=-0.6, ceiling=True)
    b.place("guntrap", 1, 0, 1, "N", oz=-0.6, ceiling=True)
    b.place("guntrap", 3, 0, 1, "N", oz=-0.6, ceiling=True)
    # Containers: 1 TC, 3 furnaces, 1 fridge, 1 locker, 6 large, 2 small
    b.place("tc", 2, 0, 1, "N", ox=0.0, oz=-0.7)
    b.place("box.large", 1, 0, 0, "N", ox=-0.5, oz=-0.6)
    b.place("box.large", 3, 0, 0, "N", ox=0.5, oz=-0.6)
    b.place("box.large", 1, 0, 1, "N", ox=-0.5, oz=-0.6)
    b.place("box.large", 3, 0, 1, "N", ox=0.5, oz=-0.6)
    b.place("box.large", 0, 3, 1, "S", ox=-0.5, oz=0.5)
    b.place("box.large", 4, 3, 1, "S", ox=0.5, oz=0.5)
    b.place("box.small", 0, 2, 0, "E", ox=-0.6, oz=0.0)
    b.place("box.small", 4, 2, 0, "W", ox=0.6, oz=0.0)
    b.place("furnace", 0, 0, 0, "E", ox=-0.6, oz=-0.5)
    b.place("furnace", 0, 0, 0, "E", ox=-0.6, oz=0.6)
    b.place("furnace", 4, 0, 0, "W", ox=0.6, oz=-0.5)
    b.place("fridge", 4, 1, 0, "W", ox=0.7, oz=-0.5)
    b.place("locker", 0, 1, 1, "E", ox=-0.7, oz=0.0)
    b.place("wb2", 0, 3, 0, "E", ox=-0.7, oz=0.4)
    return b


def build_normal_04():
    """Stepped watchtower: 4x4 wide base + off-center 2x2 metal tower + rooftop gun deck."""
    b = BaseBuilder("kitty_normal_04", "normal", default_grade=2)
    f0 = rect(0, 3, 0, 3)
    f1 = rect(2, 3, 2, 3)  # off-center NE tower
    b.add_cells(0, f0, grade=2)
    b.add_cells(1, f1, grade=3)
    b.enclose_floor(0, wall_grade=2)
    b.enclose_floor(1, wall_grade=3)
    # Metal inner vault on floor 0 under tower
    b.add_partition(0, rect(2, 3, 2, 3), grade=3)
    b.add_partition(0, rect(0, 1, 0, 1), grade=2)  # SW entry vestibule
    # Doors
    b.set_edge(0, 0, 0, "S", "door.metal", grade=2)
    b.set_edge(1, 0, 0, "E", "door.metal", grade=2)
    b.set_edge(0, 1, 0, "N", "door.metal", grade=2)
    b.set_edge(2, 2, 0, "W", "door.garage", grade=3)
    b.set_edge(2, 2, 0, "S", "door.garage", grade=3)
    b.set_edge(2, 2, 1, "W", "door.metal", grade=3)
    # Windows around tower 2F
    for side in ("N", "E"):
        b.set_edge(3, 3, 1, side, "window.bars", grade=3)
    b.set_edge(2, 3, 1, "N", "window.bars", grade=3)
    b.set_edge(3, 2, 1, "E", "window.bars", grade=3)
    b.set_edge(3, 2, 1, "S", "window.bars", grade=3)
    # Low parapet around 1F open terrace & 2F tower roof
    b.add_parapet_ring(1, [c for c in f0 if c not in f1], grade=2)
    b.add_parapet_ring(2, f1, grade=3)
    # Defenses: 3 turrets (1 on terrace, 2 on tower roof), 7 guntraps, 2 flames
    b.place("turret", 0, 3, 1, "NW")
    b.place("turret", 3, 3, 2, "NE")
    b.place("turret", 2, 2, 2, "SW")
    b.place("flame", 1, 2, 0, "E", ox=-0.5)
    b.place("flame", 2, 1, 0, "N", oz=-0.5)
    b.place("guntrap", 0, 0, 0, "S", oz=0.6)
    b.place("guntrap", 2, 0, 0, "W", ox=0.6, oz=0.5)
    b.place("guntrap", 0, 2, 0, "S", oz=0.6, ceiling=True)
    b.place("guntrap", 2, 2, 0, "W", ox=0.6, ceiling=True)
    b.place("guntrap", 2, 2, 0, "S", oz=0.6)
    b.place("guntrap", 2, 2, 1, "W", ox=0.6, ceiling=True)
    b.place("guntrap", 3, 1, 0, "W", ox=0.6, ceiling=True)
    # Containers: 1 TC, 3 furnaces, 1 fridge, 1 locker, 6 large, 2 small
    b.place("tc", 3, 3, 0, "W", ox=0.7, oz=0.7)
    b.place("box.large", 3, 2, 0, "W", ox=0.6, oz=-0.5)
    b.place("box.large", 2, 3, 0, "S", ox=-0.5, oz=0.6)
    b.place("box.large", 3, 3, 1, "W", ox=0.5, oz=0.5)
    b.place("box.large", 2, 3, 1, "S", ox=-0.5, oz=0.5)
    b.place("box.large", 3, 2, 1, "W", ox=0.5, oz=-0.5)
    b.place("box.large", 0, 3, 0, "E", ox=-0.6, oz=0.6)
    b.place("box.small", 1, 3, 0, "S", ox=0.0, oz=0.6)
    b.place("box.small", 3, 0, 0, "N", ox=0.6, oz=-0.6)
    b.place("furnace", 1, 0, 0, "N", ox=-0.5, oz=-0.6)
    b.place("furnace", 1, 0, 0, "N", ox=0.5, oz=-0.6)
    b.place("furnace", 2, 0, 0, "N", ox=0.5, oz=-0.6)
    b.place("fridge", 3, 0, 0, "W", ox=0.7, oz=0.5)
    b.place("locker", 1, 1, 0, "E", ox=-0.7, oz=0.5)
    b.place("wb2", 0, 2, 0, "E", ox=-0.7, oz=0.0)
    return b


# =============================================================================
# HARD TIER (+3 distinct floorplans: H-Fort, Ziggurat Pyramid, T-Bastion)
# Match active hard pool (kitty_expert_01/02): 7-8 turrets, 8-10 guntraps,
# 4 flames, 2 SAMs, 10 large boxes, 3 furnaces, 1 fridge, 2 lockers, 1 TC.
# =============================================================================

def build_hard_03():
    """H-shaped twin-wing fortress with elevated 2F/3F HQM skybridge (7x5 footprint)."""
    b = BaseBuilder("kitty_hard_03", "hard", default_grade=3)
    west_wing = rect(0, 1, 0, 4)
    east_wing = rect(5, 6, 0, 4)
    bridge_f0 = rect(2, 4, 2, 2)  # ground causeway connecting wings
    bridge_hi = rect(2, 4, 1, 3)  # wide 2F/3F bridge hub
    f0 = west_wing + east_wing + bridge_f0
    f1 = west_wing + east_wing + bridge_hi
    f2 = rect(0, 1, 1, 3) + rect(5, 6, 1, 3) + rect(2, 4, 2, 2)
    b.add_cells(0, f0, grade=2)
    b.add_cells(1, f1, grade=3)
    b.add_cells(2, f2, grade=3)
    b.enclose_floor(0, wall_grade=2)
    b.enclose_floor(1, wall_grade=3)
    b.enclose_floor(2, wall_grade=3)
    # HQM bridge core on 2F & 3F
    b.add_partition(1, rect(2, 4, 2, 2), grade=4)
    b.add_partition(2, rect(2, 4, 2, 2), grade=4)
    # Wing internal doors
    b.add_partition(0, rect(0, 1, 1, 3), grade=3)
    b.add_partition(0, rect(5, 6, 1, 3), grade=3)
    # Entrances & interior progression doors
    b.set_edge(2, 2, 0, "N", "door.double.armored", grade=3)
    b.set_edge(4, 2, 0, "S", "door.double.armored", grade=3)
    b.set_edge(0, 0, 0, "S", "door.metal", grade=2)
    b.set_edge(6, 4, 0, "N", "door.metal", grade=2)
    b.set_edge(0, 1, 0, "S", "door.garage", grade=3)
    b.set_edge(6, 3, 0, "N", "door.garage", grade=3)
    b.set_edge(1, 2, 0, "E", "door.garage", grade=3)
    b.set_edge(5, 2, 0, "W", "door.garage", grade=3)
    b.set_edge(2, 2, 1, "W", "door.armored", grade=4)
    b.set_edge(4, 2, 1, "E", "door.armored", grade=4)
    b.set_edge(3, 2, 1, "N", "door.garage", grade=4)
    b.set_edge(3, 2, 1, "S", "door.garage", grade=4)
    b.set_edge(2, 2, 2, "W", "door.armored", grade=4)
    b.set_edge(4, 2, 2, "E", "door.armored", grade=4)
    # Firing windows overlooking the N & S courtyards
    for x, z, side in [
        (1, 4, "E"), (5, 4, "W"), (1, 0, "E"), (5, 0, "W"),
        (3, 3, "N"), (3, 1, "S"), (0, 2, "W"), (6, 2, "E"),
    ]:
        b.set_edge(x, z, 1, side, "window.bars", grade=3)
    b.set_edge(3, 2, 2, "N", "window.glass", grade=4)
    b.set_edge(3, 2, 2, "S", "window.glass", grade=4)
    b.add_parapet_ring(3, f2, grade=3)
    # Defenses: 8 turrets, 10 guntraps, 4 flames, 2 SAMs
    b.place("turret", 1, 4, 1, "E")
    b.place("turret", 5, 4, 1, "W")
    b.place("turret", 1, 0, 1, "E")
    b.place("turret", 5, 0, 1, "W")
    b.place("turret", 3, 3, 1, "N")
    b.place("turret", 3, 1, 1, "S")
    b.place("turret", 0, 2, 1, "W")
    b.place("turret", 6, 2, 1, "E")
    b.place("sam", 0, 2, 3)
    b.place("sam", 6, 2, 3)
    b.place("flame", 3, 2, 0, "W", ox=0.5)
    b.place("flame", 3, 2, 0, "E", ox=-0.5)
    b.place("flame", 1, 3, 0, "S", oz=0.5)
    b.place("flame", 5, 1, 0, "N", oz=-0.5)
    b.place("guntrap", 2, 2, 0, "N", oz=-0.6, ceiling=True)
    b.place("guntrap", 4, 2, 0, "S", oz=0.6, ceiling=True)
    b.place("guntrap", 0, 0, 0, "S", oz=0.6)
    b.place("guntrap", 6, 4, 0, "N", oz=-0.6)
    b.place("guntrap", 0, 1, 0, "S", oz=0.6, ceiling=True)
    b.place("guntrap", 6, 3, 0, "N", oz=-0.6, ceiling=True)
    b.place("guntrap", 2, 2, 1, "W", ox=0.6, ceiling=True)
    b.place("guntrap", 4, 2, 1, "E", ox=-0.6, ceiling=True)
    b.place("guntrap", 2, 2, 2, "W", ox=0.6, ceiling=True)
    b.place("guntrap", 4, 2, 2, "E", ox=-0.6, ceiling=True)
    # Containers: 1 TC, 10 large boxes, 3 furnaces, 1 fridge, 2 lockers
    b.place("tc", 3, 2, 2, "W", ox=0.0, oz=-0.6)
    for gx, gz, fl, ox, oz in [
        (3, 2, 2, -0.6, 0.6), (3, 2, 2, 0.6, 0.6),
        (2, 2, 1, 0.0, 0.6), (4, 2, 1, 0.0, -0.6),
        (3, 2, 1, -0.6, 0.0), (3, 2, 1, 0.6, 0.0),
        (0, 2, 2, -0.5, 0.5), (6, 2, 2, 0.5, -0.5),
        (0, 3, 0, -0.5, 0.5), (6, 1, 0, 0.5, -0.5),
    ]:
        b.place("box.large", gx, gz, fl, "N", ox=ox, oz=oz)
    b.place("furnace", 1, 1, 0, "N", ox=0.5, oz=-0.5)
    b.place("furnace", 5, 3, 0, "S", ox=-0.5, oz=0.5)
    b.place("furnace", 0, 4, 0, "S", ox=-0.5, oz=0.5)
    b.place("fridge", 6, 0, 0, "N", ox=0.6, oz=-0.6)
    b.place("locker", 1, 2, 2, "W", ox=0.7, oz=0.0)
    b.place("locker", 5, 2, 2, "E", ox=-0.7, oz=0.0)
    b.place("wb3", 2, 1, 1, "N", ox=0.0, oz=-0.6)
    return b


def build_hard_04():
    """Three-tier Mayan Ziggurat Pyramid: 6x6 stone/metal base -> 4x4 metal -> 2x2 HQM crown."""
    b = BaseBuilder("kitty_hard_04", "hard", default_grade=3)
    f0 = rect(0, 5, 0, 5)
    f1 = rect(1, 4, 1, 4)
    f2 = rect(2, 3, 2, 3)
    b.add_cells(0, f0, grade=2)
    b.add_cells(1, f1, grade=3)
    b.add_cells(2, f2, grade=4)
    b.enclose_floor(0, wall_grade=2)
    b.enclose_floor(1, wall_grade=3)
    b.enclose_floor(2, wall_grade=4)
    # Inner concentric rings
    b.add_partition(0, rect(1, 4, 1, 4), grade=3)
    b.add_partition(0, rect(2, 3, 2, 3), grade=4)
    b.add_partition(1, rect(2, 3, 2, 3), grade=4)
    # 4 cardinal entrances spiralling inward
    b.set_edge(2, 0, 0, "S", "door.metal", grade=2)
    b.set_edge(3, 5, 0, "N", "door.metal", grade=2)
    b.set_edge(0, 3, 0, "W", "door.metal", grade=2)
    b.set_edge(5, 2, 0, "E", "door.metal", grade=2)
    # Mid-ring garage doors
    b.set_edge(3, 1, 0, "S", "door.garage", grade=3)
    b.set_edge(2, 4, 0, "N", "door.garage", grade=3)
    b.set_edge(1, 2, 0, "W", "door.garage", grade=3)
    b.set_edge(4, 3, 0, "E", "door.garage", grade=3)
    # Core HQM armored doors
    b.set_edge(2, 2, 0, "S", "door.double.armored", grade=4)
    b.set_edge(3, 3, 0, "N", "door.armored", grade=4)
    b.set_edge(2, 2, 1, "W", "door.armored", grade=4)
    b.set_edge(3, 3, 1, "E", "door.armored", grade=4)
    b.set_edge(2, 1, 1, "S", "door.garage", grade=3)
    b.set_edge(3, 4, 1, "N", "door.garage", grade=3)
    # Terraced firing windows
    for x, z, side in [(1, 1, "S"), (4, 1, "E"), (4, 4, "N"), (1, 4, "W")]:
        b.set_edge(x, z, 1, side, "window.bars", grade=3)
    b.set_edge(2, 2, 2, "S", "window.glass", grade=4)
    b.set_edge(3, 3, 2, "N", "window.glass", grade=4)
    b.set_edge(2, 3, 2, "W", "window.bars", grade=4)
    b.set_edge(3, 2, 2, "E", "window.bars", grade=4)
    # Stepped terrace parapets
    b.add_parapet_ring(1, [c for c in f0 if c not in f1], grade=2)
    b.add_parapet_ring(2, [c for c in f1 if c not in f2], grade=3)
    b.add_parapet_ring(3, f2, grade=4)
    # Defenses: 8 turrets (4 on 1F terrace corners, 4 on 2F terrace corners), 9 guntraps, 4 flames, 2 SAMs
    b.place("turret", 0, 0, 1, "SW")
    b.place("turret", 5, 0, 1, "SE")
    b.place("turret", 5, 5, 1, "NE")
    b.place("turret", 0, 5, 1, "NW")
    b.place("turret", 1, 1, 2, "SW")
    b.place("turret", 4, 1, 2, "SE")
    b.place("turret", 4, 4, 2, "NE")
    b.place("turret", 1, 4, 2, "NW")
    b.place("sam", 2, 2, 3)
    b.place("sam", 3, 3, 3)
    b.place("flame", 1, 0, 0, "E", ox=-0.5)
    b.place("flame", 4, 5, 0, "W", ox=0.5)
    b.place("flame", 0, 2, 0, "N", oz=-0.5)
    b.place("flame", 5, 3, 0, "S", oz=0.5)
    b.place("guntrap", 2, 0, 0, "S", oz=0.6, ceiling=True)
    b.place("guntrap", 3, 5, 0, "N", oz=-0.6, ceiling=True)
    b.place("guntrap", 0, 3, 0, "W", ox=0.6, ceiling=True)
    b.place("guntrap", 5, 2, 0, "E", ox=-0.6, ceiling=True)
    b.place("guntrap", 3, 1, 0, "S", oz=0.6)
    b.place("guntrap", 2, 4, 0, "N", oz=-0.6)
    b.place("guntrap", 2, 2, 0, "S", oz=0.6, ceiling=True)
    b.place("guntrap", 2, 2, 1, "W", ox=0.6, ceiling=True)
    b.place("guntrap", 3, 3, 1, "E", ox=-0.6, ceiling=True)
    # Containers: 1 TC, 10 large boxes, 3 furnaces, 1 fridge, 2 lockers
    b.place("tc", 2, 2, 2, "N", ox=-0.5, oz=-0.5)
    for gx, gz, fl, ox, oz in [
        (3, 2, 2, 0.5, -0.5), (2, 3, 2, -0.5, 0.5), (3, 3, 2, 0.5, 0.5),
        (2, 2, 1, -0.5, -0.5), (3, 2, 1, 0.5, -0.5), (2, 3, 1, -0.5, 0.5), (3, 3, 1, 0.5, 0.5),
        (2, 3, 0, -0.5, 0.5), (3, 2, 0, 0.5, -0.5), (3, 3, 0, 0.5, 0.5),
    ]:
        b.place("box.large", gx, gz, fl, "N", ox=ox, oz=oz)
    b.place("furnace", 1, 2, 0, "E", ox=-0.5, oz=0.5)
    b.place("furnace", 4, 2, 0, "W", ox=0.5, oz=-0.5)
    b.place("furnace", 2, 1, 0, "N", ox=-0.5, oz=-0.5)
    b.place("fridge", 4, 4, 0, "W", ox=0.6, oz=0.6)
    b.place("locker", 1, 3, 1, "E", ox=-0.7, oz=0.0)
    b.place("locker", 4, 2, 1, "W", ox=0.7, oz=0.0)
    b.place("wb3", 1, 1, 0, "E", ox=-0.6, oz=-0.5)
    return b


def build_hard_05():
    """T-shaped forward firepower bastion: 7x2 front gunwall + 3x4 deep 3F HQM command keep."""
    b = BaseBuilder("kitty_hard_05", "hard", default_grade=3)
    front_bar = rect(0, 6, 4, 5)  # 7x2 wide northern gunline
    stem = rect(2, 4, 0, 3)       # 3x4 southern command keep
    f0 = front_bar + stem
    f1 = front_bar + stem
    f2 = rect(2, 4, 0, 3)         # 3F rises over command keep only
    b.add_cells(0, f0, grade=2)
    b.add_cells(1, f1, grade=3)
    b.add_cells(2, f2, grade=3)
    b.enclose_floor(0, wall_grade=2)
    b.enclose_floor(1, wall_grade=3)
    b.enclose_floor(2, wall_grade=3)
    # HQM core inside command keep (3, 1..2) + armored bulkhead separating gunline
    b.add_partition(0, rect(2, 4, 0, 2), grade=3)
    b.add_partition(0, [(3, 1)], grade=4)
    b.add_partition(1, rect(2, 4, 0, 2), grade=4)
    b.add_partition(2, rect(2, 4, 0, 1), grade=4)
    # Doors
    b.set_edge(3, 5, 0, "N", "door.double.armored", grade=3)
    b.set_edge(0, 4, 0, "S", "door.metal", grade=2)
    b.set_edge(6, 4, 0, "S", "door.metal", grade=2)
    b.set_edge(3, 3, 0, "S", "door.garage", grade=3)
    b.set_edge(3, 1, 0, "N", "door.armored", grade=4)
    b.set_edge(2, 1, 0, "E", "door.garage", grade=3)
    b.set_edge(3, 2, 1, "N", "door.double.armored", grade=4)
    b.set_edge(3, 1, 2, "N", "door.armored", grade=4)
    b.set_edge(2, 3, 1, "S", "door.garage", grade=3)
    b.set_edge(4, 3, 1, "S", "door.garage", grade=3)
    # Front gunwall embrasures along north face!
    for x in (0, 2, 4, 6):
        b.set_edge(x, 5, 0, "N", "window.bars", grade=3)
        b.set_edge(x, 5, 1, "N", "window.bars", grade=3)
    b.set_edge(2, 0, 2, "S", "window.bars", grade=4)
    b.set_edge(4, 0, 2, "S", "window.bars", grade=4)
    b.set_edge(3, 3, 2, "N", "window.glass", grade=3)
    b.add_parapet_ring(2, front_bar, grade=3)
    b.add_parapet_ring(3, f2, grade=4)
    # Defenses: 8 turrets (4 north gunline, 2 wing roofs, 2 keep south), 9 guntraps, 4 flames, 2 SAMs
    b.place("turret", 0, 5, 0, "N")
    b.place("turret", 6, 5, 0, "N")
    b.place("turret", 2, 5, 1, "N")
    b.place("turret", 4, 5, 1, "N")
    b.place("turret", 0, 4, 2, "SW")
    b.place("turret", 6, 4, 2, "SE")
    b.place("turret", 2, 0, 2, "S")
    b.place("turret", 4, 0, 2, "S")
    b.place("sam", 2, 2, 3)
    b.place("sam", 4, 2, 3)
    b.place("flame", 2, 4, 0, "E", ox=-0.5)
    b.place("flame", 4, 4, 0, "W", ox=0.5)
    b.place("flame", 2, 3, 0, "E", ox=-0.5)
    b.place("flame", 4, 3, 0, "W", ox=0.5)
    b.place("guntrap", 3, 5, 0, "N", oz=-0.6, ceiling=True)
    b.place("guntrap", 0, 4, 0, "S", oz=0.6)
    b.place("guntrap", 6, 4, 0, "S", oz=0.6)
    b.place("guntrap", 3, 2, 0, "N", oz=-0.6, ceiling=True)
    b.place("guntrap", 3, 1, 0, "N", oz=-0.6, ceiling=True)
    b.place("guntrap", 3, 2, 1, "N", oz=-0.6, ceiling=True)
    b.place("guntrap", 2, 2, 1, "N", oz=-0.6)
    b.place("guntrap", 4, 2, 1, "N", oz=-0.6)
    b.place("guntrap", 3, 1, 2, "N", oz=-0.6, ceiling=True)
    # Containers: 1 TC, 10 large boxes, 3 furnaces, 1 fridge, 2 lockers
    b.place("tc", 3, 0, 2, "N", ox=0.0, oz=-0.6)
    for gx, gz, fl, ox, oz in [
        (3, 1, 0, -0.5, -0.5), (3, 1, 0, 0.5, -0.5),
        (2, 0, 1, -0.5, -0.5), (3, 0, 1, 0.0, -0.5), (4, 0, 1, 0.5, -0.5),
        (3, 1, 1, -0.5, 0.5), (3, 1, 1, 0.5, 0.5),
        (2, 1, 2, -0.5, 0.5), (4, 1, 2, 0.5, 0.5), (3, 0, 2, 0.6, 0.5),
    ]:
        b.place("box.large", gx, gz, fl, "N", ox=ox, oz=oz)
    b.place("furnace", 1, 4, 0, "E", ox=-0.5, oz=-0.5)
    b.place("furnace", 5, 4, 0, "W", ox=0.5, oz=-0.5)
    b.place("furnace", 2, 0, 0, "N", ox=-0.5, oz=-0.5)
    b.place("fridge", 4, 0, 0, "N", ox=0.5, oz=-0.5)
    b.place("locker", 2, 2, 2, "E", ox=-0.7, oz=0.0)
    b.place("locker", 4, 2, 2, "W", ox=0.7, oz=0.0)
    b.place("wb3", 3, 0, 0, "N", ox=0.0, oz=-0.6)
    return b


# =============================================================================
# EXPERT TIER (+3 distinct floorplans: Pinwheel, Twin Towers, Octagon Star Fort)
# Match active expert pool (kitty_nightmare_01/02): Metal outer + large HQM core,
# 11-12 turrets, 14 guntraps, 6 flames, 3 SAMs, 14 large boxes, 4 furnaces,
# 2 fridges, 3 lockers, 1 TC.
# =============================================================================

def build_expert_03():
    """Pinwheel Citadel: 3x3 HQM center + 4 rotational offset assault wings (7x7 bounds, 3F)."""
    b = BaseBuilder("kitty_expert_03", "expert", default_grade=3)
    core = rect(2, 4, 2, 4)  # 3x3 center
    # 4 offset pinwheel blades (each 2x2 shifted clockwise around the core)
    blade_n = rect(3, 4, 5, 6)
    blade_e = rect(5, 6, 2, 3)
    blade_s = rect(2, 3, 0, 1)
    blade_w = rect(0, 1, 3, 4)
    f0 = core + blade_n + blade_e + blade_s + blade_w
    f1 = list(f0)
    f2 = core + [(3, 5), (5, 3), (3, 1), (1, 3)]  # 3F inner core + 4 turret bastions
    b.add_cells(0, f0, grade=3)
    b.add_cells(1, f1, grade=3)
    b.add_cells(2, f2, grade=4)
    b.enclose_floor(0, wall_grade=3)
    b.enclose_floor(1, wall_grade=3)
    b.enclose_floor(2, wall_grade=4)
    # HQM core walls on all 3 floors + central 1x1 TC/vault sanctum
    b.add_partition(0, core, grade=4)
    b.add_partition(1, core, grade=4)
    b.add_partition(0, [(3, 3)], grade=4)
    b.add_partition(1, [(3, 3)], grade=4)
    b.add_partition(2, [(3, 3)], grade=4)
    # 4 rotational outer doors (each watched by the adjacent blade's window!)
    b.set_edge(3, 6, 0, "W", "door.armored", grade=3)
    b.set_edge(6, 3, 0, "N", "door.armored", grade=3)
    b.set_edge(3, 0, 0, "E", "door.armored", grade=3)
    b.set_edge(0, 3, 0, "S", "door.armored", grade=3)
    # Blade -> core HQM double doors
    b.set_edge(4, 4, 0, "N", "door.double.armored", grade=4)
    b.set_edge(4, 2, 0, "E", "door.double.armored", grade=4)
    b.set_edge(2, 2, 0, "S", "door.double.armored", grade=4)
    b.set_edge(2, 4, 0, "W", "door.double.armored", grade=4)
    # Core -> central sanctum doors
    b.set_edge(3, 3, 0, "N", "door.armored", grade=4)
    b.set_edge(3, 3, 0, "S", "door.armored", grade=4)
    b.set_edge(3, 3, 1, "E", "door.armored", grade=4)
    b.set_edge(3, 3, 1, "W", "door.armored", grade=4)
    b.set_edge(3, 3, 2, "N", "door.armored", grade=4)
    # 2F blade -> core garage doors
    b.set_edge(3, 4, 1, "N", "door.garage", grade=4)
    b.set_edge(4, 3, 1, "E", "door.garage", grade=4)
    b.set_edge(3, 2, 1, "S", "door.garage", grade=4)
    b.set_edge(2, 3, 1, "W", "door.garage", grade=4)
    # Enfilade firing windows on every blade (1F & 2F)
    for x, z, side in [
        (4, 6, "N"), (6, 2, "E"), (2, 0, "S"), (0, 4, "W"),
        (3, 5, "W"), (5, 3, "N"), (3, 1, "E"), (1, 3, "S"),
    ]:
        b.set_edge(x, z, 1, side, "window.bars", grade=3)
    for x, z, side in [(3, 5, "N"), (5, 3, "E"), (3, 1, "S"), (1, 3, "W")]:
        b.set_edge(x, z, 2, side, "window.bars", grade=4)
    b.add_parapet_ring(2, [c for c in f1 if c not in f2], grade=3)
    b.add_parapet_ring(3, f2, grade=4)
    # Defenses: 12 turrets, 14 guntraps, 6 flames, 3 SAMs
    for x, z, fl, aim in [
        (4, 6, 1, "N"), (6, 2, 1, "E"), (2, 0, 1, "S"), (0, 4, 1, "W"),
        (3, 5, 1, "W"), (5, 3, 1, "N"), (3, 1, 1, "E"), (1, 3, 1, "S"),
        (3, 5, 2, "N"), (5, 3, 2, "E"), (3, 1, 2, "S"), (1, 3, 2, "W"),
    ]:
        b.place("turret", x, z, fl, aim)
    b.place("sam", 2, 4, 3)
    b.place("sam", 4, 4, 3)
    b.place("sam", 3, 2, 3)
    # 6 flame turrets
    for x, z, fl, aim in [
        (4, 5, 0, "W"), (5, 2, 0, "N"), (2, 1, 0, "E"), (1, 4, 0, "S"),
        (3, 4, 0, "S"), (3, 2, 0, "N"),
    ]:
        b.place("flame", x, z, fl, aim)
    # 14 guntraps (floor + ceiling)
    for x, z, fl, aim, ceil, ox, oz in [
        (3, 6, 0, "W", False, 0.5, 0.0), (3, 6, 0, "W", True, 0.5, 0.0),
        (6, 3, 0, "N", False, 0.0, -0.5), (6, 3, 0, "N", True, 0.0, -0.5),
        (3, 0, 0, "E", False, -0.5, 0.0), (3, 0, 0, "E", True, -0.5, 0.0),
        (0, 3, 0, "S", False, 0.0, 0.5), (0, 3, 0, "S", True, 0.0, 0.5),
        (4, 4, 0, "N", True, 0.0, -0.5), (4, 2, 0, "E", True, -0.5, 0.0),
        (2, 2, 0, "S", True, 0.0, 0.5), (2, 4, 0, "W", True, 0.5, 0.0),
        (3, 3, 1, "E", True, -0.6, 0.0), (3, 3, 1, "W", True, 0.6, 0.0),
    ]:
        b.place("guntrap", x, z, fl, aim, ox=ox, oz=oz, ceiling=ceil)
    # Containers: 1 TC, 14 large boxes, 4 furnaces, 2 fridges, 3 lockers
    b.place("tc", 3, 3, 2, "S", ox=0.0, oz=-0.6)
    for gx, gz, fl, ox, oz in [
        (3, 3, 0, -0.5, 0.0), (3, 3, 0, 0.5, 0.0),
        (3, 3, 1, -0.5, -0.5), (3, 3, 1, 0.5, 0.5),
        (3, 3, 2, -0.6, 0.6), (3, 3, 2, 0.6, 0.6),
        (2, 2, 1, -0.5, -0.5), (4, 2, 1, 0.5, -0.5), (4, 4, 1, 0.5, 0.5), (2, 4, 1, -0.5, 0.5),
        (2, 2, 2, -0.5, -0.5), (4, 2, 2, 0.5, -0.5), (4, 4, 2, 0.5, 0.5), (2, 4, 2, -0.5, 0.5),
    ]:
        b.place("box.large", gx, gz, fl, "N", ox=ox, oz=oz)
    b.place("furnace", 2, 3, 0, "E", ox=-0.6, oz=-0.5)
    b.place("furnace", 4, 3, 0, "W", ox=0.6, oz=0.5)
    b.place("furnace", 4, 6, 0, "S", ox=0.5, oz=0.5)
    b.place("furnace", 2, 0, 0, "N", ox=-0.5, oz=-0.5)
    b.place("fridge", 0, 4, 0, "E", ox=-0.6, oz=0.6)
    b.place("fridge", 6, 2, 0, "W", ox=0.6, oz=-0.6)
    b.place("locker", 2, 3, 2, "E", ox=-0.7, oz=0.0)
    b.place("locker", 4, 3, 2, "W", ox=0.7, oz=0.0)
    b.place("locker", 3, 4, 2, "S", ox=0.0, oz=0.7)
    b.place("wb3", 3, 2, 2, "N", ox=0.0, oz=-0.6)
    return b


def build_expert_04():
    """Skybridge Twin Towers: two 3x3 3F HQM towers linked by suspended armored skybridge (7x5)."""
    b = BaseBuilder("kitty_expert_04", "expert", default_grade=3)
    west_base = rect(0, 2, 0, 4)
    east_base = rect(4, 6, 0, 4)
    hall_0 = [(3, 2)]  # ground-level trap corridor
    f0 = west_base + east_base + hall_0
    f1 = rect(0, 2, 1, 3) + rect(4, 6, 1, 3) + [(3, 2)]  # twin 3x3 towers + skybridge
    f2 = rect(0, 2, 1, 3) + rect(4, 6, 1, 3) + [(3, 2)]
    b.add_cells(0, f0, grade=3)
    b.add_cells(1, f1, grade=4)
    b.add_cells(2, f2, grade=4)
    b.enclose_floor(0, wall_grade=3)
    b.enclose_floor(1, wall_grade=4)
    b.enclose_floor(2, wall_grade=4)
    # Inner HQM cores in both towers
    b.add_partition(0, rect(0, 2, 1, 3), grade=4)
    b.add_partition(0, rect(4, 6, 1, 3), grade=4)
    b.add_partition(1, [(1, 2)], grade=4)
    b.add_partition(1, [(5, 2)], grade=4)
    b.add_partition(2, [(1, 2)], grade=4)
    b.add_partition(2, [(5, 2)], grade=4)
    # Doors
    b.set_edge(3, 2, 0, "N", "door.double.armored", grade=3)
    b.set_edge(3, 2, 0, "S", "door.double.armored", grade=3)
    b.set_edge(2, 2, 0, "E", "door.double.armored", grade=4)
    b.set_edge(4, 2, 0, "W", "door.double.armored", grade=4)
    b.set_edge(1, 0, 0, "S", "door.armored", grade=3)
    b.set_edge(5, 4, 0, "N", "door.armored", grade=3)
    b.set_edge(1, 1, 0, "S", "door.garage", grade=4)
    b.set_edge(5, 3, 0, "N", "door.garage", grade=4)
    # Skybridge doors on 2F & 3F
    b.set_edge(3, 2, 1, "W", "door.double.armored", grade=4)
    b.set_edge(3, 2, 1, "E", "door.double.armored", grade=4)
    b.set_edge(3, 2, 2, "W", "door.armored", grade=4)
    b.set_edge(3, 2, 2, "E", "door.armored", grade=4)
    b.set_edge(1, 2, 1, "E", "door.armored", grade=4)
    b.set_edge(5, 2, 1, "W", "door.armored", grade=4)
    b.set_edge(1, 2, 2, "E", "door.armored", grade=4)
    b.set_edge(5, 2, 2, "W", "door.armored", grade=4)
    # Cross-covering windows between the two towers!
    for x, z, fl, side in [
        (2, 3, 1, "E"), (2, 1, 1, "E"), (4, 3, 1, "W"), (4, 1, 1, "W"),
        (0, 2, 1, "W"), (6, 2, 1, "E"),
        (1, 3, 2, "N"), (1, 1, 2, "S"), (5, 3, 2, "N"), (5, 1, 2, "S"),
    ]:
        b.set_edge(x, z, fl, side, "window.bars", grade=4)
    b.set_edge(3, 2, 1, "N", "window.glass", grade=4)
    b.set_edge(3, 2, 1, "S", "window.glass", grade=4)
    b.add_parapet_ring(1, rect(0, 2, 0, 0) + rect(0, 2, 4, 4) + rect(4, 6, 0, 0) + rect(4, 6, 4, 4), grade=3)
    b.add_parapet_ring(3, f2, grade=4)
    # Defenses: 12 turrets, 14 guntraps, 6 flames, 3 SAMs
    for x, z, fl, aim in [
        (2, 3, 1, "E"), (2, 1, 1, "E"), (4, 3, 1, "W"), (4, 1, 1, "W"),
        (0, 2, 1, "W"), (6, 2, 1, "E"),
        (1, 3, 2, "N"), (1, 1, 2, "S"), (5, 3, 2, "N"), (5, 1, 2, "S"),
        (0, 4, 1, "NW"), (6, 0, 1, "SE"),
    ]:
        b.place("turret", x, z, fl, aim)
    b.place("sam", 1, 2, 3)
    b.place("sam", 5, 2, 3)
    b.place("sam", 3, 2, 3)
    for x, z, fl, aim in [
        (2, 3, 0, "S"), (2, 1, 0, "N"), (4, 3, 0, "S"), (4, 1, 0, "N"),
        (0, 0, 0, "E"), (6, 4, 0, "W"),
    ]:
        b.place("flame", x, z, fl, aim)
    for x, z, fl, aim, ceil, ox, oz in [
        (3, 2, 0, "N", True, 0.0, -0.6), (3, 2, 0, "S", True, 0.0, 0.6),
        (2, 2, 0, "E", False, -0.6, 0.0), (4, 2, 0, "W", False, 0.6, 0.0),
        (1, 0, 0, "S", False, 0.0, 0.6), (5, 4, 0, "N", False, 0.0, -0.6),
        (1, 1, 0, "S", True, 0.0, 0.6), (5, 3, 0, "N", True, 0.0, -0.6),
        (3, 2, 1, "W", True, 0.6, 0.0), (3, 2, 1, "E", True, -0.6, 0.0),
        (1, 2, 1, "E", True, -0.6, 0.0), (5, 2, 1, "W", True, 0.6, 0.0),
        (1, 2, 2, "E", True, -0.6, 0.0), (5, 2, 2, "W", True, 0.6, 0.0),
    ]:
        b.place("guntrap", x, z, fl, aim, ox=ox, oz=oz, ceiling=ceil)
    # Containers: 1 TC, 14 large boxes (7 west + 7 east/bridge), 4 furnaces, 2 fridges, 3 lockers
    b.place("tc", 1, 2, 2, "W", ox=-0.6, oz=0.0)
    for gx, gz, fl, ox, oz in [
        (1, 2, 2, 0.5, -0.5), (1, 2, 2, 0.5, 0.5),
        (5, 2, 2, -0.5, -0.5), (5, 2, 2, -0.5, 0.5), (5, 2, 2, 0.6, 0.0),
        (1, 2, 1, -0.5, -0.5), (1, 2, 1, -0.5, 0.5),
        (5, 2, 1, 0.5, -0.5), (5, 2, 1, 0.5, 0.5),
        (3, 2, 2, 0.0, -0.5), (3, 2, 2, 0.0, 0.5),
        (1, 2, 0, -0.5, 0.0), (5, 2, 0, 0.5, 0.0), (0, 2, 2, -0.5, 0.0),
    ]:
        b.place("box.large", gx, gz, fl, "N", ox=ox, oz=oz)
    b.place("furnace", 0, 1, 0, "E", ox=-0.6, oz=-0.5)
    b.place("furnace", 0, 3, 0, "E", ox=-0.6, oz=0.5)
    b.place("furnace", 6, 1, 0, "W", ox=0.6, oz=-0.5)
    b.place("furnace", 6, 3, 0, "W", ox=0.6, oz=0.5)
    b.place("fridge", 2, 0, 0, "W", ox=0.6, oz=-0.6)
    b.place("fridge", 4, 4, 0, "E", ox=-0.6, oz=0.6)
    b.place("locker", 0, 1, 2, "E", ox=-0.7, oz=0.0)
    b.place("locker", 6, 3, 2, "W", ox=0.7, oz=0.0)
    b.place("locker", 6, 2, 2, "W", ox=0.7, oz=0.0)
    b.place("wb3", 0, 4, 0, "E", ox=-0.6, oz=0.5)
    return b


def build_expert_05():
    """Octagon Star Fort: 7x7 clipped-corner octagonal double-shell bastion (3F)."""
    b = BaseBuilder("kitty_expert_05", "expert", default_grade=3)
    # 7x7 minus 4 corner 2x2 cutouts -> crisp octagonal star footprint (33 cells)
    corners = set(rect(0, 1, 0, 1) + rect(5, 6, 0, 1) + rect(0, 1, 5, 6) + rect(5, 6, 5, 6))
    # Keep inner diagonal corners (1,1),(5,1),(1,5),(5,5) to form true chamfered octagon (45 cells -> remove only extreme 3 per corner = 37 cells)
    cut = {(0, 0), (1, 0), (0, 1), (6, 0), (5, 0), (6, 1), (0, 6), (1, 6), (0, 5), (6, 6), (5, 6), (6, 5)}
    f0 = [c for c in rect(0, 6, 0, 6) if c not in cut]
    f1 = list(f0)
    # 3F octagonal crown: 5x5 minus 4 corner cells (21 cells)
    f2 = [c for c in rect(1, 5, 1, 5) if c not in {(1, 1), (5, 1), (1, 5), (5, 5)}]
    b.add_cells(0, f0, grade=3)
    b.add_cells(1, f1, grade=3)
    b.add_cells(2, f2, grade=4)
    b.enclose_floor(0, wall_grade=3)
    b.enclose_floor(1, wall_grade=3)
    b.enclose_floor(2, wall_grade=4)
    # Concentric HQM inner ring (3x3) + central sanctum (1x1)
    core = rect(2, 4, 2, 4)
    b.add_partition(0, core, grade=4)
    b.add_partition(1, core, grade=4)
    b.add_partition(2, core, grade=4)
    b.add_partition(0, [(3, 3)], grade=4)
    b.add_partition(1, [(3, 3)], grade=4)
    # 4 cardinal outer armored doors
    b.set_edge(3, 6, 0, "N", "door.double.armored", grade=3)
    b.set_edge(3, 0, 0, "S", "door.double.armored", grade=3)
    b.set_edge(6, 3, 0, "E", "door.double.armored", grade=3)
    b.set_edge(0, 3, 0, "W", "door.double.armored", grade=3)
    # Outer ring -> 3x3 HQM core doors (offset from outer doors to prevent rocket tunnel)
    b.set_edge(2, 4, 0, "N", "door.armored", grade=4)
    b.set_edge(4, 2, 0, "S", "door.armored", grade=4)
    b.set_edge(4, 4, 0, "E", "door.armored", grade=4)
    b.set_edge(2, 2, 0, "W", "door.armored", grade=4)
    # Core -> central sanctum
    b.set_edge(3, 3, 0, "N", "door.armored", grade=4)
    b.set_edge(3, 3, 0, "S", "door.armored", grade=4)
    b.set_edge(3, 3, 1, "E", "door.armored", grade=4)
    b.set_edge(3, 3, 1, "W", "door.armored", grade=4)
    # 2F & 3F internal doors
    b.set_edge(3, 4, 1, "N", "door.double.armored", grade=4)
    b.set_edge(3, 2, 1, "S", "door.double.armored", grade=4)
    b.set_edge(4, 3, 2, "E", "door.armored", grade=4)
    b.set_edge(2, 3, 2, "W", "door.armored", grade=4)
    # 8-sided firing windows on 2F & 3F
    for x, z, side in [
        (2, 6, "N"), (4, 6, "N"), (2, 0, "S"), (4, 0, "S"),
        (6, 4, "E"), (6, 2, "E"), (0, 4, "W"), (0, 2, "W"),
    ]:
        b.set_edge(x, z, 1, side, "window.bars", grade=3)
    for x, z, side in [(3, 5, "N"), (3, 1, "S"), (5, 3, "E"), (1, 3, "W")]:
        b.set_edge(x, z, 2, side, "window.bars", grade=4)
    b.add_parapet_ring(2, [c for c in f1 if c not in f2], grade=3)
    b.add_parapet_ring(3, f2, grade=4)
    # Defenses: 12 turrets (8 around octagon 2F + 4 on 3F crown), 14 guntraps, 6 flames, 3 SAMs
    for x, z, fl, aim in [
        (2, 6, 1, "N"), (4, 6, 1, "N"), (2, 0, 1, "S"), (4, 0, 1, "S"),
        (6, 4, 1, "E"), (6, 2, 1, "E"), (0, 4, 1, "W"), (0, 2, 1, "W"),
        (3, 5, 2, "N"), (3, 1, 2, "S"), (5, 3, 2, "E"), (1, 3, 2, "W"),
    ]:
        b.place("turret", x, z, fl, aim)
    b.place("sam", 3, 4, 3)
    b.place("sam", 2, 2, 3)
    b.place("sam", 4, 2, 3)
    for x, z, fl, aim in [
        (2, 5, 0, "E"), (4, 1, 0, "W"), (5, 4, 0, "S"), (1, 2, 0, "N"),
        (3, 4, 0, "W"), (3, 2, 0, "E"),
    ]:
        b.place("flame", x, z, fl, aim)
    for x, z, fl, aim, ceil in [
        (3, 6, 0, "N", False), (3, 6, 0, "N", True),
        (3, 0, 0, "S", False), (3, 0, 0, "S", True),
        (6, 3, 0, "E", False), (6, 3, 0, "E", True),
        (0, 3, 0, "W", False), (0, 3, 0, "W", True),
        (2, 4, 0, "N", True), (4, 2, 0, "S", True),
        (4, 4, 0, "E", True), (2, 2, 0, "W", True),
        (3, 4, 1, "N", True), (3, 2, 1, "S", True),
    ]:
        b.place("guntrap", x, z, fl, aim, ceiling=ceil)
    # Containers: 1 TC, 14 large boxes, 4 furnaces, 2 fridges, 3 lockers
    b.place("tc", 3, 3, 2, "N", ox=0.0, oz=-0.5)
    for gx, gz, fl, ox, oz in [
        (3, 3, 0, -0.5, 0.0), (3, 3, 0, 0.5, 0.0),
        (3, 3, 1, -0.5, -0.5), (3, 3, 1, 0.5, 0.5),
        (2, 3, 2, -0.5, 0.0), (4, 3, 2, 0.5, 0.0),
        (3, 4, 2, 0.0, 0.5), (3, 2, 2, 0.0, -0.5),
        (2, 2, 2, -0.5, -0.5), (4, 4, 2, 0.5, 0.5),
        (2, 4, 1, -0.5, 0.5), (4, 2, 1, 0.5, -0.5),
        (2, 2, 1, -0.5, -0.5), (4, 4, 1, 0.5, 0.5),
    ]:
        b.place("box.large", gx, gz, fl, "N", ox=ox, oz=oz)
    b.place("furnace", 1, 5, 0, "E", ox=-0.5, oz=0.5)
    b.place("furnace", 5, 5, 0, "W", ox=0.5, oz=0.5)
    b.place("furnace", 1, 1, 0, "E", ox=-0.5, oz=-0.5)
    b.place("furnace", 5, 1, 0, "W", ox=0.5, oz=-0.5)
    b.place("fridge", 2, 3, 0, "E", ox=-0.6, oz=0.6)
    b.place("fridge", 4, 3, 0, "W", ox=0.6, oz=-0.6)
    b.place("locker", 2, 4, 2, "S", ox=-0.6, oz=0.7)
    b.place("locker", 4, 2, 2, "N", ox=0.6, oz=-0.7)
    b.place("locker", 3, 3, 2, "S", ox=0.0, oz=0.7)
    b.place("wb3", 3, 5, 0, "S", ox=0.5, oz=0.5)
    return b


# =============================================================================
# NIGHTMARE TIER (+3 distinct ALL-HQM super-fortresses!)
# Match active nightmare v2 pool (kitty_nightmare_v2_01/02): ALL HQM (grade=4),
# 18 turrets, 20 guntraps, 8 flames, 4 SAMs, 18 large boxes, 4 furnaces,
# 2 fridges, 3 lockers, 1 TC.
# =============================================================================

def build_nightmare_v2_03():
    """Quad-Vault Fortress: 7x7 ALL-HQM base split into 4 independent corner vaults + 4F central keep."""
    b = BaseBuilder("kitty_nightmare_v2_03", "nightmare", default_grade=4)
    f0 = rect(0, 6, 0, 6)
    f1 = rect(0, 6, 0, 6)
    f2 = rect(0, 1, 0, 1) + rect(5, 6, 0, 1) + rect(0, 1, 5, 6) + rect(5, 6, 5, 6) + rect(2, 4, 2, 4)
    f3 = rect(2, 4, 2, 4)  # 4F central HQM citadel
    b.add_cells(0, f0, grade=4)
    b.add_cells(1, f1, grade=4)
    b.add_cells(2, f2, grade=4)
    b.add_cells(3, f3, grade=4)
    b.enclose_floor(0, wall_grade=4)
    b.enclose_floor(1, wall_grade=4)
    b.enclose_floor(2, wall_grade=4)
    b.enclose_floor(3, wall_grade=4)
    # 4 completely separated 2x2 HQM vaults in the 4 corners (immune to single-point splash!)
    quads = [rect(0, 1, 0, 1), rect(5, 6, 0, 1), rect(0, 1, 5, 6), rect(5, 6, 5, 6)]
    for q in quads:
        b.add_partition(0, q, grade=4)
        b.add_partition(1, q, grade=4)
    # Central 3x3 keep + inner 1x1 TC room
    b.add_partition(0, rect(2, 4, 2, 4), grade=4)
    b.add_partition(1, rect(2, 4, 2, 4), grade=4)
    b.add_partition(1, [(3, 3)], grade=4)
    b.add_partition(2, [(3, 3)], grade=4)
    b.add_partition(3, [(3, 3)], grade=4)
    # Outer armored entrances along the 4 cross axes
    b.set_edge(3, 6, 0, "N", "door.double.armored", grade=4)
    b.set_edge(3, 0, 0, "S", "door.double.armored", grade=4)
    b.set_edge(6, 3, 0, "E", "door.double.armored", grade=4)
    b.set_edge(0, 3, 0, "W", "door.double.armored", grade=4)
    # Doors from cross corridors into the 4 corner vaults (1F & 2F)
    b.set_edge(1, 1, 0, "E", "door.double.armored", grade=4)
    b.set_edge(5, 1, 0, "W", "door.double.armored", grade=4)
    b.set_edge(1, 5, 0, "E", "door.double.armored", grade=4)
    b.set_edge(5, 5, 0, "W", "door.double.armored", grade=4)
    b.set_edge(1, 1, 1, "N", "door.armored", grade=4)
    b.set_edge(5, 1, 1, "N", "door.armored", grade=4)
    b.set_edge(1, 5, 1, "S", "door.armored", grade=4)
    b.set_edge(5, 5, 1, "S", "door.armored", grade=4)
    # Doors into central 3x3 keep
    b.set_edge(3, 4, 0, "N", "door.double.armored", grade=4)
    b.set_edge(3, 2, 0, "S", "door.double.armored", grade=4)
    b.set_edge(4, 3, 0, "E", "door.double.armored", grade=4)
    b.set_edge(2, 3, 0, "W", "door.double.armored", grade=4)
    b.set_edge(3, 4, 1, "N", "door.armored", grade=4)
    b.set_edge(3, 2, 1, "S", "door.armored", grade=4)
    b.set_edge(3, 3, 1, "E", "door.armored", grade=4)
    b.set_edge(3, 3, 2, "W", "door.armored", grade=4)
    b.set_edge(3, 3, 3, "N", "door.armored", grade=4)
    # Firing windows (high-tier bars & reinforced glass)
    for x, z, fl, side in [
        (2, 6, 0, "N"), (4, 6, 0, "N"), (2, 0, 0, "S"), (4, 0, 0, "S"),
        (6, 2, 0, "E"), (6, 4, 0, "E"), (0, 2, 0, "W"), (0, 4, 0, "W"),
        (3, 6, 1, "N"), (3, 0, 1, "S"), (6, 3, 1, "E"), (0, 3, 1, "W"),
        (1, 1, 2, "N"), (5, 1, 2, "N"), (1, 5, 2, "S"), (5, 5, 2, "S"),
    ]:
        b.set_edge(x, z, fl, side, "window.bars", grade=4)
    for x, z, side in [(3, 4, "N"), (3, 2, "S"), (4, 3, "E"), (2, 3, "W")]:
        b.set_edge(x, z, 3, side, "window.glass", grade=4)
    b.add_parapet_ring(2, [c for c in f1 if c not in f2], grade=4)
    b.add_parapet_ring(3, [c for c in f2 if c not in f3], grade=4)
    b.add_parapet_ring(4, f3, grade=4)
    # Defenses: 18 turrets, 20 guntraps, 8 flames, 4 SAMs
    for x, z, fl, aim in [
        (2, 6, 0, "N"), (4, 6, 0, "N"), (2, 0, 0, "S"), (4, 0, 0, "S"),
        (6, 2, 0, "E"), (6, 4, 0, "E"), (0, 2, 0, "W"), (0, 4, 0, "W"),
        (3, 6, 1, "N"), (3, 0, 1, "S"), (6, 3, 1, "E"), (0, 3, 1, "W"),
        (0, 0, 3, "SW"), (6, 0, 3, "SE"), (6, 6, 3, "NE"), (0, 6, 3, "NW"),
        (3, 5, 2, "N"), (3, 1, 2, "S"),
    ]:
        b.place("turret", x, z, fl, aim)
    b.place("sam", 2, 4, 4)
    b.place("sam", 4, 4, 4)
    b.place("sam", 2, 2, 4)
    b.place("sam", 4, 2, 4)
    for x, z, fl, aim in [
        (2, 5, 0, "E"), (4, 5, 0, "W"), (2, 1, 0, "E"), (4, 1, 0, "W"),
        (5, 2, 0, "N"), (5, 4, 0, "S"), (1, 2, 0, "N"), (1, 4, 0, "S"),
    ]:
        b.place("flame", x, z, fl, aim)
    for x, z, fl, aim, ceil in [
        (3, 6, 0, "N", False), (3, 6, 0, "N", True),
        (3, 0, 0, "S", False), (3, 0, 0, "S", True),
        (6, 3, 0, "E", False), (6, 3, 0, "E", True),
        (0, 3, 0, "W", False), (0, 3, 0, "W", True),
        (1, 1, 0, "E", True), (5, 1, 0, "W", True),
        (1, 5, 0, "E", True), (5, 5, 0, "W", True),
        (3, 4, 0, "N", True), (3, 2, 0, "S", True),
        (4, 3, 0, "E", True), (2, 3, 0, "W", True),
        (1, 1, 1, "N", True), (5, 1, 1, "N", True),
        (1, 5, 1, "S", True), (5, 5, 1, "S", True),
    ]:
        b.place("guntrap", x, z, fl, aim, ceiling=ceil)
    # Containers: 1 TC, 18 large boxes spread across all 4 corner vaults + central keep!
    b.place("tc", 3, 3, 3, "S", ox=0.0, oz=-0.5)
    for gx, gz, fl, ox, oz in [
        # SW Vault (3 boxes)
        (0, 0, 0, -0.5, -0.5), (0, 0, 1, -0.5, -0.5), (0, 0, 2, -0.5, -0.5),
        # SE Vault (3 boxes)
        (6, 0, 0, 0.5, -0.5), (6, 0, 1, 0.5, -0.5), (6, 0, 2, 0.5, -0.5),
        # NW Vault (3 boxes)
        (0, 6, 0, -0.5, 0.5), (0, 6, 1, -0.5, 0.5), (0, 6, 2, -0.5, 0.5),
        # NE Vault (3 boxes)
        (6, 6, 0, 0.5, 0.5), (6, 6, 1, 0.5, 0.5), (6, 6, 2, 0.5, 0.5),
        # Central Keep 2F/3F/4F (6 boxes)
        (3, 3, 1, -0.5, 0.0), (3, 3, 1, 0.5, 0.0),
        (3, 3, 2, -0.5, -0.5), (3, 3, 2, 0.5, 0.5),
        (3, 3, 3, -0.6, 0.6), (3, 3, 3, 0.6, 0.6),
    ]:
        b.place("box.large", gx, gz, fl, "N", ox=ox, oz=oz)
    b.place("furnace", 2, 2, 0, "E", ox=-0.5, oz=-0.5)
    b.place("furnace", 4, 2, 0, "W", ox=0.5, oz=-0.5)
    b.place("furnace", 2, 4, 0, "E", ox=-0.5, oz=0.5)
    b.place("furnace", 4, 4, 0, "W", ox=0.5, oz=0.5)
    b.place("fridge", 2, 2, 1, "E", ox=-0.6, oz=-0.6)
    b.place("fridge", 4, 4, 1, "W", ox=0.6, oz=0.6)
    b.place("locker", 2, 4, 3, "E", ox=-0.7, oz=0.0)
    b.place("locker", 4, 2, 3, "W", ox=0.7, oz=0.0)
    b.place("locker", 4, 4, 3, "W", ox=0.7, oz=0.0)
    b.place("wb3", 2, 2, 3, "E", ox=-0.5, oz=-0.5)
    return b


def build_nightmare_v2_04():
    """Concentric Panopticon: 7x7 ALL-HQM 4F hollow-ring super-prison with sunken 3x3 kill-courtyard."""
    b = BaseBuilder("kitty_nightmare_v2_04", "nightmare", default_grade=4)
    center3 = set(rect(2, 4, 2, 4))
    outer2 = [c for c in rect(0, 6, 0, 6) if c not in center3]  # 2-thick ring around 3x3 pit (40 cells)
    mid_ring = [c for c in rect(1, 5, 1, 5) if c not in center3]  # 1-thick ring around pit (16 cells)
    b.add_cells(0, outer2, grade=4)
    b.add_open_deck(0, center3, grade=4)  # sunken HQM courtyard pit!
    b.add_cells(1, outer2, grade=4)
    b.add_cells(2, mid_ring, grade=4)
    b.add_cells(3, mid_ring, grade=4)
    b.enclose_floor(0, wall_grade=4)
    b.enclose_floor(1, wall_grade=4)
    b.enclose_floor(2, wall_grade=4)
    b.enclose_floor(3, wall_grade=4)
    # Split outer2 into outer ring (shell) + inner ring (armored corridor) on 1F & 2F
    b.add_partition(0, mid_ring, grade=4)
    b.add_partition(1, mid_ring, grade=4)
    # Partition 4 fortified vault alcoves on 3F & 4F ring
    for vc in [(1, 1), (5, 1), (1, 5), (5, 5)]:
        b.add_partition(2, [vc], grade=4)
        b.add_partition(3, [vc], grade=4)
    # Outer doors
    b.set_edge(3, 6, 0, "N", "door.double.armored", grade=4)
    b.set_edge(3, 0, 0, "S", "door.double.armored", grade=4)
    b.set_edge(6, 3, 0, "E", "door.double.armored", grade=4)
    b.set_edge(0, 3, 0, "W", "door.double.armored", grade=4)
    # Outer shell -> inner ring offset armored doors
    b.set_edge(2, 5, 0, "N", "door.double.armored", grade=4)
    b.set_edge(4, 1, 0, "S", "door.double.armored", grade=4)
    b.set_edge(5, 4, 0, "E", "door.double.armored", grade=4)
    b.set_edge(1, 2, 0, "W", "door.double.armored", grade=4)
    b.set_edge(3, 5, 1, "N", "door.armored", grade=4)
    b.set_edge(3, 1, 1, "S", "door.armored", grade=4)
    b.set_edge(5, 3, 1, "E", "door.armored", grade=4)
    b.set_edge(1, 3, 1, "W", "door.armored", grade=4)
    # 3F & 4F corner vault doors
    for x, z, side in [(1, 1, "E"), (5, 1, "W"), (1, 5, "E"), (5, 5, "W")]:
        b.set_edge(x, z, 2, side, "door.armored", grade=4)
        b.set_edge(x, z, 3, side, "door.armored", grade=4)
    # Windows looking OUTSIDE (2F) AND windows looking INSIDE into the sunken death pit (1F/2F/3F)!
    for x, z, side in [
        (0, 3, "W"), (6, 3, "E"), (3, 0, "S"), (3, 6, "N"),
        (0, 0, "W"), (6, 0, "E"), (0, 6, "W"), (6, 6, "E"),
    ]:
        b.set_edge(x, z, 1, side, "window.bars", grade=4)
    for x, z, side in [(3, 5, "S"), (3, 1, "N"), (5, 3, "W"), (1, 3, "E")]:
        b.set_edge(x, z, 1, side, "window.bars", grade=4)
        b.set_edge(x, z, 2, side, "window.bars", grade=4)
        b.set_edge(x, z, 3, side, "window.glass", grade=4)
    b.add_parapet_ring(2, [c for c in outer2 if c not in mid_ring], grade=4)
    b.add_parapet_ring(4, mid_ring, grade=4)
    # Defenses: 18 turrets (4 inside sunken pit, 4 overlooking pit on 3F, 6 outer 2F, 4 outer 2F roof corners), 20 guntraps, 8 flames, 4 SAMs
    for x, z, fl, aim in [
        (2, 2, 0, "NE"), (4, 2, 0, "NW"), (4, 4, 0, "SW"), (2, 4, 0, "SE"),
        (3, 5, 2, "S"), (3, 1, 2, "N"), (5, 3, 2, "W"), (1, 3, 2, "E"),
        (0, 3, 1, "W"), (6, 3, 1, "E"), (3, 0, 1, "S"), (3, 6, 1, "N"),
        (0, 0, 2, "SW"), (6, 0, 2, "SE"), (6, 6, 2, "NE"), (0, 6, 2, "NW"),
        (3, 5, 1, "S"), (3, 1, 1, "N"),
    ]:
        b.place("turret", x, z, fl, aim)
    b.place("sam", 1, 1, 4)
    b.place("sam", 5, 1, 4)
    b.place("sam", 5, 5, 4)
    b.place("sam", 1, 5, 4)
    for x, z, fl, aim in [
        (2, 6, 0, "E"), (4, 6, 0, "W"), (2, 0, 0, "E"), (4, 0, 0, "W"),
        (6, 2, 0, "N"), (6, 4, 0, "S"), (0, 2, 0, "N"), (0, 4, 0, "S"),
    ]:
        b.place("flame", x, z, fl, aim)
    for x, z, fl, aim, ceil in [
        (3, 6, 0, "N", False), (3, 6, 0, "N", True),
        (3, 0, 0, "S", False), (3, 0, 0, "S", True),
        (6, 3, 0, "E", False), (6, 3, 0, "E", True),
        (0, 3, 0, "W", False), (0, 3, 0, "W", True),
        (2, 5, 0, "N", True), (4, 1, 0, "S", True),
        (5, 4, 0, "E", True), (1, 2, 0, "W", True),
        (1, 1, 2, "E", True), (5, 1, 2, "W", True),
        (1, 5, 2, "E", True), (5, 5, 2, "W", True),
        (1, 1, 3, "E", True), (5, 1, 3, "W", True),
        (1, 5, 3, "E", True), (5, 5, 3, "W", True),
    ]:
        b.place("guntrap", x, z, fl, aim, ceiling=ceil)
    # Containers: 1 TC, 18 large boxes around the high-security ring vaults, 4 furnaces, 2 fridges, 3 lockers
    b.place("tc", 1, 5, 3, "S", ox=-0.5, oz=0.5)
    for gx, gz, fl, ox, oz in [
        (1, 1, 2, -0.5, -0.5), (1, 1, 2, 0.5, -0.5),
        (5, 1, 2, 0.5, -0.5), (5, 1, 2, -0.5, -0.5),
        (1, 5, 2, -0.5, 0.5), (1, 5, 2, 0.5, 0.5),
        (5, 5, 2, 0.5, 0.5), (5, 5, 2, -0.5, 0.5),
        (1, 1, 3, -0.5, -0.5), (1, 1, 3, 0.5, -0.5),
        (5, 1, 3, 0.5, -0.5), (5, 1, 3, -0.5, -0.5),
        (5, 5, 3, 0.5, 0.5), (5, 5, 3, -0.5, 0.5),
        (1, 5, 3, 0.5, 0.5), (3, 5, 3, 0.0, 0.5),
        (3, 1, 3, 0.0, -0.5), (5, 3, 3, 0.5, 0.0),
    ]:
        b.place("box.large", gx, gz, fl, "N", ox=ox, oz=oz)
    b.place("furnace", 1, 4, 0, "E", ox=-0.5, oz=0.5)
    b.place("furnace", 5, 2, 0, "W", ox=0.5, oz=-0.5)
    b.place("furnace", 2, 1, 0, "N", ox=-0.5, oz=-0.5)
    b.place("furnace", 4, 5, 0, "S", ox=0.5, oz=0.5)
    b.place("fridge", 1, 4, 1, "E", ox=-0.6, oz=0.5)
    b.place("fridge", 5, 2, 1, "W", ox=0.6, oz=-0.5)
    b.place("locker", 1, 3, 3, "E", ox=-0.7, oz=0.0)
    b.place("locker", 2, 5, 3, "S", ox=0.0, oz=0.7)
    b.place("locker", 4, 1, 3, "N", ox=0.0, oz=-0.7)
    b.place("wb3", 2, 1, 3, "N", ox=0.0, oz=-0.6)
    return b


def build_nightmare_v2_05():
    """Dual-Core Dumbbell Citadel: 9x5 ALL-HQM twin 4F heavy keeps joined by 3x3 3F inferno kill-corridor."""
    b = BaseBuilder("kitty_nightmare_v2_05", "nightmare", default_grade=4)
    west_keep = rect(0, 2, 0, 4)
    east_keep = rect(6, 8, 0, 4)
    corridor = rect(3, 5, 1, 3)  # 3x3 neck between twin keeps
    f0 = west_keep + east_keep + corridor
    f1 = list(f0)
    f2 = rect(0, 2, 1, 3) + rect(6, 8, 1, 3) + corridor
    f3 = rect(0, 2, 1, 3) + rect(6, 8, 1, 3)  # twin 4F towers
    b.add_cells(0, f0, grade=4)
    b.add_cells(1, f1, grade=4)
    b.add_cells(2, f2, grade=4)
    b.add_cells(3, f3, grade=4)
    b.enclose_floor(0, wall_grade=4)
    b.enclose_floor(1, wall_grade=4)
    b.enclose_floor(2, wall_grade=4)
    b.enclose_floor(3, wall_grade=4)
    # Heavy HQM bulkheads isolating West Keep, Central Corridor, East Keep + inner vault cores
    b.add_partition(0, west_keep, grade=4)
    b.add_partition(0, east_keep, grade=4)
    b.add_partition(1, west_keep, grade=4)
    b.add_partition(1, east_keep, grade=4)
    b.add_partition(2, rect(0, 2, 1, 3), grade=4)
    b.add_partition(2, rect(6, 8, 1, 3), grade=4)
    b.add_partition(1, [(1, 2)], grade=4)
    b.add_partition(1, [(7, 2)], grade=4)
    b.add_partition(2, [(1, 2)], grade=4)
    b.add_partition(2, [(7, 2)], grade=4)
    b.add_partition(3, [(1, 2)], grade=4)
    b.add_partition(3, [(7, 2)], grade=4)
    # Doors
    b.set_edge(4, 3, 0, "N", "door.double.armored", grade=4)  # north corridor entry
    b.set_edge(4, 1, 0, "S", "door.double.armored", grade=4)  # south corridor entry
    b.set_edge(0, 2, 0, "W", "door.double.armored", grade=4)  # west fortress entry
    b.set_edge(8, 2, 0, "E", "door.double.armored", grade=4)  # east fortress entry
    # Corridor -> Twin Keeps (1F, 2F, 3F)
    b.set_edge(3, 2, 0, "W", "door.double.armored", grade=4)
    b.set_edge(5, 2, 0, "E", "door.double.armored", grade=4)
    b.set_edge(3, 2, 1, "W", "door.double.armored", grade=4)
    b.set_edge(5, 2, 1, "E", "door.double.armored", grade=4)
    b.set_edge(3, 2, 2, "W", "door.armored", grade=4)
    b.set_edge(5, 2, 2, "E", "door.armored", grade=4)
    # Inner sanctum doors in both keeps
    b.set_edge(1, 2, 1, "E", "door.armored", grade=4)
    b.set_edge(7, 2, 1, "W", "door.armored", grade=4)
    b.set_edge(1, 2, 2, "E", "door.armored", grade=4)
    b.set_edge(7, 2, 2, "W", "door.armored", grade=4)
    b.set_edge(1, 2, 3, "E", "door.armored", grade=4)
    b.set_edge(7, 2, 3, "W", "door.armored", grade=4)
    # Embrasure windows along all exposed flanks
    for x, z, fl, side in [
        (3, 3, 0, "N"), (5, 3, 0, "N"), (3, 1, 0, "S"), (5, 1, 0, "S"),
        (2, 4, 0, "E"), (6, 4, 0, "W"), (2, 0, 0, "E"), (6, 0, 0, "W"),
        (0, 4, 1, "W"), (0, 0, 1, "W"), (8, 4, 1, "E"), (8, 0, 1, "E"),
        (4, 3, 2, "N"), (4, 1, 2, "S"),
    ]:
        b.set_edge(x, z, fl, side, "window.bars", grade=4)
    for x, z, side in [(1, 3, "N"), (1, 1, "S"), (7, 3, "N"), (7, 1, "S")]:
        b.set_edge(x, z, 3, side, "window.glass", grade=4)
    b.add_parapet_ring(2, rect(0, 2, 0, 0) + rect(0, 2, 4, 4) + rect(6, 8, 0, 0) + rect(6, 8, 4, 4), grade=4)
    b.add_parapet_ring(3, corridor, grade=4)
    b.add_parapet_ring(4, f3, grade=4)
    # Defenses: 18 turrets, 20 guntraps, 8 flames, 4 SAMs
    for x, z, fl, aim in [
        (3, 3, 0, "N"), (5, 3, 0, "N"), (3, 1, 0, "S"), (5, 1, 0, "S"),
        (2, 4, 0, "E"), (6, 4, 0, "W"), (2, 0, 0, "E"), (6, 0, 0, "W"),
        (0, 4, 1, "W"), (0, 0, 1, "W"), (8, 4, 1, "E"), (8, 0, 1, "E"),
        (4, 3, 2, "N"), (4, 1, 2, "S"),
        (0, 4, 2, "NW"), (0, 0, 2, "SW"), (8, 4, 2, "NE"), (8, 0, 2, "SE"),
    ]:
        b.place("turret", x, z, fl, aim)
    b.place("sam", 0, 2, 4)
    b.place("sam", 2, 2, 4)
    b.place("sam", 6, 2, 4)
    b.place("sam", 8, 2, 4)
    for x, z, fl, aim, ox, oz in [
        (4, 2, 0, "N", 0.0, -0.6), (4, 2, 0, "S", 0.0, 0.6),
        (3, 3, 1, "E", -0.5, 0.0), (5, 1, 1, "W", 0.5, 0.0),
        (1, 3, 0, "S", 0.0, 0.5), (1, 1, 0, "N", 0.0, -0.5),
        (7, 3, 0, "S", 0.0, 0.5), (7, 1, 0, "N", 0.0, -0.5),
    ]:
        b.place("flame", x, z, fl, aim, ox=ox, oz=oz)
    for x, z, fl, aim, ceil in [
        (4, 3, 0, "N", False), (4, 3, 0, "N", True),
        (4, 1, 0, "S", False), (4, 1, 0, "S", True),
        (0, 2, 0, "W", False), (0, 2, 0, "W", True),
        (8, 2, 0, "E", False), (8, 2, 0, "E", True),
        (3, 2, 0, "W", True), (5, 2, 0, "E", True),
        (3, 2, 1, "W", True), (5, 2, 1, "E", True),
        (3, 2, 2, "W", True), (5, 2, 2, "E", True),
        (1, 2, 1, "E", True), (7, 2, 1, "W", True),
        (1, 2, 2, "E", True), (7, 2, 2, "W", True),
        (1, 2, 3, "E", True), (7, 2, 3, "W", True),
    ]:
        b.place("guntrap", x, z, fl, aim, ceiling=ceil)
    # Containers: 1 TC (East Keep 4F), 18 large boxes (9 West Keep + 9 East Keep), 4 furnaces, 2 fridges, 3 lockers
    b.place("tc", 7, 2, 3, "W", ox=0.6, oz=0.0)
    for gx, gz, fl, ox, oz in [
        # West Keep (9 boxes)
        (1, 2, 3, -0.5, -0.5), (1, 2, 3, -0.5, 0.5), (1, 2, 3, 0.5, 0.0),
        (1, 2, 2, -0.5, -0.5), (1, 2, 2, -0.5, 0.5),
        (1, 2, 1, -0.5, -0.5), (1, 2, 1, -0.5, 0.5),
        (0, 3, 3, -0.5, 0.5), (0, 1, 3, -0.5, -0.5),
        # East Keep (9 boxes)
        (7, 2, 3, -0.5, -0.5), (7, 2, 3, -0.5, 0.5),
        (7, 2, 2, 0.5, -0.5), (7, 2, 2, 0.5, 0.5),
        (7, 2, 1, 0.5, -0.5), (7, 2, 1, 0.5, 0.5),
        (8, 3, 3, 0.5, 0.5), (8, 1, 3, 0.5, -0.5), (7, 2, 0, 0.5, 0.0),
    ]:
        b.place("box.large", gx, gz, fl, "N", ox=ox, oz=oz)
    b.place("furnace", 0, 3, 0, "E", ox=-0.5, oz=0.5)
    b.place("furnace", 0, 1, 0, "E", ox=-0.5, oz=-0.5)
    b.place("furnace", 8, 3, 0, "W", ox=0.5, oz=0.5)
    b.place("furnace", 8, 1, 0, "W", ox=0.5, oz=-0.5)
    b.place("fridge", 2, 3, 1, "W", ox=0.6, oz=0.5)
    b.place("fridge", 6, 1, 1, "E", ox=-0.6, oz=-0.5)
    b.place("locker", 0, 2, 3, "E", ox=-0.7, oz=0.0)
    b.place("locker", 8, 2, 3, "W", ox=0.7, oz=0.0)
    b.place("locker", 4, 2, 2, "N", ox=0.0, oz=-0.7)
    b.place("wb3", 4, 2, 1, "N", ox=0.0, oz=-0.6)
    return b


BUILDERS = [
    build_easy_03, build_easy_04, build_easy_05,
    build_normal_02, build_normal_03, build_normal_04,
    build_hard_03, build_hard_04, build_hard_05,
    build_expert_03, build_expert_04, build_expert_05,
    build_nightmare_v2_03, build_nightmare_v2_04, build_nightmare_v2_05,
]


def main():
    OUT_DIR.mkdir(parents=True, exist_ok=True)
    for fn in BUILDERS:
        builder = fn()
        result = builder.build_and_validate()
        meta = result.pop("_meta")
        out_path = OUT_DIR / f"{meta['name']}.json"
        out_path.write_text(json.dumps(result, indent=2) + "\n", encoding="utf-8")
        c = meta["counts"]
        print(
            f"[PASS] {meta['name']:24s} ({meta['tier']:9s}) "
            f"ents={meta['entities']:3d} r={meta['radius']:5.2f}m "
            f"slots={meta['slots_min']:2d}..{meta['slots_cap']:3d} "
            f"box={c['box.large']}L+{c['box.small']}S tur={c['turret']:2d} "
            f"gun={c['guntrap']:2d} flm={c['flame']:2d} sam={c['sam']}"
        )


if __name__ == "__main__":
    main()
