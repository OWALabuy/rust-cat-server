#!/usr/bin/env python3
"""Read dungeon prefab metadata offline; never load Unity or contact a server.

Optional asset inspection requires UnityPy 1.25.4. It reads the prefab scene
and streams GameManifest metadata from raw server bundles without loading
their complete data blocks or exporting meshes, textures or game code.
"""
# UnityFS header/directory handling follows UnityPy's BundleFile.read_fs (MIT),
# adapted to reject compressed data blocks and read only one bounded scene.
# https://github.com/K0lb3/UnityPy/blob/v1.25.4/UnityPy/files/BundleFile.py
# Copyright (c) 2019-2026 K0lb3
#
# Permission is hereby granted, free of charge, to any person obtaining a copy
# of this software and associated documentation files (the "Software"), to deal
# in the Software without restriction, including without limitation the rights
# to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
# copies of the Software, and to permit persons to whom the Software is
# furnished to do so, subject to the following conditions:
#
# The above copyright notice and this permission notice shall be included in all
# copies or substantial portions of the Software.
#
# THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
# IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
# FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
# AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
# LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
# OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
# SOFTWARE.
import argparse
import hashlib
import io
import json
from pathlib import Path
import struct

ROOT = Path(__file__).resolve().parents[1]
PORTAL = '/missions/portal/'
SCENE = 'BuildPlayer-AssetScene-prefabs'
MAX_NODE = 64 * 1024 * 1024


def digest(path):
    with path.open('rb') as stream:
        return hashlib.file_digest(stream, 'sha256').hexdigest()


def manifest(root):
    path = root / 'Bundles/AssetSceneManifest.json'
    data = json.loads(path.read_text())
    result = {}
    for scene in data['Scenes']:
        for asset in scene['IncludedAssets']:
            if PORTAL in asset.lower():
                key = asset.lower()
                if key in result:
                    raise ValueError(f'Duplicate manifest asset: {asset}')
                result[key] = dict(path=asset, scene=scene['Name'],
                                   auto_load=scene['AutoLoad'], can_unload=scene['CanUnload'])
    return dict(sha256=digest(path), count=len(result), assets=result)


def read_exact(stream, size):
    value = stream.read(size)
    if len(value) != size:
        raise ValueError('Truncated bundle')
    return value


def number(stream, fmt):
    return struct.unpack('>' + fmt, read_exact(stream, struct.calcsize('>' + fmt)))[0]


def cstring(stream):
    value = bytearray()
    for _ in range(4096):
        char = read_exact(stream, 1)
        if char == b'\0':
            return value.decode()
        value += char
    raise ValueError('Oversized bundle string')


def bundle_node(path, node_name):
    """Find one raw node; never decompress the complete bundle data block."""
    with path.open('rb') as stream:
        if cstring(stream) != 'UnityFS':
            raise ValueError('Expected a UnityFS dedicated-server bundle')
        version = number(stream, 'I')
        engine, revision = cstring(stream), cstring(stream)
        if version != 8:
            raise ValueError(f'Unreviewed bundle format: {version}')
        size = number(stream, 'q')
        compressed, uncompressed, flags = (number(stream, 'I') for _ in range(3))
        if size != path.stat().st_size or max(compressed, uncompressed) > MAX_NODE:
            raise ValueError('Invalid/oversized bundle directory')
        # Reviewed format: Unity 6000, combined directory, optional end/padding.
        if not revision.startswith('6000.') or flags & ~(0x3f | 0x40 | 0x80 | 0x200):
            raise ValueError('Unreviewed engine version or bundle flags')
        stream.seek((stream.tell() + 15) // 16 * 16)
        start = stream.tell()
        if flags & 0x80:
            stream.seek(size - compressed)
        raw = read_exact(stream, compressed)
        if flags & 0x80:
            stream.seek(start)
        if flags & 0x200:
            stream.seek((stream.tell() + 15) // 16 * 16)
        data_start = stream.tell()
        if flags & 0x3f in (2, 3):
            import lz4.block
            raw = lz4.block.decompress(raw, uncompressed_size=uncompressed)
        elif flags & 0x3f:
            raise ValueError('Unsupported directory compression')
        if len(raw) != uncompressed:
            raise ValueError('Invalid directory size')
        directory = io.BytesIO(raw)
        read_exact(directory, 16)
        count = number(directory, 'i')
        if count != 1:
            raise ValueError('Only the reviewed single raw data block is supported')
        raw_size, stored_size, block_flags = (number(directory, f) for f in ('I', 'I', 'H'))
        if block_flags & 0x3f or raw_size != stored_size or data_start + stored_size > size:
            raise ValueError('Compressed data block is intentionally not expanded')
        count = number(directory, 'i')
        if not 0 < count <= 1024:
            raise ValueError('Invalid node count')
        match = None
        for _ in range(count):
            offset, length, _ = (number(directory, f) for f in ('q', 'q', 'I'))
            name = cstring(directory)
            if offset < 0 or length < 0 or offset + length > raw_size:
                raise ValueError('Node outside data block')
            selected = name == node_name if node_name else name.startswith('CAB-') and '.' not in name
            if selected:
                if match is not None or (node_name == SCENE and length > MAX_NODE):
                    raise ValueError('Duplicate/oversized selected node')
                match = offset, length
        if match is None:
            raise ValueError('Selected serialized node missing')
        offset, length = match
        return data_start + offset, length, dict(engine=engine, revision=revision, node_bytes=length)


class BundleSlice(io.RawIOBase):
    """Seekable view into a raw bundle node; metadata/objects are read on demand."""
    def __init__(self, stream, offset, length):
        self.stream, self.offset, self.length, self.position = stream, offset, length, 0

    def tell(self):
        return self.position

    def readable(self):
        return True

    def seekable(self):
        return True

    def seek(self, offset, whence=0):
        position = offset if whence == 0 else self.position + offset if whence == 1 else self.length + offset
        if whence not in (0, 1, 2) or not 0 <= position <= self.length:
            raise ValueError('Seek outside bundle node')
        self.position = position
        return position

    def read(self, size=-1):
        size = self.length - self.position if size < 0 else min(size, self.length - self.position)
        self.stream.seek(self.offset + self.position)
        result = self.stream.read(size)
        self.position += len(result)
        return result


def game_manifest(root):
    from UnityPy.files import SerializedFile
    from UnityPy.streams import EndianBinaryReader
    path = root / 'Bundles/shared/content.bundle'
    offset, length, info = bundle_node(path, None)
    with path.open('rb') as stream:
        assets = SerializedFile(EndianBinaryReader(BundleSlice(stream, offset, length)))
        pointer = assets.container['assets/manifest.asset']
        if pointer.m_FileID != 0:
            raise ValueError('Unexpected external GameManifest')
        obj = assets.objects[pointer.m_PathID]
        data = obj.read_typetree()
        info['manifest_object_sha256'] = hashlib.sha256(obj.get_raw_data()).hexdigest()
    mapping = {row['guid']: row['name'] for key in ('guidPaths', 'prefabProperties') for row in data[key]}
    return mapping, dict(**info, entity_paths=[x for x in data['entities'] if PORTAL in x.lower()])


def scene_details(root, mapping=None):
    from UnityPy.files import SerializedFile
    from UnityPy.streams import EndianBinaryReader
    path = root / 'Bundles/shared/assetscenes.bundle'
    offset, length, info = bundle_node(path, SCENE)
    with path.open('rb') as stream:
        stream.seek(offset)
        raw = read_exact(stream, length)
    info.update(scene=SCENE, scene_bytes=length)
    info['scene_sha256'] = hashlib.sha256(raw).hexdigest()
    scene = SerializedFile(EndianBinaryReader(raw), name=SCENE)
    selected, group_types = set(), set()
    for index, kind in enumerate(scene.types):
        fields = {child.m_Name for child in kind.node.m_Children} if kind.node else set()
        if {'cellPrefabReferences', 'targetPortal', 'north'} & fields:
            selected.add(index)
        if {'maxPopulation', 'respawnDelayMin', 'prefabs'} <= fields:
            group_types.add(index)

    def local(pointer):
        if pointer.get('m_FileID') != 0 or not pointer.get('m_PathID'):
            return None
        return scene.objects[pointer['m_PathID']].read_typetree()

    def object_name(component):
        obj = local(component['m_GameObject'])
        return obj['m_Name'] if obj else None

    def select(data, keys):
        return {key: data[key] for key in keys if key in data}

    def resolve(value):
        if isinstance(value, dict):
            result = {key: resolve(val) for key, val in value.items()}
            if value.get('guid') and mapping is not None:
                if value['guid'] not in mapping:
                    raise ValueError('Unresolved authored prefab GUID')
                result['path'] = mapping[value['guid']]
            return result
        if isinstance(value, list):
            return [resolve(val) for val in value]
        return value

    def authored_groups(cell):
        # spawnGroups is populated by Awake, so its serialized empty array is
        # not evidence of no spawns. Walk the authored Transform subtree.
        pending = [(cell['m_GameObject'], True, True)]
        seen, groups = set(), []
        while pending:
            pointer, active, is_root = pending.pop()
            key = pointer['m_PathID']
            if key in seen:
                raise ValueError('Cycle/duplicate in cell transform tree')
            seen.add(key)
            if len(seen) > 10000:
                raise ValueError('Cell subtree exceeds inspection limit')
            game_object = local(pointer)
            if game_object is None:
                raise ValueError('External cell object needs separate review')
            # Stored prefab roots can be inactive in the asset-holder scene.
            # Report child activation relative to a newly activated root.
            active = active and (is_root or game_object['m_IsActive'])
            for entry in game_object['m_Component']:
                component = entry['component']
                if component['m_FileID'] != 0:
                    raise ValueError('External cell component needs separate review')
                obj = scene.objects[component['m_PathID']]
                if obj.type.name == 'Transform':
                    transform = obj.read_typetree()
                    for child in transform['m_Children']:
                        pending.append((local(child)['m_GameObject'], active, False))
                elif obj.type_id in group_types:
                    group = obj.read_typetree()
                    groups.append(dict(children_authored_active=bool(active), **select(group,
                        ['prefabs', 'maxPopulation', 'numToSpawnPerTickMin', 'numToSpawnPerTickMax',
                         'respawnDelayMin', 'respawnDelayMax', 'temporary', 'wantsInitialSpawn',
                         'forceInitialSpawn', 'isSpawnerActive', 'shouldBlockSpawnedEntitySaving',
                         'preventDuplicates'])))
        return groups

    roots, portals, cells = [], [], []
    for obj in scene.objects.values():
        if obj.type_id not in selected:
            continue
        data = obj.read_typetree()
        name = object_name(data)
        if 'cellPrefabReferences' in data:
            nav = local(data['monumentNavMesh'])
            radiation = local(data['exitRadiation'])
            roots.append(dict(name=name, **select(data, ['prefabID', 'enableSaving', 'networkRange',
                'bounds', 'gridResolution', 'gridSpacing', 'cellPrefabReferences', 'exitPortalPrefab']),
                navigation=select(nav or {}, ['CellCount', 'CellSize', 'Height', 'Bounds',
                    'overrideAutoBounds', 'offsetBoundsByCenterPoint', 'IgnoreTerrain', 'CustomNavMeshRoot']),
                radiation=select(radiation or {}, ['RadiationAmountOverride', 'interestLayers', 'radiationSize'])))
        elif 'targetPortal' in data and name and any(part in name.lower() for part in
                ('halloweenportalentry.', 'halloweenportalexit.', 'xmasportalentry.', 'xmasportalexit.')):
            curve = data.get('radiationCurve', {}).get('m_Curve', [])
            portals.append(dict(name=name, **select(data, ['prefabID', 'enableSaving', 'networkRange',
                'dungeonPrefab', 'isExitPortal', 'isMirrored']),
                radiation_curve=[dict(time=x['time'], value=x['value']) for x in curve]))
        elif 'north' in data:
            cells.append(dict(name=name, **select(data, ['north', 'east', 'south', 'west',
                                                       'entrance', 'hasSpawn']),
                              authored_spawn_groups=authored_groups(data)))
    if not any(x['name'].endswith('/minedungeon.prefab') for x in roots) or not cells or len(portals) != 4:
        raise ValueError('Missing expected dungeon components in serialized prefab scene')
    # Unity serializes infinity for disabled timed spawning. Emit valid JSON.
    def finite(value):
        import math
        if isinstance(value, float) and not math.isfinite(value):
            return str(value)
        if isinstance(value, dict):
            return {key: finite(val) for key, val in value.items()}
        if isinstance(value, list):
            return [finite(val) for val in value]
        return value
    return finite(resolve(dict(**info, roots=roots, portals=portals, cells=cells)))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--root', type=Path, default=ROOT)
    parser.add_argument('--baseline-root', type=Path)
    parser.add_argument('--scene', action='store_true', help='Read actual prefab components using UnityPy')
    parser.add_argument('--content', action='store_true', help='Resolve scene GUIDs and registered entities from GameManifest')
    args = parser.parse_args()
    result = dict(scope='offline metadata only; no Unity execution or client rendering')
    roots = [('current', args.root)]
    if args.baseline_root:
        roots.append(('baseline', args.baseline_root))
    for label, root in roots:
        result[label] = dict(manifest=manifest(root))
        mapping = None
        if args.content:
            mapping, result[label]['game_manifest'] = game_manifest(root)
            import gc
            gc.collect()
        if args.scene:
            result[label]['scene'] = scene_details(root, mapping)
            import gc
            gc.collect()
    if args.baseline_root:
        current = result['current']['manifest']['assets']
        baseline = result['baseline']['manifest']['assets']
        result['comparison'] = dict(added=sorted(current.keys() - baseline.keys()),
                                    removed=sorted(baseline.keys() - current.keys()))
    print(json.dumps(result, ensure_ascii=False, indent=2, allow_nan=False))


if __name__ == '__main__':
    main()
