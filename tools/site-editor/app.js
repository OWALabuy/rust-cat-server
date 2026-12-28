(function () {
  "use strict";

  const DATA = window.SITE_EDITOR_DATA || { prefabs: [], presets: [] };
  const PREFAB_BY_PATH = new Map(DATA.prefabs.map((p) => [p.prefab, p]));
  const PREFAB_BY_KEY = new Map(DATA.prefabs.map((p) => [p.key, p]));
  const HELIPAD_PREFAB = "assets/prefabs/npc/bandit/airwolf_helipad.repairable.prefab";

  const DEG = Math.PI / 180;
  const RAD = 180 / Math.PI;
  const round2 = (v) => {
    const n = Math.round(Number(v || 0) * 100) / 100;
    return Object.is(n, -0) ? 0 : n;
  };

  // Exact Unity (left-handed Y-up, Euler YXZ) <-> Three.js (right-handed Y-up, Z flipped)
  function unityPosToThree(pos) {
    return new THREE.Vector3(pos[0], pos[1], -pos[2]);
  }
  function threePosToUnity(v) {
    return [round2(v.x), round2(v.y), round2(-v.z)];
  }
  function unityRotToThreeEuler(rot) {
    return new THREE.Euler(-rot[0] * DEG, -rot[1] * DEG, rot[2] * DEG, "YXZ");
  }
  function threeQuatToUnityRot(q) {
    const e = new THREE.Euler().setFromQuaternion(q, "YXZ");
    return [round2(-e.x * RAD), round2(-e.y * RAD), round2(e.z * RAD)];
  }

  // Build closed 3D BufferGeometry from real raycasted Unity (TopY, BotY) grid
  function buildHeightfieldGeometry(grid) {
    const { xs, zs, top, bot } = grid;
    const nx = xs.length;
    const nz = zs.length;
    const positions = [];
    const pushTri = (a, b, c) => {
      // Flip Z for Three.js and reverse winding (a, c, b) to preserve outward normals
      positions.push(a[0], a[1], -a[2], c[0], c[1], -c[2], b[0], b[1], -b[2]);
    };

    const valid = (i, j) => i >= 0 && i < nx && j >= 0 && j < nz && top[i][j] !== null && bot[i][j] !== null;

    for (let i = 0; i < nx - 1; i++) {
      for (let j = 0; j < nz - 1; j++) {
        if (valid(i, j) && valid(i + 1, j) && valid(i + 1, j + 1) && valid(i, j + 1)) {
          const t00 = [xs[i], top[i][j], zs[j]];
          const t10 = [xs[i + 1], top[i + 1][j], zs[j]];
          const t11 = [xs[i + 1], top[i + 1][j + 1], zs[j + 1]];
          const t01 = [xs[i], top[i][j + 1], zs[j + 1]];
          // Top face (+Y outward in Unity: (00, 01, 11), (00, 11, 10))
          pushTri(t00, t01, t11);
          pushTri(t00, t11, t10);

          const b00 = [xs[i], bot[i][j], zs[j]];
          const b10 = [xs[i + 1], bot[i + 1][j], zs[j]];
          const b11 = [xs[i + 1], bot[i + 1][j + 1], zs[j + 1]];
          const b01 = [xs[i], bot[i][j + 1], zs[j + 1]];
          // Bottom face (-Y outward in Unity)
          pushTri(b00, b11, b01);
          pushTri(b00, b10, b11);
        }
      }
    }

    // Side skirts along boundary edges so rocks/helipads appear watertight
    const addWall = (x1, z1, ty1, by1, x2, z2, ty2, by2) => {
      const a = [x1, ty1, z1];
      const b = [x2, ty2, z2];
      const c = [x2, by2, z2];
      const d = [x1, by1, z1];
      pushTri(a, b, c);
      pushTri(a, c, d);
    };

    for (let i = 0; i < nx; i++) {
      for (let j = 0; j < nz; j++) {
        if (!valid(i, j)) continue;
        if (i + 1 < nx && valid(i + 1, j)) {
          if (!valid(i, j - 1) || !valid(i + 1, j - 1)) {
            addWall(xs[i], zs[j], top[i][j], bot[i][j], xs[i + 1], zs[j], top[i + 1][j], bot[i + 1][j]);
          }
          if (!valid(i, j + 1) || !valid(i + 1, j + 1)) {
            addWall(xs[i + 1], zs[j], top[i + 1][j], bot[i + 1][j], xs[i], zs[j], top[i][j], bot[i][j]);
          }
        }
        if (j + 1 < nz && valid(i, j + 1)) {
          if (!valid(i - 1, j) || !valid(i - 1, j + 1)) {
            addWall(xs[i], zs[j + 1], top[i][j + 1], bot[i][j + 1], xs[i], zs[j], top[i][j], bot[i][j]);
          }
          if (!valid(i + 1, j) || !valid(i + 1, j + 1)) {
            addWall(xs[i], zs[j], top[i][j], bot[i][j], xs[i], zs[j + 1], top[i][j + 1], bot[i][j + 1]);
          }
        }
      }
    }

    const geom = new THREE.BufferGeometry();
    geom.setAttribute("position", new THREE.Float32BufferAttribute(positions, 3));
    geom.computeVertexNormals();
    return geom;
  }

  const GEOM_CACHE = new Map();
  function getCachedHeightfield(spec) {
    if (!GEOM_CACHE.has(spec.prefab)) {
      GEOM_CACHE.set(spec.prefab, buildHeightfieldGeometry(spec.grid));
    }
    return GEOM_CACHE.get(spec.prefab);
  }

  function createPartVisual(spec) {
    const group = new THREE.Group();
    const baseColor = new THREE.Color(spec ? spec.color : "#999999");

    if (spec && (spec.style === "heightfield" || spec.style === "helipad") && spec.grid) {
      const geom = getCachedHeightfield(spec);
      const mat = new THREE.MeshStandardMaterial({
        color: baseColor,
        roughness: spec.style === "helipad" ? 0.65 : 0.92,
        metalness: spec.style === "helipad" ? 0.25 : 0.04,
        flatShading: true,
        side: THREE.DoubleSide
      });
      const mesh = new THREE.Mesh(geom, mat);
      mesh.castShadow = true;
      mesh.receiveShadow = true;
      mesh.userData.isMainMesh = true;
      group.add(mesh);

      if (spec.style === "helipad") {
        // Crisp buildable deck outline + H marking at Y = -0.22 (just above real -0.24 top surface)
        const deckGroup = new THREE.Group();
        deckGroup.name = "deckOverlay";
        const padMat = new THREE.MeshBasicMaterial({
          color: 0x22c55e,
          transparent: true,
          opacity: 0.14,
          side: THREE.DoubleSide,
          depthWrite: false
        });
        const pad = new THREE.Mesh(new THREE.PlaneGeometry(16.8, 19.2), padMat);
        pad.rotation.x = -Math.PI / 2;
        pad.position.set(0, -0.2, 0);
        deckGroup.add(pad);

        const borderGeom = new THREE.EdgesGeometry(new THREE.BoxGeometry(17.2, 0.08, 19.7));
        const border = new THREE.LineSegments(borderGeom, new THREE.LineBasicMaterial({ color: 0x4ade80 }));
        border.position.set(0, -0.2, 0);
        deckGroup.add(border);

        // Simple H marking
        const hMat = new THREE.MeshBasicMaterial({ color: 0xfef08a, side: THREE.DoubleSide });
        const bar1 = new THREE.Mesh(new THREE.PlaneGeometry(0.9, 6.2), hMat);
        bar1.rotation.x = -Math.PI / 2;
        bar1.position.set(-2.2, -0.17, 0);
        const bar2 = bar1.clone();
        bar2.position.set(2.2, -0.17, 0);
        const mid = new THREE.Mesh(new THREE.PlaneGeometry(4.4, 0.9), hMat);
        mid.rotation.x = -Math.PI / 2;
        mid.position.set(0, -0.17, 0);
        deckGroup.add(bar1, bar2, mid);
        group.add(deckGroup);
      }
      return group;
    }

    if (spec && spec.style === "balloon") {
      // Exact measured bounds: 16.98 x 25.84 x 16.98 (basket Y=0..3, envelope Y=7..25.6, radius ~8.4)
      const envMat = new THREE.MeshStandardMaterial({ color: baseColor, roughness: 0.72, flatShading: true });
      const env = new THREE.Mesh(new THREE.SphereGeometry(8.3, 18, 14), envMat);
      env.scale.set(1.0, 1.12, 1.0);
      env.position.set(0, 16.4, 0);
      env.userData.isMainMesh = true;
      group.add(env);

      const neck = new THREE.Mesh(new THREE.CylinderGeometry(4.8, 1.7, 5.2, 14), envMat);
      neck.position.set(0, 7.2, 0);
      group.add(neck);

      const basketMat = new THREE.MeshStandardMaterial({ color: 0x6b533b, roughness: 0.9 });
      const basket = new THREE.Mesh(new THREE.BoxGeometry(3.4, 2.2, 3.4), basketMat);
      basket.position.set(0, 1.1, 0);
      group.add(basket);

      const ropeMat = new THREE.LineBasicMaterial({ color: 0xd6c7b2 });
      [[-1.5, -1.5], [1.5, -1.5], [-1.5, 1.5], [1.5, 1.5]].forEach(([rx, rz]) => {
        const g = new THREE.BufferGeometry().setFromPoints([
          new THREE.Vector3(rx, 2.2, rz),
          new THREE.Vector3(rx * 1.1, 5.2, rz * 1.1)
        ]);
        group.add(new THREE.Line(g, ropeMat));
      });
      return group;
    }

    if (spec && spec.style === "windmill") {
      // Exact measured bounds: 10.2 x 12.09 x 10.2 (Y=0..12.08)
      const poleMat = new THREE.MeshStandardMaterial({ color: 0x5c6b7a, roughness: 0.6, metalness: 0.4 });
      const pole = new THREE.Mesh(new THREE.CylinderGeometry(0.28, 0.75, 10.8, 8), poleMat);
      pole.position.set(0, 5.4, 0);
      pole.userData.isMainMesh = true;
      group.add(pole);

      const hub = new THREE.Mesh(new THREE.BoxGeometry(0.9, 0.9, 1.4), poleMat);
      hub.position.set(0, 10.8, 0);
      group.add(hub);

      const rotor = new THREE.Group();
      rotor.name = "windmillRotor";
      rotor.position.set(0, 10.8, -0.8);
      const bladeMat = new THREE.MeshStandardMaterial({ color: baseColor, roughness: 0.45, metalness: 0.2 });
      for (let i = 0; i < 4; i++) {
        const arm = new THREE.Group();
        arm.rotation.z = (i * Math.PI) / 2;
        const blade = new THREE.Mesh(new THREE.BoxGeometry(0.55, 4.9, 0.14), bladeMat);
        blade.position.set(0, 2.6, 0);
        arm.add(blade);
        rotor.add(arm);
      }
      group.add(rotor);
      return group;
    }

    if (spec && spec.style === "lighthouse") {
      // ColMin=[-1.95,-4.73,-1.95], ColMax=[1.95,2.67,1.95]
      const bodyMat = new THREE.MeshStandardMaterial({ color: 0x64748b, roughness: 0.6, metalness: 0.35 });
      const base = new THREE.Mesh(new THREE.CylinderGeometry(1.7, 1.9, 4.8, 8), bodyMat);
      base.position.set(0, -2.3, 0);
      base.userData.isMainMesh = true;
      group.add(base);

      const glassMat = new THREE.MeshStandardMaterial({
        color: baseColor,
        emissive: 0xf59e0b,
        emissiveIntensity: 0.65,
        roughness: 0.2
      });
      const lamp = new THREE.Mesh(new THREE.CylinderGeometry(1.45, 1.45, 1.9, 10), glassMat);
      lamp.position.set(0, 1.0, 0);
      group.add(lamp);

      const cap = new THREE.Mesh(new THREE.ConeGeometry(1.85, 1.1, 8), bodyMat);
      cap.position.set(0, 2.35, 0);
      group.add(cap);
      return group;
    }

    if (spec && spec.style === "searchlight") {
      const bodyMat = new THREE.MeshStandardMaterial({ color: 0x475569, roughness: 0.5, metalness: 0.5 });
      const stand = new THREE.Mesh(new THREE.CylinderGeometry(0.18, 0.65, 1.1, 6), bodyMat);
      stand.position.set(0, 0.55, 0);
      group.add(stand);

      const head = new THREE.Mesh(new THREE.CylinderGeometry(0.42, 0.35, 0.7, 10), bodyMat);
      head.rotation.x = Math.PI / 2;
      head.position.set(0, 1.35, 0);
      head.userData.isMainMesh = true;
      group.add(head);

      const beamMat = new THREE.MeshBasicMaterial({
        color: 0xfef08a,
        transparent: true,
        opacity: 0.22,
        side: THREE.DoubleSide,
        depthWrite: false
      });
      const beam = new THREE.Mesh(new THREE.ConeGeometry(1.4, 5.2, 12, 1, true), beamMat);
      beam.rotation.x = Math.PI / 2;
      beam.position.set(0, 1.35, -2.9);
      group.add(beam);
      return group;
    }

    if (spec && (spec.style === "siren" || spec.style === "lantern")) {
      const mat = new THREE.MeshStandardMaterial({
        color: baseColor,
        emissive: baseColor,
        emissiveIntensity: 0.9,
        roughness: 0.25
      });
      const r = spec.style === "lantern" ? 0.24 : 0.28;
      const dome = new THREE.Mesh(new THREE.SphereGeometry(r, 10, 8), mat);
      dome.position.set(0, 0.25, 0);
      dome.userData.isMainMesh = true;
      group.add(dome);
      const halo = new THREE.Mesh(
        new THREE.SphereGeometry(r * 1.9, 10, 8),
        new THREE.MeshBasicMaterial({ color: baseColor, transparent: true, opacity: 0.22, depthWrite: false })
      );
      halo.position.set(0, 0.25, 0);
      group.add(halo);
      return group;
    }

    if (spec && spec.style === "barrel") {
      const barrel = new THREE.Mesh(
        new THREE.CylinderGeometry(0.38, 0.38, 1.1, 10),
        new THREE.MeshStandardMaterial({ color: 0x57534e, roughness: 0.8 })
      );
      barrel.position.set(0, 0.55, 0);
      barrel.userData.isMainMesh = true;
      const fire = new THREE.Mesh(
        new THREE.ConeGeometry(0.32, 0.55, 8),
        new THREE.MeshStandardMaterial({ color: 0xff6b2b, emissive: 0xff4500, emissiveIntensity: 0.9 })
      );
      fire.position.set(0, 1.25, 0);
      group.add(barrel, fire);
      return group;
    }

    if (spec && spec.style === "palm") {
      const h = (spec.max[1] - spec.min[1]) || 8;
      const trunk = new THREE.Mesh(
        new THREE.CylinderGeometry(0.18, 0.35, h * 0.85, 8),
        new THREE.MeshStandardMaterial({ color: 0x7c5c3b, roughness: 0.9 })
      );
      trunk.position.set(0, h * 0.42, 0);
      trunk.userData.isMainMesh = true;
      const crown = new THREE.Mesh(
        new THREE.ConeGeometry(Math.max(1.2, h * 0.22), h * 0.28, 7),
        new THREE.MeshStandardMaterial({ color: baseColor, roughness: 0.85, flatShading: true })
      );
      crown.position.set(0, h * 0.88, 0);
      group.add(trunk, crown);
      return group;
    }

    // Fallback box sized to real bounds
    const bmin = spec ? spec.min : [-1, 0, -1];
    const bmax = spec ? spec.max : [1, 2, 1];
    const sx = Math.max(0.4, bmax[0] - bmin[0]);
    const sy = Math.max(0.4, bmax[1] - bmin[1]);
    const sz = Math.max(0.4, bmax[2] - bmin[2]);
    const box = new THREE.Mesh(
      new THREE.BoxGeometry(sx, sy, sz),
      new THREE.MeshStandardMaterial({ color: baseColor, roughness: 0.7 })
    );
    box.position.set((bmin[0] + bmax[0]) * 0.5, (bmin[1] + bmax[1]) * 0.5, -(bmin[2] + bmax[2]) * 0.5);
    box.userData.isMainMesh = true;
    group.add(box);
    return group;
  }

  // Application State
  const state = {
    meta: {
      Id: "custom_sky_island",
      DisplayName: "自定义空岛",
      Category: "sky",
      FootprintRadius: 26,
      DefaultAltitudeOffset: 0,
      BeaconSkinId: "9200000000000000101",
      Enabled: true
    },
    parts: [], // { uid, Prefab, Pos:[x,y,z], Rot:[x,y,z], Grade, Skin, ForceRepaired, FreezeBalloon, PoweredLight, hidden }
    selectedUid: null,
    intrudingUids: new Set(),
    undoStack: [],
    redoStack: []
  };

  let nextUid = 1;
  const uidToObject = new Map();

  // Three.js Setup
  const canvas = document.getElementById("viewport");
  const wrap = document.getElementById("viewport-wrap");
  const renderer = new THREE.WebGLRenderer({ canvas, antialias: true });
  renderer.setPixelRatio(Math.min(window.devicePixelRatio || 1, 2));
  renderer.shadowMap.enabled = true;
  renderer.shadowMap.type = THREE.PCFSoftShadowMap;

  const scene = new THREE.Scene();
  scene.background = new THREE.Color(0x131b26);

  const camera = new THREE.PerspectiveCamera(48, 1, 0.2, 600);
  camera.position.set(36, 26, 40);

  const orbit = new THREE.OrbitControls(camera, renderer.domElement);
  orbit.enableDamping = true;
  orbit.dampingFactor = 0.08;
  orbit.target.set(0, 0, 0);

  const transform = new THREE.TransformControls(camera, renderer.domElement);
  transform.setSize(0.85);
  scene.add(transform);

  // Lights
  const hemi = new THREE.HemisphereLight(0xdbeafe, 0x334155, 0.9);
  scene.add(hemi);
  const sun = new THREE.DirectionalLight(0xfff7ed, 1.05);
  sun.position.set(40, 75, 35);
  sun.castShadow = true;
  scene.add(sun);
  const fill = new THREE.DirectionalLight(0x93c5fd, 0.35);
  fill.position.set(-40, -25, -35);
  scene.add(fill);

  // Reference helpers
  const gridHelper = new THREE.GridHelper(120, 60, 0x3b4d63, 0x1e293b);
  gridHelper.position.y = -0.25;
  scene.add(gridHelper);

  const axesHelper = new THREE.AxesHelper(6);
  scene.add(axesHelper);

  const envPlaneMat = new THREE.MeshStandardMaterial({
    color: 0x0ea5e9,
    transparent: true,
    opacity: 0.25,
    roughness: 0.3,
    side: THREE.DoubleSide
  });
  const envPlane = new THREE.Mesh(new THREE.CircleGeometry(95, 48), envPlaneMat);
  envPlane.rotation.x = -Math.PI / 2;
  envPlane.visible = false;
  scene.add(envPlane);

  const radiusRingGeom = new THREE.RingGeometry(0.985, 1.0, 72);
  const radiusRing = new THREE.Mesh(
    radiusRingGeom,
    new THREE.MeshBasicMaterial({ color: 0x38bdf8, side: THREE.DoubleSide, transparent: true, opacity: 0.65 })
  );
  radiusRing.rotation.x = -Math.PI / 2;
  radiusRing.position.y = -0.22;
  scene.add(radiusRing);

  const partsRoot = new THREE.Group();
  scene.add(partsRoot);

  // Selection wireframe helper
  let selectBox = null;
  function updateSelectionBox() {
    if (selectBox) {
      scene.remove(selectBox);
      selectBox.geometry.dispose();
      selectBox = null;
    }
    const obj = uidToObject.get(state.selectedUid);
    if (obj && obj.visible) {
      selectBox = new THREE.BoxHelper(obj, 0xf59e0b);
      scene.add(selectBox);
    }
  }

  // TransformControls interaction
  let draggingTransform = false;
  let dragSnapshot = null;
  transform.addEventListener("dragging-changed", (e) => {
    orbit.enabled = !e.value;
    draggingTransform = e.value;
    if (e.value) {
      dragSnapshot = captureSnapshot();
    } else if (dragSnapshot) {
      pushUndoSnapshot(dragSnapshot);
      dragSnapshot = null;
      syncObjectToSelectedPart();
      runDeckIntrusionCheck();
      renderPartsList();
      renderInspector();
    }
  });

  transform.addEventListener("objectChange", () => {
    syncObjectToSelectedPart();
    if (selectBox) selectBox.update();
    renderInspectorValuesOnly();
  });

  function syncObjectToSelectedPart() {
    const part = getSelectedPart();
    const obj = uidToObject.get(state.selectedUid);
    if (!part || !obj) return;
    part.Pos = threePosToUnity(obj.position);
    part.Rot = threeQuatToUnityRot(obj.quaternion);
  }

  // Undo / Redo
  function captureSnapshot() {
    return JSON.stringify({
      meta: state.meta,
      parts: state.parts,
      selectedUid: state.selectedUid
    });
  }
  function pushUndo() {
    pushUndoSnapshot(captureSnapshot());
  }
  function pushUndoSnapshot(snap) {
    state.undoStack.push(snap);
    if (state.undoStack.length > 60) state.undoStack.shift();
    state.redoStack.length = 0;
  }
  function applySnapshot(snapStr) {
    const snap = JSON.parse(snapStr);
    state.meta = snap.meta;
    state.parts = snap.parts;
    state.selectedUid = snap.selectedUid;
    rebuildScene();
    renderMeta();
    renderPartsList();
    renderInspector();
    runDeckIntrusionCheck();
  }
  function doUndo() {
    if (!state.undoStack.length) return;
    state.redoStack.push(captureSnapshot());
    applySnapshot(state.undoStack.pop());
    toast("已撤销");
  }
  function doRedo() {
    if (!state.redoStack.length) return;
    state.undoStack.push(captureSnapshot());
    applySnapshot(state.redoStack.pop());
    toast("已重做");
  }

  // Scene construction
  function rebuildScene() {
    transform.detach();
    while (partsRoot.children.length) {
      partsRoot.remove(partsRoot.children[0]);
    }
    uidToObject.clear();

    for (const part of state.parts) {
      addVisualForPart(part);
    }

    updateEnvironmentHelpers();
    selectPart(state.selectedUid, true);
  }

  function addVisualForPart(part) {
    const spec = PREFAB_BY_PATH.get(part.Prefab);
    const obj = createPartVisual(spec);
    obj.userData.partUid = part.uid;
    obj.position.copy(unityPosToThree(part.Pos));
    obj.rotation.copy(unityRotToThreeEuler(part.Rot));
    obj.visible = !part.hidden;
    partsRoot.add(obj);
    uidToObject.set(part.uid, obj);
    applyDisplayOptionsToObject(obj);
    return obj;
  }

  function applyDisplayOptionsToObject(obj) {
    const showDeck = document.getElementById("opt-deck-zone").checked;
    const deck = obj.getObjectByName("deckOverlay");
    if (deck) deck.visible = showDeck;
  }

  function updateEnvironmentHelpers() {
    const cat = state.meta.Category;
    const alt = Number(state.meta.DefaultAltitudeOffset) || 0;
    const rad = Math.max(4, Number(state.meta.FootprintRadius) || 20);
    radiusRing.scale.set(rad, rad, 1);
    radiusRing.visible = document.getElementById("opt-radius-ring").checked;

    if (cat === "sea") {
      envPlane.visible = true;
      envPlane.position.y = -0.35;
      envPlaneMat.color.setHex(0x0284c7);
      envPlaneMat.opacity = 0.28;
      gridHelper.position.y = -0.25;
      radiusRing.position.y = -0.22;
    } else if (cat === "ground") {
      envPlane.visible = true;
      envPlane.position.y = -alt;
      envPlaneMat.color.setHex(0x57534e);
      envPlaneMat.opacity = 0.32;
      gridHelper.position.y = -alt + 0.02;
      radiusRing.position.y = -alt + 0.05;
    } else {
      envPlane.visible = false;
      gridHelper.position.y = -0.25;
      radiusRing.position.y = -0.22;
    }
  }

  // Deck intrusion check (checks non-helipad geometry vertices against buildable space above every helipad)
  function runDeckIntrusionCheck() {
    state.intrudingUids.clear();
    const helipads = state.parts.filter((p) => !p.hidden && p.Prefab === HELIPAD_PREFAB);

    // Clear previous red emissive tint
    for (const [uid, obj] of uidToObject.entries()) {
      obj.traverse((c) => {
        if (c.isMesh && c.userData.isMainMesh && c.material && c.material.emissive) {
          c.material.emissive.setHex(0x000000);
        }
      });
    }

    if (helipads.length === 0) {
      const el = document.getElementById("deck-status");
      el.className = "pill note";
      el.textContent = "当前没有停机坪甲板（可从左侧「零件库」添加）";
      return;
    }

    // Precompute inverse matrices of helipads in Three.js world space
    partsRoot.updateMatrixWorld(true);
    const padInvMats = helipads.map((hp) => {
      const obj = uidToObject.get(hp.uid);
      return obj ? new THREE.Matrix4().copy(obj.matrixWorld).invert() : null;
    }).filter(Boolean);

    const tmp = new THREE.Vector3();
    for (const part of state.parts) {
      if (part.hidden || part.Prefab === HELIPAD_PREFAB) continue;
      const obj = uidToObject.get(part.uid);
      if (!obj) continue;

      let intrudes = false;
      obj.traverse((child) => {
        if (intrudes || !child.isMesh || !child.geometry) return;
        if (child.name === "deckOverlay") return;
        const posAttr = child.geometry.attributes.position;
        if (!posAttr) return;
        const step = Math.max(1, Math.floor(posAttr.count / 180));
        for (let i = 0; i < posAttr.count; i += step) {
          tmp.fromBufferAttribute(posAttr, i).applyMatrix4(child.matrixWorld);
          for (const inv of padInvMats) {
            const lp = tmp.clone().applyMatrix4(inv);
            // Helipad buildable zone in local space: X in [-8.2, 8.2], Z in [-9.4, 9.4], Y in [-0.12, 6.0]
            if (Math.abs(lp.x) < 8.2 && Math.abs(lp.z) < 9.4 && lp.y > -0.12 && lp.y < 6.0) {
              intrudes = true;
              break;
            }
          }
          if (intrudes) break;
        }
      });

      if (intrudes) {
        state.intrudingUids.add(part.uid);
        obj.traverse((c) => {
          if (c.isMesh && c.userData.isMainMesh && c.material && c.material.emissive) {
            c.material.emissive.setHex(0x661111);
          }
        });
      }
    }

    const status = document.getElementById("deck-status");
    if (state.intrudingUids.size === 0) {
      status.className = "pill ok";
      status.textContent = `甲板净空良好（${helipads.length} 块停机坪 · 0 穿模）`;
    } else {
      status.className = "pill warn";
      status.textContent = `警告：${state.intrudingUids.size} 个部件侵入停机坪可建区（已标红）`;
    }
  }

  // Selection & CRUD
  function getSelectedPart() {
    return state.parts.find((p) => p.uid === state.selectedUid) || null;
  }

  function selectPart(uid, skipRender) {
    state.selectedUid = uid;
    const obj = uidToObject.get(uid);
    if (obj && obj.visible) {
      transform.attach(obj);
    } else {
      transform.detach();
    }
    updateSelectionBox();
    if (!skipRender) {
      renderPartsList();
      renderInspector();
    }
  }

  function addNewPart(spec, posOverride, rotOverride) {
    pushUndo();
    const sel = getSelectedPart();
    let pos = posOverride ? posOverride.slice() : [0, 0, 0];
    if (!posOverride && sel) {
      pos = [round2(sel.Pos[0] + 4), round2(sel.Pos[1]), round2(sel.Pos[2])];
    } else if (!posOverride && spec.style === "balloon") {
      pos = [0, 13.5, 0];
    } else if (!posOverride && spec.category === "rock") {
      pos = [0, -2.6, 0];
    }
    const rot = rotOverride ? rotOverride.slice() : (spec.key === "rock_big" ? [180, 0, 0] : [0, 0, 0]);
    const part = {
      uid: nextUid++,
      Prefab: spec.prefab,
      Pos: pos,
      Rot: rot,
      Grade: -1,
      Skin: 0,
      ForceRepaired: !!spec.defaults.ForceRepaired,
      FreezeBalloon: !!spec.defaults.FreezeBalloon,
      PoweredLight: !!spec.defaults.PoweredLight,
      hidden: false
    };
    state.parts.push(part);
    addVisualForPart(part);
    selectPart(part.uid);
    runDeckIntrusionCheck();
    renderPartsList();
    toast(`已添加：${spec.label}`);
  }

  function deletePart(uid) {
    const idx = state.parts.findIndex((p) => p.uid === uid);
    if (idx < 0) return;
    pushUndo();
    const obj = uidToObject.get(uid);
    if (obj) {
      if (state.selectedUid === uid) transform.detach();
      partsRoot.remove(obj);
      uidToObject.delete(uid);
    }
    state.parts.splice(idx, 1);
    if (state.selectedUid === uid) {
      state.selectedUid = null;
      updateSelectionBox();
    }
    runDeckIntrusionCheck();
    renderPartsList();
    renderInspector();
  }

  function duplicateSelected(transformFn, label) {
    const src = getSelectedPart();
    if (!src) return;
    pushUndo();
    const clone = JSON.parse(JSON.stringify(src));
    clone.uid = nextUid++;
    transformFn(clone);
    state.parts.push(clone);
    addVisualForPart(clone);
    selectPart(clone.uid);
    runDeckIntrusionCheck();
    renderPartsList();
    toast(label);
  }

  // Load / Export Presets
  function loadPresetObject(preset) {
    pushUndo();
    state.meta = {
      Id: preset.Id || "custom_site",
      DisplayName: preset.DisplayName || "自定义场地",
      Category: preset.Category || "sky",
      FootprintRadius: Number(preset.FootprintRadius ?? 24),
      DefaultAltitudeOffset: Number(preset.DefaultAltitudeOffset ?? 0),
      BeaconSkinId: String(preset.BeaconSkinId ?? "9200000000000000101"),
      Enabled: preset.Enabled !== false
    };
    state.parts = (preset.Parts || []).map((p) => ({
      uid: nextUid++,
      Prefab: p.Prefab,
      Pos: [round2(p.Pos[0]), round2(p.Pos[1]), round2(p.Pos[2])],
      Rot: [round2(p.Rot[0]), round2(p.Rot[1]), round2(p.Rot[2])],
      Grade: p.Grade ?? -1,
      Skin: p.Skin ?? 0,
      ForceRepaired: !!p.ForceRepaired,
      FreezeBalloon: !!p.FreezeBalloon,
      PoweredLight: !!p.PoweredLight,
      hidden: false
    }));
    state.selectedUid = null;
    rebuildScene();
    renderMeta();
    renderPartsList();
    renderInspector();
    runDeckIntrusionCheck();
    focusScene();
  }

  function buildExportJsonString() {
    // Keep 64-bit BeaconSkinId exact (avoid JS float precision loss on 9200000000000000001!)
    const rawSkin = String(state.meta.BeaconSkinId || "0").replace(/[^0-9]/g, "") || "0";
    const placeholder = "__BEACON_SKIN_ID_TOKEN__";
    const payload = {
      Id: (state.meta.Id || "custom_site").trim(),
      DisplayName: (state.meta.DisplayName || "自定义场地").trim(),
      Category: state.meta.Category || "sky",
      FootprintRadius: round2(state.meta.FootprintRadius),
      DefaultAltitudeOffset: round2(state.meta.DefaultAltitudeOffset),
      BeaconSkinId: placeholder,
      Enabled: !!state.meta.Enabled,
      Parts: state.parts.map((p) => ({
        Prefab: p.Prefab,
        Pos: [round2(p.Pos[0]), round2(p.Pos[1]), round2(p.Pos[2])],
        Rot: [round2(p.Rot[0]), round2(p.Rot[1]), round2(p.Rot[2])],
        Grade: Number.isFinite(Number(p.Grade)) ? Math.trunc(Number(p.Grade)) : -1,
        Skin: Number.isFinite(Number(p.Skin)) ? Math.trunc(Number(p.Skin)) : 0,
        ForceRepaired: !!p.ForceRepaired,
        FreezeBalloon: !!p.FreezeBalloon,
        PoweredLight: !!p.PoweredLight
      }))
    };
    return JSON.stringify(payload, null, 2).replace(`"${placeholder}"`, rawSkin) + "\n";
  }

  // Camera views
  function focusScene(targetObj) {
    const box = new THREE.Box3();
    if (targetObj) {
      box.setFromObject(targetObj);
    } else if (partsRoot.children.length > 0) {
      box.setFromObject(partsRoot);
    } else {
      box.set(new THREE.Vector3(-15, -5, -15), new THREE.Vector3(15, 10, 15));
    }
    const center = box.getCenter(new THREE.Vector3());
    const size = box.getSize(new THREE.Vector3());
    const dist = Math.max(24, size.length() * 1.15);
    orbit.target.copy(center);
    camera.position.set(center.x + dist * 0.65, center.y + dist * 0.5, center.z + dist * 0.72);
    orbit.update();
  }

  function setCameraPreset(mode) {
    const t = orbit.target.clone();
    const d = Math.max(28, camera.position.distanceTo(t));
    if (mode === "top") camera.position.set(t.x, t.y + d, t.z + 0.01);
    else if (mode === "front") camera.position.set(t.x, t.y + 4, t.z + d);
    else if (mode === "side") camera.position.set(t.x + d, t.y + 4, t.z);
    else camera.position.set(t.x + d * 0.65, t.y + d * 0.5, t.z + d * 0.72);
    orbit.update();
  }

  // UI Rendering
  function renderPalette() {
    const container = document.getElementById("palette-view");
    container.innerHTML = "";
    const groups = [
      ["deck", "可建甲板 (支持原版图纸建地基)"],
      ["rock", "地形岩石 (Layer 16 可建 / 岛底 / 掩体)"],
      ["decor", "浮空动力与装饰 (无挡路碰撞)"]
    ];
    for (const [cat, title] of groups) {
      const h = document.createElement("div");
      h.className = "section-title";
      h.textContent = title;
      container.appendChild(h);
      for (const spec of DATA.prefabs.filter((p) => p.category === cat)) {
        const btn = document.createElement("button");
        btn.className = "palette-item";
        btn.innerHTML = `
          <span class="swatch" style="background:${spec.color}"></span>
          <span class="palette-meta">
            <div class="palette-name">${spec.label}</div>
            <div class="palette-desc">${spec.desc}</div>
          </span>
          <span class="muted">+</span>
        `;
        btn.addEventListener("click", () => addNewPart(spec));
        container.appendChild(btn);
      }
    }
  }

  function renderPartsList() {
    document.getElementById("parts-count").textContent = String(state.parts.length);
    const view = document.getElementById("parts-view");
    view.innerHTML = "";
    if (state.parts.length === 0) {
      const empty = document.createElement("div");
      empty.className = "muted";
      empty.textContent = "画布为空，请从「零件库」添加部件或选择顶部预设。";
      view.appendChild(empty);
      return;
    }
    state.parts.forEach((p, idx) => {
      const spec = PREFAB_BY_PATH.get(p.Prefab);
      const row = document.createElement("div");
      row.className = "part-row" + (p.uid === state.selectedUid ? " selected" : "") + (state.intrudingUids.has(p.uid) ? " intruding" : "");
      row.innerHTML = `
        <span class="dot" style="background:${spec ? spec.color : "#888"}"></span>
        <span class="info">
          #${idx + 1} ${spec ? spec.label : p.Prefab.split("/").pop()}
          <span class="sub">(${p.Pos[0]}, ${p.Pos[1]}, ${p.Pos[2]}) · rot(${p.Rot[0]}, ${p.Rot[1]}, ${p.Rot[2]})</span>
        </span>
      `;
      const eyeBtn = document.createElement("button");
      eyeBtn.className = "sm";
      eyeBtn.textContent = p.hidden ? "隐" : "显";
      eyeBtn.title = "隐藏/显示";
      eyeBtn.addEventListener("click", (e) => {
        e.stopPropagation();
        p.hidden = !p.hidden;
        const obj = uidToObject.get(p.uid);
        if (obj) obj.visible = !p.hidden;
        if (p.hidden && state.selectedUid === p.uid) transform.detach();
        else if (!p.hidden && state.selectedUid === p.uid && obj) transform.attach(obj);
        updateSelectionBox();
        runDeckIntrusionCheck();
        renderPartsList();
      });
      const delBtn = document.createElement("button");
      delBtn.className = "sm danger";
      delBtn.textContent = "×";
      delBtn.title = "删除";
      delBtn.addEventListener("click", (e) => {
        e.stopPropagation();
        deletePart(p.uid);
      });
      row.appendChild(eyeBtn);
      row.appendChild(delBtn);
      row.addEventListener("click", () => selectPart(p.uid));
      view.appendChild(row);
    });
  }

  function renderInspectorValuesOnly() {
    const p = getSelectedPart();
    if (!p) return;
    document.getElementById("ins-px").value = p.Pos[0];
    document.getElementById("ins-py").value = p.Pos[1];
    document.getElementById("ins-pz").value = p.Pos[2];
    document.getElementById("ins-rx").value = p.Rot[0];
    document.getElementById("ins-ry").value = p.Rot[1];
    document.getElementById("ins-rz").value = p.Rot[2];
  }

  function renderInspector() {
    const p = getSelectedPart();
    const empty = document.getElementById("inspector-empty");
    const box = document.getElementById("inspector-box");
    const badge = document.getElementById("sel-badge");
    if (!p) {
      empty.style.display = "block";
      box.style.display = "none";
      badge.textContent = "未选中";
      return;
    }
    empty.style.display = "none";
    box.style.display = "flex";
    const idx = state.parts.indexOf(p);
    const spec = PREFAB_BY_PATH.get(p.Prefab);
    badge.textContent = `#${idx + 1}`;
    document.getElementById("ins-title").textContent = spec ? spec.label : p.Prefab.split("/").pop();
    document.getElementById("ins-prefab").textContent = p.Prefab;
    renderInspectorValuesOnly();
    document.getElementById("ins-repaired").checked = !!p.ForceRepaired;
    document.getElementById("ins-balloon").checked = !!p.FreezeBalloon;
    document.getElementById("ins-lit").checked = !!p.PoweredLight;
    document.getElementById("ins-skin").value = p.Skin ?? 0;
    document.getElementById("ins-grade").value = p.Grade ?? -1;
    document.getElementById("deck-tile-row").style.display = p.Prefab === HELIPAD_PREFAB ? "flex" : "none";
  }

  function renderMeta() {
    document.getElementById("meta-id").value = state.meta.Id;
    document.getElementById("meta-name").value = state.meta.DisplayName;
    document.getElementById("meta-cat").value = state.meta.Category;
    document.getElementById("meta-radius").value = state.meta.FootprintRadius;
    document.getElementById("meta-alt").value = state.meta.DefaultAltitudeOffset;
    document.getElementById("meta-skin").value = state.meta.BeaconSkinId;
    document.getElementById("meta-enabled").checked = !!state.meta.Enabled;
  }

  function applyInspectorTransformInput() {
    const p = getSelectedPart();
    const obj = uidToObject.get(state.selectedUid);
    if (!p || !obj) return;
    pushUndo();
    p.Pos = [
      round2(document.getElementById("ins-px").value),
      round2(document.getElementById("ins-py").value),
      round2(document.getElementById("ins-pz").value)
    ];
    p.Rot = [
      round2(document.getElementById("ins-rx").value),
      round2(document.getElementById("ins-ry").value),
      round2(document.getElementById("ins-rz").value)
    ];
    obj.position.copy(unityPosToThree(p.Pos));
    obj.rotation.copy(unityRotToThreeEuler(p.Rot));
    if (selectBox) selectBox.update();
    runDeckIntrusionCheck();
    renderPartsList();
  }

  // Picking via Raycaster
  const raycaster = new THREE.Raycaster();
  const pointer = new THREE.Vector2();
  let pointerDownPos = null;
  canvas.addEventListener("pointerdown", (e) => {
    if (e.button === 0) pointerDownPos = { x: e.clientX, y: e.clientY };
  });
  canvas.addEventListener("pointerup", (e) => {
    if (e.button !== 0 || !pointerDownPos || draggingTransform) return;
    const dx = e.clientX - pointerDownPos.x;
    const dy = e.clientY - pointerDownPos.y;
    pointerDownPos = null;
    if (dx * dx + dy * dy > 25) return;

    const rect = canvas.getBoundingClientRect();
    pointer.x = ((e.clientX - rect.left) / rect.width) * 2 - 1;
    pointer.y = -((e.clientY - rect.top) / rect.height) * 2 + 1;
    raycaster.setFromCamera(pointer, camera);
    const hits = raycaster.intersectObjects(partsRoot.children, true);
    for (const h of hits) {
      let cur = h.object;
      while (cur && cur !== partsRoot) {
        if (cur.userData && cur.userData.partUid) {
          selectPart(cur.userData.partUid);
          return;
        }
        cur = cur.parent;
      }
    }
    selectPart(null);
  });

  // Toast helper
  let toastTimer = null;
  function toast(msg) {
    const el = document.getElementById("toast");
    el.textContent = msg;
    el.classList.add("show");
    clearTimeout(toastTimer);
    toastTimer = setTimeout(() => el.classList.remove("show"), 1800);
  }

  // Bind UI controls
  function bindEvents() {
    // Tabs
    const tabPal = document.getElementById("tab-palette");
    const tabParts = document.getElementById("tab-parts");
    tabPal.onclick = () => {
      tabPal.classList.add("active");
      tabParts.classList.remove("active");
      document.getElementById("palette-view").style.display = "flex";
      document.getElementById("parts-view").style.display = "none";
    };
    tabParts.onclick = () => {
      tabParts.classList.add("active");
      tabPal.classList.remove("active");
      document.getElementById("palette-view").style.display = "none";
      document.getElementById("parts-view").style.display = "flex";
    };

    // Preset dropdown
    const sel = document.getElementById("preset-select");
    DATA.presets.forEach((pr, i) => {
      const opt = document.createElement("option");
      opt.value = String(i);
      opt.textContent = `[${pr.Category}] ${pr.DisplayName}`;
      sel.appendChild(opt);
    });
    sel.onchange = () => {
      const pr = DATA.presets[Number(sel.value)];
      if (pr) {
        loadPresetObject(pr);
        toast(`已载入预设：${pr.DisplayName}`);
      }
    };

    document.getElementById("btn-new").onclick = () => {
      loadPresetObject({
        Id: "custom_site",
        DisplayName: "自定义空岛",
        Category: "sky",
        FootprintRadius: 20,
        DefaultAltitudeOffset: 0,
        BeaconSkinId: "9200000000000000101",
        Enabled: true,
        Parts: [{
          Prefab: HELIPAD_PREFAB,
          Pos: [0, 0, 0],
          Rot: [0, 0, 0],
          Grade: -1,
          Skin: 0,
          ForceRepaired: true,
          FreezeBalloon: false,
          PoweredLight: false
        }]
      });
      toast("已新建空白画布（含 1 块基准停机坪）");
    };

    // Transform mode / space / snap
    const setMode = (m) => {
      transform.setMode(m);
      document.getElementById("btn-mode-translate").classList.toggle("active", m === "translate");
      document.getElementById("btn-mode-rotate").classList.toggle("active", m === "rotate");
    };
    document.getElementById("btn-mode-translate").onclick = () => setMode("translate");
    document.getElementById("btn-mode-rotate").onclick = () => setMode("rotate");

    const toggleSpace = () => {
      const next = transform.space === "world" ? "local" : "world";
      transform.setSpace(next);
      document.getElementById("btn-space").textContent = next === "world" ? "世界轴" : "局部轴";
    };
    document.getElementById("btn-space").onclick = toggleSpace;

    const applySnap = () => {
      const sp = Number(document.getElementById("snap-pos").value);
      const sr = Number(document.getElementById("snap-rot").value);
      transform.setTranslationSnap(sp > 0 ? sp : null);
      transform.setRotationSnap(sr > 0 ? sr * DEG : null);
    };
    document.getElementById("snap-pos").onchange = applySnap;
    document.getElementById("snap-rot").onchange = applySnap;
    applySnap();

    // Camera buttons
    document.getElementById("btn-cam-iso").onclick = () => setCameraPreset("iso");
    document.getElementById("btn-cam-top").onclick = () => setCameraPreset("top");
    document.getElementById("btn-cam-front").onclick = () => setCameraPreset("front");
    document.getElementById("btn-cam-side").onclick = () => setCameraPreset("side");
    document.getElementById("btn-cam-focus").onclick = () => focusScene(uidToObject.get(state.selectedUid));

    document.getElementById("btn-undo").onclick = doUndo;
    document.getElementById("btn-redo").onclick = doRedo;

    // Inspector inputs
    ["ins-px", "ins-py", "ins-pz", "ins-rx", "ins-ry", "ins-rz"].forEach((id) => {
      document.getElementById(id).addEventListener("change", applyInspectorTransformInput);
    });
    document.getElementById("ins-repaired").onchange = (e) => {
      const p = getSelectedPart();
      if (p) { pushUndo(); p.ForceRepaired = e.target.checked; }
    };
    document.getElementById("ins-balloon").onchange = (e) => {
      const p = getSelectedPart();
      if (p) { pushUndo(); p.FreezeBalloon = e.target.checked; }
    };
    document.getElementById("ins-lit").onchange = (e) => {
      const p = getSelectedPart();
      if (p) { pushUndo(); p.PoweredLight = e.target.checked; }
    };
    document.getElementById("ins-skin").onchange = (e) => {
      const p = getSelectedPart();
      if (p) { pushUndo(); p.Skin = Math.trunc(Number(e.target.value) || 0); }
    };
    document.getElementById("ins-grade").onchange = (e) => {
      const p = getSelectedPart();
      if (p) { pushUndo(); p.Grade = Math.trunc(Number(e.target.value) || -1); }
    };

    document.getElementById("btn-ins-del").onclick = () => {
      if (state.selectedUid) deletePart(state.selectedUid);
    };
    document.getElementById("btn-rot-y90").onclick = () => {
      const p = getSelectedPart();
      if (!p) return;
      document.getElementById("ins-ry").value = round2((p.Rot[1] + 90) % 360);
      applyInspectorTransformInput();
    };
    document.getElementById("btn-flip-x").onclick = () => {
      const p = getSelectedPart();
      if (!p) return;
      document.getElementById("ins-rx").value = round2((p.Rot[0] + 180) % 360);
      applyInspectorTransformInput();
    };
    document.getElementById("btn-rot-zero").onclick = () => {
      if (!getSelectedPart()) return;
      document.getElementById("ins-rx").value = 0;
      document.getElementById("ins-ry").value = 0;
      document.getElementById("ins-rz").value = 0;
      applyInspectorTransformInput();
    };
    document.getElementById("btn-dup").onclick = () => {
      duplicateSelected((c) => { c.Pos[0] = round2(c.Pos[0] + 3); }, "已复制部件");
    };
    document.getElementById("btn-mirror-x").onclick = () => {
      duplicateSelected((c) => {
        c.Pos[0] = round2(-c.Pos[0]);
        c.Rot[1] = round2(-c.Rot[1]);
        c.Rot[2] = round2(-c.Rot[2]);
      }, "已生成 X 轴镜像部件");
    };
    document.getElementById("btn-mirror-z").onclick = () => {
      duplicateSelected((c) => {
        c.Pos[2] = round2(-c.Pos[2]);
        c.Rot[1] = round2(180 - c.Rot[1]);
        c.Rot[2] = round2(-c.Rot[2]);
      }, "已生成 Z 轴镜像部件");
    };
    document.getElementById("btn-tile-xp").onclick = () => {
      duplicateSelected((c) => { c.Pos[0] = round2(c.Pos[0] + 17.2); }, "已向右拼接停机坪 (+17.2m)");
    };
    document.getElementById("btn-tile-zp").onclick = () => {
      duplicateSelected((c) => { c.Pos[2] = round2(c.Pos[2] + 19.7); }, "已向前拼接停机坪 (+19.7m)");
    };

    // Meta bindings
    document.getElementById("meta-id").oninput = (e) => { state.meta.Id = e.target.value; };
    document.getElementById("meta-name").oninput = (e) => { state.meta.DisplayName = e.target.value; };
    document.getElementById("meta-cat").onchange = (e) => {
      state.meta.Category = e.target.value;
      updateEnvironmentHelpers();
    };
    document.getElementById("meta-radius").oninput = (e) => {
      state.meta.FootprintRadius = Number(e.target.value) || 16;
      updateEnvironmentHelpers();
    };
    document.getElementById("meta-alt").oninput = (e) => {
      state.meta.DefaultAltitudeOffset = Number(e.target.value) || 0;
      updateEnvironmentHelpers();
    };
    document.getElementById("meta-skin").oninput = (e) => { state.meta.BeaconSkinId = e.target.value; };
    document.getElementById("meta-enabled").onchange = (e) => { state.meta.Enabled = e.target.checked; };

    document.getElementById("btn-auto-radius").onclick = () => {
      if (partsRoot.children.length === 0) return;
      const box = new THREE.Box3().setFromObject(partsRoot);
      const r = Math.ceil(Math.max(
        Math.abs(box.min.x), Math.abs(box.max.x),
        Math.abs(box.min.z), Math.abs(box.max.z)
      ) + 2);
      state.meta.FootprintRadius = Math.max(12, r);
      renderMeta();
      updateEnvironmentHelpers();
      toast(`已自动估算占地半径：${state.meta.FootprintRadius}m`);
    };

    // Display toggles
    document.getElementById("opt-deck-zone").onchange = () => {
      for (const obj of uidToObject.values()) applyDisplayOptionsToObject(obj);
    };
    document.getElementById("opt-radius-ring").onchange = updateEnvironmentHelpers;

    // Import / Copy / Export JSON
    const fileInput = document.getElementById("file-import");
    document.getElementById("btn-import").onclick = () => fileInput.click();
    fileInput.onchange = (e) => {
      const file = e.target.files[0];
      if (!file) return;
      const reader = new FileReader();
      reader.onload = () => {
        try {
          // Preserve 64-bit BeaconSkinId before JSON.parse
          const raw = String(reader.result);
          const skinMatch = raw.match(/"BeaconSkinId"\s*:\s*(\d+)/);
          const parsed = JSON.parse(raw);
          if (skinMatch) parsed.BeaconSkinId = skinMatch[1];
          loadPresetObject(parsed);
          toast(`已导入：${file.name}`);
        } catch (err) {
          alert("JSON 解析失败：" + err.message);
        }
      };
      reader.readAsText(file);
      fileInput.value = "";
    };

    document.getElementById("btn-copy").onclick = async () => {
      const text = buildExportJsonString();
      try {
        await navigator.clipboard.writeText(text);
        toast("已复制 JSON 到剪贴板");
      } catch {
        prompt("请手动复制下方 JSON：", text);
      }
    };

    document.getElementById("btn-export").onclick = () => {
      const text = buildExportJsonString();
      const id = (state.meta.Id || "custom_site").replace(/[^a-zA-Z0-9_-]/g, "_") || "custom_site";
      const blob = new Blob([text], { type: "application/json;charset=utf-8" });
      const a = document.createElement("a");
      a.href = URL.createObjectURL(blob);
      a.download = `${id}.json`;
      a.click();
      URL.revokeObjectURL(a.href);
      toast(`已导出 ${id}.json`);
    };

    // Keyboard shortcuts
    window.addEventListener("keydown", (e) => {
      const tag = document.activeElement && document.activeElement.tagName;
      if (tag === "INPUT" || tag === "TEXTAREA" || tag === "SELECT") return;

      const k = e.key.toLowerCase();
      if ((e.ctrlKey || e.metaKey) && k === "z") { e.preventDefault(); doUndo(); return; }
      if ((e.ctrlKey || e.metaKey) && k === "y") { e.preventDefault(); doRedo(); return; }
      if ((e.ctrlKey || e.metaKey) && k === "d") { e.preventDefault(); document.getElementById("btn-dup").click(); return; }
      if (k === "w") setMode("translate");
      else if (k === "e") setMode("rotate");
      else if (k === "q") toggleSpace();
      else if (k === "t") setCameraPreset("top");
      else if (k === "f") setCameraPreset("front");
      else if (k === "s") setCameraPreset("side");
      else if (k === "z") focusScene(uidToObject.get(state.selectedUid));
      else if (k === "x") document.getElementById("btn-mirror-x").click();
      else if (k === "m") document.getElementById("btn-mirror-z").click();
      else if (k === "escape") selectPart(null);
      else if (k === "delete" || k === "backspace") {
        if (state.selectedUid) { e.preventDefault(); deletePart(state.selectedUid); }
      }
    });
  }

  // Resize & Animate
  function resize() {
    const w = wrap.clientWidth;
    const h = wrap.clientHeight;
    if (w === 0 || h === 0) return;
    camera.aspect = w / h;
    camera.updateProjectionMatrix();
    renderer.setSize(w, h, false);
  }
  window.addEventListener("resize", resize);

  const clock = new THREE.Clock();
  function animate() {
    requestAnimationFrame(animate);
    const dt = clock.getDelta();
    if (document.getElementById("opt-spin-windmills").checked) {
      partsRoot.traverse((obj) => {
        if (obj.name === "windmillRotor") {
          obj.rotation.z += dt * 1.1;
        }
      });
    }
    orbit.update();
    renderer.render(scene, camera);
  }

  // Boot
  renderPalette();
  bindEvents();
  resize();
  if (DATA.presets.length > 0) {
    // Default to sky_rock_island or first preset
    const idx = Math.max(0, DATA.presets.findIndex((p) => p.Id === "sky_rock_island"));
    document.getElementById("preset-select").value = String(idx);
    loadPresetObject(DATA.presets[idx]);
    state.undoStack.length = 0;
  }
  animate();
})();
