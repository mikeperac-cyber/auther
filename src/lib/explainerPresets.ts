import * as THREE from 'three';
import type { ExplainerPartInfo, ExplainerPresetId } from '../types';

export interface ExplainerPresetDefinition {
  id: ExplainerPresetId;
  title: string;
  subtitle: string;
  workflowTag: 'coding' | 'creative' | 'productivity';
  workflowLabel: string;
  cameraPos: [number, number, number];
  cameraTarget: [number, number, number];
  parts: ExplainerPartInfo[];
  buildGroup: (isSoftwareGl: boolean, maxAnisotropy: number) => THREE.Group;
}

export const EXPLAINER_PRESET_LIST: Array<{
  id: ExplainerPresetId;
  shortLabel: string;
  workflowLabel: string;
  workflowTag: 'coding' | 'creative' | 'productivity';
}> = [
  {
    id: 'blender_lighting_rig',
    shortLabel: 'Blender 3D Rig',
    workflowLabel: 'Creative · Blender',
    workflowTag: 'creative',
  },
  {
    id: 'css_box_stack',
    shortLabel: 'DOM Box Layers',
    workflowLabel: 'Coding · DevTools',
    workflowTag: 'coding',
  },
  {
    id: 'figma_autolayout',
    shortLabel: 'Figma Auto-Layout',
    workflowLabel: 'Creative · Figma',
    workflowTag: 'creative',
  },
  {
    id: 'email_workflow_pipeline',
    shortLabel: 'Agent Pipeline',
    workflowLabel: 'Productivity · Email',
    workflowTag: 'productivity',
  },
];

function tagPart(
  obj: THREE.Object3D,
  partId: string,
  basePos: [number, number, number],
  explodeOffset: [number, number, number]
): THREE.Group {
  const group = new THREE.Group();
  group.userData.partId = partId;
  group.userData.basePos = new THREE.Vector3(...basePos);
  group.userData.explodeOffset = new THREE.Vector3(...explodeOffset);
  group.position.set(...basePos);
  group.add(obj);
  group.traverse((child) => {
    if (child instanceof THREE.Mesh) {
      child.userData.partId = partId;
      child.castShadow = true;
      child.receiveShadow = true;
    }
  });
  return group;
}

function createStudioTurntableTexture(maxAnisotropy: number): THREE.CanvasTexture {
  const canvas = document.createElement('canvas');
  canvas.width = 512;
  canvas.height = 512;
  const ctx = canvas.getContext('2d');
  if (ctx) {
    ctx.fillStyle = '#0f172a';
    ctx.fillRect(0, 0, 512, 512);

    ctx.strokeStyle = 'rgba(148, 163, 184, 0.16)';
    ctx.lineWidth = 1.5;
    for (let i = 0; i <= 512; i += 32) {
      ctx.beginPath();
      ctx.moveTo(i, 0);
      ctx.lineTo(i, 512);
      ctx.stroke();
      ctx.beginPath();
      ctx.moveTo(0, i);
      ctx.lineTo(512, i);
      ctx.stroke();
    }

    ctx.strokeStyle = 'rgba(56, 189, 248, 0.35)';
    ctx.lineWidth = 2;
    ctx.beginPath();
    ctx.arc(256, 256, 196, 0, Math.PI * 2);
    ctx.stroke();

    ctx.strokeStyle = 'rgba(248, 113, 113, 0.4)';
    ctx.setLineDash([8, 6]);
    ctx.beginPath();
    ctx.arc(256, 256, 128, 0, Math.PI * 2);
    ctx.stroke();
  }

  const tex = new THREE.CanvasTexture(canvas);
  tex.colorSpace = THREE.SRGBColorSpace;
  tex.anisotropy = Math.max(1, maxAnisotropy);
  return tex;
}

function createRoundedSlabGeometry(w: number, h: number, depth: number, radius = 0.12): THREE.ExtrudeGeometry {
  const shape = new THREE.Shape();
  const hw = w / 2;
  const hh = h / 2;
  const r = Math.min(radius, hw * 0.4, hh * 0.4);
  shape.moveTo(-hw + r, -hh);
  shape.lineTo(hw - r, -hh);
  shape.quadraticCurveTo(hw, -hh, hw, -hh + r);
  shape.lineTo(hw, hh - r);
  shape.quadraticCurveTo(hw, hh, hw - r, hh);
  shape.lineTo(-hw + r, hh);
  shape.quadraticCurveTo(-hw, hh, -hw, hh - r);
  shape.lineTo(-hw, -hh + r);
  shape.quadraticCurveTo(-hw, -hh, -hw + r, -hh);

  const geo = new THREE.ExtrudeGeometry(shape, {
    depth,
    bevelEnabled: true,
    bevelThickness: 0.035,
    bevelSize: 0.035,
    bevelSegments: 2,
  });
  geo.center();
  return geo;
}

function createTurntablePlinth(maxAnisotropy: number, radius = 2.6): THREE.Group {
  const plinth = new THREE.Group();
  const tex = createStudioTurntableTexture(maxAnisotropy);

  const baseGeo = new THREE.CylinderGeometry(radius, radius * 1.04, 0.12, 48);
  const baseMat = new THREE.MeshStandardMaterial({
    color: 0x162033,
    roughness: 0.65,
    metalness: 0.25,
  });
  const baseMesh = new THREE.Mesh(baseGeo, baseMat);
  baseMesh.position.y = 0.06;
  baseMesh.receiveShadow = true;
  plinth.add(baseMesh);

  const topGeo = new THREE.CylinderGeometry(radius * 0.96, radius * 0.96, 0.02, 48);
  const topMat = new THREE.MeshStandardMaterial({
    map: tex,
    roughness: 0.42,
    metalness: 0.18,
    polygonOffset: true,
    polygonOffsetFactor: -1,
    polygonOffsetUnits: -1,
  });
  const topMesh = new THREE.Mesh(topGeo, topMat);
  topMesh.position.y = 0.13;
  topMesh.receiveShadow = true;
  plinth.add(topMesh);

  const rimGeo = new THREE.TorusGeometry(radius * 0.99, 0.025, 12, 64);
  rimGeo.rotateX(Math.PI / 2);
  const rimMat = new THREE.MeshStandardMaterial({
    color: 0x38bdf8,
    roughness: 0.25,
    metalness: 0.85,
  });
  const rimMesh = new THREE.Mesh(rimGeo, rimMat);
  rimMesh.position.y = 0.12;
  plinth.add(rimMesh);

  return plinth;
}

function buildBlenderLightingRig(isSoftwareGl: boolean, maxAnisotropy: number): THREE.Group {
  const root = new THREE.Group();
  root.add(createTurntablePlinth(maxAnisotropy, 2.5));

  // Part 1: Composite Subject Mesh (Pedestal + Octa-Crystal Core + Orbiting Collar)
  const subjectGroup = new THREE.Group();
  const pedestalPoints = [
    new THREE.Vector2(0, 0),
    new THREE.Vector2(0.55, 0),
    new THREE.Vector2(0.48, 0.14),
    new THREE.Vector2(0.32, 0.28),
    new THREE.Vector2(0.42, 0.42),
    new THREE.Vector2(0, 0.42),
  ];
  const pedestalGeo = new THREE.LatheGeometry(pedestalPoints, 32);
  const pedestalMat = new THREE.MeshStandardMaterial({
    color: 0x334155,
    roughness: 0.55,
    metalness: 0.72,
  });
  const pedestal = new THREE.Mesh(pedestalGeo, pedestalMat);
  subjectGroup.add(pedestal);

  const crystalGeo = new THREE.IcosahedronGeometry(0.48, 0);
  const crystalMat = new THREE.MeshPhysicalMaterial({
    color: 0x38bdf8,
    roughness: 0.16,
    metalness: 0.12,
    clearcoat: 1.0,
    transmission: isSoftwareGl ? 0 : 0.45,
    transparent: isSoftwareGl,
    opacity: isSoftwareGl ? 0.85 : 1,
    ior: 1.55,
  });
  const crystal = new THREE.Mesh(crystalGeo, crystalMat);
  crystal.position.y = 0.96;
  subjectGroup.add(crystal);

  const collarGeo = new THREE.TorusGeometry(0.64, 0.035, 16, 48);
  collarGeo.rotateX(Math.PI / 2.4);
  const collarMat = new THREE.MeshStandardMaterial({
    color: 0xf59e0b,
    roughness: 0.22,
    metalness: 0.92,
  });
  const collar = new THREE.Mesh(collarGeo, collarMat);
  collar.position.y = 0.96;
  subjectGroup.add(collar);
  root.add(tagPart(subjectGroup, 'subject_mesh', [0, 0.14, 0], [0, 0.65, 0]));

  // Part 2: 3-Axis Coordinate Gizmo (X Red, Y Green, Z Blue)
  const gizmoGroup = new THREE.Group();
  const hubMesh = new THREE.Mesh(
    new THREE.SphereGeometry(0.09, 20, 20),
    new THREE.MeshStandardMaterial({ color: 0xe2e8f0, roughness: 0.25, metalness: 0.85 })
  );
  gizmoGroup.add(hubMesh);

  const axes: Array<{ dir: [number, number, number]; rot: [number, number, number]; color: number }> = [
    { dir: [0.55, 0, 0], rot: [0, 0, -Math.PI / 2], color: 0xff3b30 },
    { dir: [0, 0.55, 0], rot: [0, 0, 0], color: 0x34c759 },
    { dir: [0, 0, 0.55], rot: [Math.PI / 2, 0, 0], color: 0x38bdf8 },
  ];
  axes.forEach((ax) => {
    const axisHolder = new THREE.Group();
    const shaft = new THREE.Mesh(
      new THREE.CylinderGeometry(0.024, 0.024, 0.68, 12),
      new THREE.MeshStandardMaterial({ color: ax.color, roughness: 0.35, metalness: 0.2 })
    );
    shaft.position.y = 0.34;
    const tip = new THREE.Mesh(
      new THREE.ConeGeometry(0.068, 0.18, 16),
      new THREE.MeshStandardMaterial({ color: ax.color, roughness: 0.22, metalness: 0.45 })
    );
    tip.position.y = 0.75;
    axisHolder.add(shaft, tip);
    axisHolder.rotation.set(...ax.rot);
    gizmoGroup.add(axisHolder);
  });
  root.add(tagPart(gizmoGroup, 'axis_gizmo', [-1.35, 0.62, 1.0], [-0.75, 0.3, 0.55]));

  // Part 3: Key Softbox Light Rig (Arm + Barn-Door Housing + Warm Diffuser)
  const keyRig = new THREE.Group();
  const stand = new THREE.Mesh(
    new THREE.CylinderGeometry(0.03, 0.05, 1.85, 12),
    new THREE.MeshStandardMaterial({ color: 0x1e293b, roughness: 0.6, metalness: 0.75 })
  );
  stand.position.y = 0.92;
  keyRig.add(stand);

  const housing = new THREE.Mesh(
    createRoundedSlabGeometry(0.76, 0.48, 0.22, 0.06),
    new THREE.MeshStandardMaterial({ color: 0x0f172a, roughness: 0.72, metalness: 0.45 })
  );
  housing.position.set(0, 1.92, 0);
  housing.lookAt(0, 0.9, 0);
  keyRig.add(housing);

  const panel = new THREE.Mesh(
    new THREE.PlaneGeometry(0.64, 0.38),
    new THREE.MeshStandardMaterial({
      color: 0xffedd5,
      emissive: 0xf59e0b,
      emissiveIntensity: 1.4,
      roughness: 0.2,
    })
  );
  panel.position.set(0, 1.92, 0);
  panel.lookAt(0, 0.9, 0);
  panel.translateZ(0.14);
  keyRig.add(panel);
  root.add(tagPart(keyRig, 'key_light', [-1.65, 0.14, -1.05], [-0.7, 0.2, -0.5]));

  // Part 4: Studio Camera & Frustum Guide
  const camGroup = new THREE.Group();
  const camBody = new THREE.Mesh(
    createRoundedSlabGeometry(0.56, 0.38, 0.38, 0.05),
    new THREE.MeshStandardMaterial({ color: 0x1e293b, roughness: 0.52, metalness: 0.78 })
  );
  camGroup.add(camBody);

  const lens = new THREE.Mesh(
    new THREE.CylinderGeometry(0.14, 0.17, 0.28, 24),
    new THREE.MeshStandardMaterial({ color: 0x475569, roughness: 0.2, metalness: 0.92 })
  );
  lens.rotation.x = Math.PI / 2;
  lens.position.z = -0.28;
  camGroup.add(lens);

  const glass = new THREE.Mesh(
    new THREE.CylinderGeometry(0.11, 0.11, 0.03, 24),
    new THREE.MeshStandardMaterial({ color: 0x38bdf8, roughness: 0.08, metalness: 0.85 })
  );
  glass.rotation.x = Math.PI / 2;
  glass.position.z = -0.43;
  camGroup.add(glass);

  const frustum = new THREE.Mesh(
    new THREE.ConeGeometry(0.65, 1.25, 4, 1, true),
    new THREE.MeshBasicMaterial({
      color: 0x38bdf8,
      wireframe: true,
      transparent: true,
      opacity: 0.55,
    })
  );
  frustum.rotation.x = Math.PI / 2;
  frustum.rotation.y = Math.PI / 4;
  frustum.position.z = -1.05;
  camGroup.add(frustum);
  camGroup.lookAt(0, 0.95, 0);
  root.add(tagPart(camGroup, 'camera_frustum', [1.55, 1.15, 1.35], [0.7, 0.35, 0.6]));

  // Part 5: Cool Rim / Backlight Arc
  const rimGroup = new THREE.Group();
  const rimCurve = new THREE.CatmullRomCurve3([
    new THREE.Vector3(1.5, 0, -1.2),
    new THREE.Vector3(1.5, 1.5, -1.2),
    new THREE.Vector3(1.15, 1.75, -0.85),
  ]);
  const arm = new THREE.Mesh(
    new THREE.TubeGeometry(rimCurve, 24, 0.032, 10, false),
    new THREE.MeshStandardMaterial({ color: 0x334155, roughness: 0.4, metalness: 0.85 })
  );
  const rimLamp = new THREE.Mesh(
    new THREE.CylinderGeometry(0.16, 0.22, 0.24, 20),
    new THREE.MeshStandardMaterial({
      color: 0x0284c7,
      emissive: 0x38bdf8,
      emissiveIntensity: 0.9,
      roughness: 0.2,
      metalness: 0.7,
    })
  );
  rimLamp.position.set(1.1, 1.72, -0.8);
  rimLamp.lookAt(0, 0.95, 0);
  rimGroup.add(arm, rimLamp);
  root.add(tagPart(rimGroup, 'rim_light', [0, 0.14, 0], [0.6, 0.25, -0.6]));

  return root;
}

function buildCssBoxStack(_isSoftwareGl: boolean, maxAnisotropy: number): THREE.Group {
  const root = new THREE.Group();
  root.add(createTurntablePlinth(maxAnisotropy, 2.55));

  // Corner elevation guide rails
  const railsGroup = new THREE.Group();
  [
    [-1.45, -1.0],
    [1.45, -1.0],
    [-1.45, 1.0],
    [1.45, 1.0],
  ].forEach(([x, z]) => {
    const post = new THREE.Mesh(
      new THREE.CylinderGeometry(0.02, 0.02, 1.75, 10),
      new THREE.MeshStandardMaterial({ color: 0x475569, roughness: 0.3, metalness: 0.85 })
    );
    post.position.set(x, 0.88, z);
    railsGroup.add(post);
  });
  root.add(tagPart(railsGroup, 'stacking_rails', [0, 0.14, 0], [0, 0, 0]));

  // Layer 1: Margin Spacer Frame (Amber)
  const marginFrame = new THREE.Group();
  const marginSlab = new THREE.Mesh(
    createRoundedSlabGeometry(2.9, 2.0, 0.12, 0.14),
    new THREE.MeshStandardMaterial({
      color: 0xd97706,
      roughness: 0.72,
      metalness: 0.12,
      transparent: true,
      opacity: 0.78,
    })
  );
  marginSlab.rotation.x = -Math.PI / 2;
  marginFrame.add(marginSlab);
  root.add(tagPart(marginFrame, 'css_margin', [0, 0.24, 0], [0, -0.04, 0]));

  // Layer 2: Border Shell (Crimson / Coral)
  const borderGroup = new THREE.Group();
  const borderSlab = new THREE.Mesh(
    createRoundedSlabGeometry(2.42, 1.64, 0.12, 0.12),
    new THREE.MeshStandardMaterial({
      color: 0xff3b30,
      roughness: 0.35,
      metalness: 0.65,
    })
  );
  borderSlab.rotation.x = -Math.PI / 2;
  borderGroup.add(borderSlab);
  root.add(tagPart(borderGroup, 'css_border', [0, 0.44, 0], [0, 0.45, 0]));

  // Layer 3: Padding Cushion (Emerald)
  const paddingGroup = new THREE.Group();
  const paddingSlab = new THREE.Mesh(
    createRoundedSlabGeometry(1.96, 1.28, 0.14, 0.1),
    new THREE.MeshStandardMaterial({
      color: 0x10b981,
      roughness: 0.68,
      metalness: 0.15,
    })
  );
  paddingSlab.rotation.x = -Math.PI / 2;
  paddingGroup.add(paddingSlab);
  root.add(tagPart(paddingGroup, 'css_padding', [0, 0.66, 0], [0, 0.98, 0]));

  // Layer 4: Content DOM Node + Floating Badge Header (Azure Sky)
  const contentGroup = new THREE.Group();
  const contentBox = new THREE.Mesh(
    createRoundedSlabGeometry(1.42, 0.88, 0.18, 0.08),
    new THREE.MeshStandardMaterial({
      color: 0x0ea5e9,
      roughness: 0.2,
      metalness: 0.42,
    })
  );
  contentBox.rotation.x = -Math.PI / 2;
  contentGroup.add(contentBox);

  const domTextBar = new THREE.Mesh(
    createRoundedSlabGeometry(0.92, 0.18, 0.06, 0.04),
    new THREE.MeshStandardMaterial({ color: 0xf8fafc, roughness: 0.35, metalness: 0.1 })
  );
  domTextBar.rotation.x = -Math.PI / 2;
  domTextBar.position.set(0, 0.14, -0.1);
  contentGroup.add(domTextBar);

  const domPillBar = new THREE.Mesh(
    createRoundedSlabGeometry(0.55, 0.12, 0.06, 0.04),
    new THREE.MeshStandardMaterial({ color: 0x1e293b, roughness: 0.5, metalness: 0.5 })
  );
  domPillBar.rotation.x = -Math.PI / 2;
  domPillBar.position.set(0, 0.14, 0.16);
  contentGroup.add(domPillBar);

  root.add(tagPart(contentGroup, 'css_content', [0, 0.9, 0], [0, 1.55, 0]));

  return root;
}

function buildFigmaAutoLayout(_isSoftwareGl: boolean, maxAnisotropy: number): THREE.Group {
  const root = new THREE.Group();
  root.add(createTurntablePlinth(maxAnisotropy, 2.55));

  // Part 1: Parent Auto-Layout Frame Backdrop
  const frameGroup = new THREE.Group();
  const frameBoard = new THREE.Mesh(
    createRoundedSlabGeometry(2.6, 1.75, 0.1, 0.12),
    new THREE.MeshStandardMaterial({ color: 0x1e293b, roughness: 0.72, metalness: 0.25 })
  );
  frameGroup.add(frameBoard);
  root.add(tagPart(frameGroup, 'figma_frame', [0, 1.05, -0.45], [0, 0, -0.75]));

  // Part 2: Header Bar Component (Primary Component Purple/Indigo)
  const headerGroup = new THREE.Group();
  const headerBar = new THREE.Mesh(
    createRoundedSlabGeometry(2.2, 0.38, 0.1, 0.08),
    new THREE.MeshStandardMaterial({ color: 0x6366f1, roughness: 0.3, metalness: 0.35 })
  );
  const diamond = new THREE.Mesh(
    new THREE.OctahedronGeometry(0.11, 0),
    new THREE.MeshStandardMaterial({ color: 0xf8fafc, roughness: 0.2, metalness: 0.85 })
  );
  diamond.position.set(-0.82, 0, 0.09);
  headerGroup.add(headerBar, diamond);
  root.add(tagPart(headerGroup, 'figma_component', [0, 1.52, -0.15], [0, 0.35, 0.15]));

  // Part 3: Gap Spacing Token Block
  const gapGroup = new THREE.Group();
  [-0.5, 0.5].forEach((xOffset) => {
    const gapStrip = new THREE.Mesh(
      createRoundedSlabGeometry(0.16, 0.85, 0.06, 0.03),
      new THREE.MeshStandardMaterial({
        color: 0xff3b30,
        emissive: 0xff3b30,
        emissiveIntensity: 0.35,
        roughness: 0.45,
        metalness: 0.1,
      })
    );
    gapStrip.position.x = xOffset;
    gapGroup.add(gapStrip);
  });
  root.add(tagPart(gapGroup, 'figma_gap_token', [0, 0.84, 0.02], [0, -0.1, 0.48]));

  // Part 4: Nested Child Instances (3 Cards aligned via Auto-Layout)
  const childrenGroup = new THREE.Group();
  [-0.78, 0, 0.78].forEach((x, idx) => {
    const card = new THREE.Mesh(
      createRoundedSlabGeometry(0.62, 0.82, 0.11, 0.08),
      new THREE.MeshStandardMaterial({
        color: idx === 1 ? 0x38bdf8 : 0x334155,
        roughness: idx === 1 ? 0.22 : 0.65,
        metalness: idx === 1 ? 0.45 : 0.25,
      })
    );
    card.position.x = x;
    childrenGroup.add(card);
  });
  root.add(tagPart(childrenGroup, 'figma_instances', [0, 0.84, 0.22], [0, -0.2, 0.95]));

  return root;
}

function buildEmailWorkflowPipeline(_isSoftwareGl: boolean, maxAnisotropy: number): THREE.Group {
  const root = new THREE.Group();
  root.add(createTurntablePlinth(maxAnisotropy, 2.75));

  // Conduit Bus Track
  const busGroup = new THREE.Group();
  const busCurve = new THREE.CatmullRomCurve3([
    new THREE.Vector3(-1.65, 0.55, 0),
    new THREE.Vector3(-0.55, 0.55, 0.15),
    new THREE.Vector3(0.55, 0.55, -0.15),
    new THREE.Vector3(1.65, 0.55, 0),
  ]);
  const busTube = new THREE.Mesh(
    new THREE.TubeGeometry(busCurve, 40, 0.055, 14, false),
    new THREE.MeshStandardMaterial({
      color: 0x38bdf8,
      emissive: 0x0284c7,
      emissiveIntensity: 0.45,
      roughness: 0.22,
      metalness: 0.82,
    })
  );
  busGroup.add(busTube);
  root.add(tagPart(busGroup, 'pipeline_bus', [0, 0.14, 0], [0, -0.05, 0]));

  // Node 1: Capture / Voice Trigger (Crimson)
  const node1 = new THREE.Group();
  const n1Base = new THREE.Mesh(
    new THREE.CylinderGeometry(0.36, 0.42, 0.35, 24),
    new THREE.MeshStandardMaterial({ color: 0x1e293b, roughness: 0.6, metalness: 0.6 })
  );
  const n1Core = new THREE.Mesh(
    new THREE.SphereGeometry(0.24, 24, 24),
    new THREE.MeshStandardMaterial({ color: 0xff3b30, roughness: 0.2, metalness: 0.35 })
  );
  n1Core.position.y = 0.34;
  node1.add(n1Base, n1Core);
  root.add(tagPart(node1, 'node_capture', [-1.65, 0.32, 0], [-0.45, 0.45, 0]));

  // Node 2: Context & Draft Engine (Azure)
  const node2 = new THREE.Group();
  const n2Body = new THREE.Mesh(
    createRoundedSlabGeometry(0.66, 0.66, 0.45, 0.08),
    new THREE.MeshStandardMaterial({ color: 0x0ea5e9, roughness: 0.28, metalness: 0.55 })
  );
  n2Body.position.y = 0.35;
  const n2Ring = new THREE.Mesh(
    new THREE.TorusGeometry(0.32, 0.04, 12, 36),
    new THREE.MeshStandardMaterial({ color: 0xf8fafc, roughness: 0.2, metalness: 0.9 })
  );
  n2Ring.position.y = 0.35;
  node2.add(n2Body, n2Ring);
  root.add(tagPart(node2, 'node_draft', [-0.55, 0.32, 0.15], [-0.15, 0.65, 0.25]));

  // Node 3: Editable Review Gate (Amber Shield)
  const node3 = new THREE.Group();
  const n3Gate = new THREE.Mesh(
    new THREE.OctahedronGeometry(0.34, 0),
    new THREE.MeshStandardMaterial({ color: 0xf59e0b, roughness: 0.24, metalness: 0.65 })
  );
  n3Gate.position.y = 0.42;
  const n3Plinth = new THREE.Mesh(
    new THREE.BoxGeometry(0.62, 0.18, 0.62),
    new THREE.MeshStandardMaterial({ color: 0x334155, roughness: 0.65, metalness: 0.4 })
  );
  n3Plinth.position.y = 0.09;
  node3.add(n3Plinth, n3Gate);
  root.add(tagPart(node3, 'node_review', [0.55, 0.32, -0.15], [0.15, 0.8, -0.25]));

  // Node 4: Dispatch & Warm Paper Archive (Emerald)
  const node4 = new THREE.Group();
  const n4Card = new THREE.Mesh(
    createRoundedSlabGeometry(0.64, 0.5, 0.12, 0.06),
    new THREE.MeshStandardMaterial({ color: 0xfaf5f0, roughness: 0.85, metalness: 0.05 })
  );
  n4Card.position.y = 0.38;
  n4Card.rotation.y = -0.35;
  const n4Seal = new THREE.Mesh(
    new THREE.CylinderGeometry(0.16, 0.16, 0.14, 24),
    new THREE.MeshStandardMaterial({ color: 0x10b981, roughness: 0.22, metalness: 0.5 })
  );
  n4Seal.rotation.x = Math.PI / 2;
  n4Seal.position.set(0.12, 0.38, 0.08);
  node4.add(n4Card, n4Seal);
  root.add(tagPart(node4, 'node_dispatch', [1.65, 0.32, 0], [0.45, 0.5, 0]));

  return root;
}

export const EXPLAINER_PRESETS: Record<ExplainerPresetId, ExplainerPresetDefinition> = {
  blender_lighting_rig: {
    id: 'blender_lighting_rig',
    title: 'Blender 3D Viewport & Studio Rig',
    subtitle: 'Drag to orbit · Click any rig part to inspect lighting, camera frustum & axes',
    workflowTag: 'creative',
    workflowLabel: 'Creative · Blender / 3D',
    cameraPos: [3.9, 2.85, 4.35],
    cameraTarget: [0, 0.9, 0],
    parts: [
      {
        id: 'subject_mesh',
        label: 'Hero Mesh & Specular Collar',
        role: 'Primary Subject Geometry',
        summary: 'Receives warm key specular highlights and cool sky fill; roughness controls highlight spread.',
        shortcutOrTip: 'Blender: Shift+A Mesh · Shade Smooth',
        accentHex: '#38BDF8',
      },
      {
        id: 'axis_gizmo',
        label: '3-Axis Transform Gizmo',
        role: 'X (Red) · Y (Green) · Z (Blue)',
        summary: 'Defines local vs. world object orientation before moving (G), rotating (R), or scaling (S).',
        shortcutOrTip: 'G / R / S then X, Y, or Z',
        accentHex: '#FF3B30',
      },
      {
        id: 'key_light',
        label: 'Warm Key Softbox',
        role: 'Primary Shadow Caster',
        summary: '45-degree elevated warm directional key carves silhouette depth and crisp ground shadows.',
        shortcutOrTip: 'Blender: Shift+A -> Light -> Area',
        accentHex: '#F59E0B',
      },
      {
        id: 'camera_frustum',
        label: 'Active Render Camera',
        role: 'Focal Length & Frustum Cone',
        summary: 'Wireframe cone previews field-of-view framing cleanly before final render.',
        shortcutOrTip: 'Numpad 0 toggles Camera View',
        accentHex: '#38BDF8',
      },
      {
        id: 'rim_light',
        label: 'Cool Rim Backlight',
        role: 'Edge Separation Light',
        summary: 'Separates dark metallic bevels from the background void with a crisp cool edge highlight.',
        shortcutOrTip: 'Pair warm key + cool rim',
        accentHex: '#0EA5E9',
      },
    ],
    buildGroup: buildBlenderLightingRig,
  },
  css_box_stack: {
    id: 'css_box_stack',
    title: 'Browser DevTools 3D Box & Z-Stack',
    subtitle: 'Toggle Explode to inspect Margin, Border, Padding & Content DOM elevation',
    workflowTag: 'coding',
    workflowLabel: 'Coding · DevTools / CSS',
    cameraPos: [3.6, 2.95, 3.9],
    cameraTarget: [0, 0.78, 0],
    parts: [
      {
        id: 'css_content',
        label: 'Content DOM Layer',
        role: 'Inner Text & Flex/Grid Children',
        summary: 'Topmost rendered element box holding text, icons, and nested child nodes.',
        shortcutOrTip: 'DevTools: Cmd/Ctrl+Shift+C to inspect',
        accentHex: '#38BDF8',
      },
      {
        id: 'css_padding',
        label: 'Padding Cushion Layer',
        role: 'Internal Breathing Room',
        summary: 'Expands background paint inside the border without shifting sibling boxes.',
        shortcutOrTip: 'Tailwind: px-4 py-3 · CSS padding',
        accentHex: '#10B981',
      },
      {
        id: 'css_border',
        label: 'Border & Radius Shell',
        role: 'Crisp Structural Boundary',
        summary: 'Defines the visual frame edge; use box-sizing: border-box so width stays predictable.',
        shortcutOrTip: 'border border-white/15 rounded-xl',
        accentHex: '#FF3B30',
      },
      {
        id: 'css_margin',
        label: 'Margin & Stacking Context',
        role: 'Outer Layout Spacing',
        summary: 'Separates adjacent components on screen; vertical margins collapse in normal flow.',
        shortcutOrTip: 'Prefer flex/grid gap over margin',
        accentHex: '#F59E0B',
      },
      {
        id: 'stacking_rails',
        label: 'Z-Index Elevation Guides',
        role: 'Overlay Layering Order',
        summary: 'Shows how modals, floating captions, and cursors stack above base page layers.',
        shortcutOrTip: 'z-40 Cursor · z-50 Island',
        accentHex: '#94A3B8',
      },
    ],
    buildGroup: buildCssBoxStack,
  },
  figma_autolayout: {
    id: 'figma_autolayout',
    title: 'Figma Auto-Layout & Component Stack',
    subtitle: 'Explode frames along depth to see parent constraints, gap tokens & instances',
    workflowTag: 'creative',
    workflowLabel: 'Creative · Figma UI',
    cameraPos: [3.45, 2.35, 4.1],
    cameraTarget: [0, 0.95, 0],
    parts: [
      {
        id: 'figma_frame',
        label: 'Parent Auto-Layout Frame',
        role: 'Responsive Container Bounds',
        summary: 'Controls padding, hug-contents vs. fill-container sizing, and clip rules.',
        shortcutOrTip: 'Shift+A adds Auto-Layout',
        accentHex: '#94A3B8',
      },
      {
        id: 'figma_component',
        label: 'Main Component Header',
        role: 'Master Variant Definition',
        summary: 'Diamond badge marks the source component; edits propagate to every linked instance.',
        shortcutOrTip: 'Ctrl/Cmd+Alt+K creates Component',
        accentHex: '#818CF8',
      },
      {
        id: 'figma_gap_token',
        label: 'Gap Spacing Tokens',
        role: 'Uniform Item Rhythm',
        summary: 'Maintains consistent spacing gutters between sibling cards automatically.',
        shortcutOrTip: 'Shift+Drag spacing handles',
        accentHex: '#FF3B30',
      },
      {
        id: 'figma_instances',
        label: 'Nested Card Instances',
        role: 'Reusable Child Elements',
        summary: 'Inherit layout rules while allowing safe text or state overrides per card.',
        shortcutOrTip: 'Fill Container for responsive cards',
        accentHex: '#38BDF8',
      },
    ],
    buildGroup: buildFigmaAutoLayout,
  },
  email_workflow_pipeline: {
    id: 'email_workflow_pipeline',
    title: 'Voice-to-Action Productivity Pipeline',
    subtitle: 'Trace Hold-to-Talk capture through Editable Review into Email or Paper Notes',
    workflowTag: 'productivity',
    workflowLabel: 'Productivity · Email & Notes',
    cameraPos: [3.8, 2.55, 4.1],
    cameraTarget: [0, 0.65, 0],
    parts: [
      {
        id: 'node_capture',
        label: '1. Hold-to-Talk & Capture',
        role: 'Instant Screen + Voice Input',
        summary: 'Holding Alt+Space snaps a screen frame and streams live captions next to Clicky.',
        shortcutOrTip: 'Hold Alt+Space · Alt+D Dictate',
        accentHex: '#FF3B30',
      },
      {
        id: 'node_draft',
        label: '2. Context & Draft Engine',
        role: 'Gemini or Local Model Reasoning',
        summary: 'Combines screen context, focused field, or Gmail threads to prepare structured drafts.',
        shortcutOrTip: 'Works local or via Gemini',
        accentHex: '#38BDF8',
      },
      {
        id: 'node_review',
        label: '3. Editable Review Gate',
        role: 'Toast or Paper Notepad Preview',
        summary: 'Lets you edit recipient, subject, or body in place before any email is sent.',
        shortcutOrTip: 'Enter Approve · Esc Cancel',
        accentHex: '#F59E0B',
      },
      {
        id: 'node_dispatch',
        label: '4. Verified Dispatch & Note',
        role: 'Send Email or Archive Markdown',
        summary: 'Executes the approved send or pins structured takeaways onto warm graph-paper notes.',
        shortcutOrTip: 'Alt+N opens Notepad',
        accentHex: '#10B981',
      },
      {
        id: 'pipeline_bus',
        label: 'Normalized Data Conduit',
        role: 'Zero-Full-Window Event Flow',
        summary: 'Passes context smoothly between floating overlay widgets with zero window switching.',
        shortcutOrTip: 'Esc interrupts anytime',
        accentHex: '#38BDF8',
      },
    ],
    buildGroup: buildEmailWorkflowPipeline,
  },
};

export function inferPresetForTopic(topic: string): ExplainerPresetId {
  const lower = topic.toLowerCase();
  if (/blender|3d|light|camera|shader|render|mesh|gizmo/.test(lower)) {
    return 'blender_lighting_rig';
  }
  if (/figma|auto[\s-]?layout|frame|design|component|canvas/.test(lower)) {
    return 'figma_autolayout';
  }
  if (/email|gmail|inbox|dictat|workflow|agent|schedule|research|productiv/.test(lower)) {
    return 'email_workflow_pipeline';
  }
  return 'css_box_stack';
}
