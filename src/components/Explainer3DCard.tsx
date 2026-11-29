import React, { useEffect, useMemo, useRef, useState } from 'react';
import * as THREE from 'three';
import { OrbitControls } from 'three/examples/jsm/controls/OrbitControls.js';
import { RoomEnvironment } from 'three/examples/jsm/environments/RoomEnvironment.js';
import {
  Box,
  ChevronDown,
  ChevronUp,
  Eye,
  EyeOff,
  GripHorizontal,
  Layers,
  RotateCcw,
  StickyNote,
  X,
} from 'lucide-react';
import type { ExplainerPartInfo, ExplainerPresetId, ExplainerState, PixelRect } from '../types';
import { EXPLAINER_PRESETS, EXPLAINER_PRESET_LIST } from '../lib/explainerPresets';

interface Explainer3DCardProps {
  state: ExplainerState;
  onChangePreset: (preset: ExplainerPresetId) => void;
  onChangeExploded: (value: number) => void;
  onSelectPart: (partId: string | null) => void;
  onPinToNotepad: (preset: ExplainerPresetId, selectedPart: ExplainerPartInfo | null) => void;
  onClose: () => void;
  onBoundsChange?: (rect: PixelRect | null) => void;
}

function createContactShadowTexture(): THREE.CanvasTexture {
  const canvas = document.createElement('canvas');
  canvas.width = 256;
  canvas.height = 256;
  const ctx = canvas.getContext('2d');
  if (ctx) {
    const grad = ctx.createRadialGradient(128, 128, 14, 128, 128, 124);
    grad.addColorStop(0, 'rgba(2, 6, 23, 0.72)');
    grad.addColorStop(0.55, 'rgba(2, 6, 23, 0.32)');
    grad.addColorStop(1, 'rgba(2, 6, 23, 0)');
    ctx.fillStyle = grad;
    ctx.fillRect(0, 0, 256, 256);
  }
  const tex = new THREE.CanvasTexture(canvas);
  tex.colorSpace = THREE.SRGBColorSpace;
  return tex;
}

function disposeObject3D(root: THREE.Object3D): void {
  root.traverse((obj) => {
    if (obj instanceof THREE.Mesh) {
      obj.geometry?.dispose();
      const mats = Array.isArray(obj.material) ? obj.material : [obj.material];
      mats.forEach((m) => {
        if (!m) return;
        const std = m as THREE.MeshStandardMaterial;
        std.map?.dispose();
        std.normalMap?.dispose();
        std.roughnessMap?.dispose();
        m.dispose();
      });
    }
  });
}

function afterDraw(gl: WebGLRenderingContext | WebGL2RenderingContext, done: () => void): void {
  if (typeof WebGL2RenderingContext !== 'undefined' && gl instanceof WebGL2RenderingContext) {
    const sync = gl.fenceSync(gl.SYNC_GPU_COMMANDS_COMPLETE, 0);
    if (sync) {
      gl.flush();
      let tries = 0;
      const poll = () => {
        tries++;
        const status = gl.clientWaitSync(sync, 0, 0);
        if (status === gl.ALREADY_SIGNALED || status === gl.CONDITION_SATISFIED || tries > 20) {
          gl.deleteSync(sync);
          done();
        } else {
          requestAnimationFrame(poll);
        }
      };
      requestAnimationFrame(poll);
      return;
    }
  }
  requestAnimationFrame(done);
}

export function Explainer3DCard({
  state,
  onChangePreset,
  onChangeExploded,
  onSelectPart,
  onPinToNotepad,
  onClose,
  onBoundsChange,
}: Explainer3DCardProps) {
  const cardRef = useRef<HTMLDivElement>(null);
  const canvasMountRef = useRef<HTMLDivElement>(null);

  const [pos, setPos] = useState<{ x: number; y: number }>(() => {
    if (typeof window === 'undefined') return { x: 820, y: 260 };
    return {
      x: Math.max(16, window.innerWidth - 396),
      y: Math.max(64, window.innerHeight - 404),
    };
  });
  const [hudHidden, setHudHidden] = useState(false);
  const [dockExpanded, setDockExpanded] = useState(true);
  const [hoveredPartId, setHoveredPartId] = useState<string | null>(null);
  const [contextLost, setContextLost] = useState(false);
  const [softwareNotice, setSoftwareNotice] = useState(false);

  const presetDef = useMemo(() => EXPLAINER_PRESETS[state.preset], [state.preset]);
  const activePartId = state.selectedPartId || hoveredPartId || state.highlightedPartId || null;
  const activePart = useMemo(
    () => presetDef.parts.find((p) => p.id === activePartId) ?? null,
    [presetDef.parts, activePartId]
  );

  // Refs synced cleanly into the Three.js render loop without tearing down WebGL context
  const explodedTargetRef = useRef(state.exploded);
  explodedTargetRef.current = state.exploded;

  const activePartIdRef = useRef<string | null>(activePartId);
  activePartIdRef.current = activePartId;

  const onSelectPartRef = useRef(onSelectPart);
  onSelectPartRef.current = onSelectPart;

  const onBoundsChangeRef = useRef(onBoundsChange);
  onBoundsChangeRef.current = onBoundsChange;

  const requestRenderRef = useRef<(() => void) | null>(null);
  const resetCameraRef = useRef<(() => void) | null>(null);

  // Keep floating card inside viewport on resize
  useEffect(() => {
    if (!state.open) return;
    const clampPos = () => {
      const w = window.innerWidth;
      const h = window.innerHeight;
      setPos((prev) => ({
        x: Math.max(12, Math.min(w - 384, prev.x)),
        y: Math.max(54, Math.min(h - 240, prev.y)),
      }));
    };
    clampPos();
    window.addEventListener('resize', clampPos);
    return () => window.removeEventListener('resize', clampPos);
  }, [state.open]);

  // Report bounding rect for Tauri click-through cutout without state feedback loops
  useEffect(() => {
    if (!state.open) {
      onBoundsChangeRef.current?.(null);
      return;
    }
    const el = cardRef.current;
    if (!el) return;
    const report = () => {
      const r = el.getBoundingClientRect();
      onBoundsChangeRef.current?.({
        x: Math.round(r.left),
        y: Math.round(r.top),
        w: Math.round(r.width),
        h: Math.round(r.height),
      });
    };
    report();
    const obs = new ResizeObserver(report);
    obs.observe(el);
    return () => {
      obs.disconnect();
      onBoundsChangeRef.current?.(null);
    };
  }, [state.open, pos.x, pos.y, dockExpanded, hudHidden]);

  // Trigger render when external props (exploded, highlight, selection) update
  useEffect(() => {
    requestRenderRef.current?.();
  }, [state.exploded, activePartId, state.open]);

  // Mount Three.js WebGL scene into isolated canvas container
  useEffect(() => {
    if (!state.open) return;
    const mount = canvasMountRef.current;
    if (!mount) return;

    const width = Math.max(240, mount.clientWidth || 360);
    const height = Math.max(180, mount.clientHeight || 226);

    const renderer = new THREE.WebGLRenderer({
      antialias: true,
      alpha: false,
      powerPreference: 'high-performance',
    });

    const gl = renderer.getContext();
    let rendererName = '';
    try {
      const dbg = gl.getExtension('WEBGL_debug_renderer_info');
      rendererName = dbg ? String(gl.getParameter(dbg.UNMASKED_RENDERER_WEBGL) ?? '') : '';
    } catch {
      rendererName = '';
    }
    const isSoftwareGl = /SwiftShader|llvmpipe|softpipe|Software|Basic Render/i.test(rendererName);
    setSoftwareNotice(isSoftwareGl);

    renderer.setPixelRatio(isSoftwareGl ? 1 : Math.min(window.devicePixelRatio || 1, 2));
    renderer.setSize(width, height, false);
    renderer.toneMapping = THREE.ACESFilmicToneMapping;
    renderer.toneMappingExposure = 1.06;
    renderer.outputColorSpace = THREE.SRGBColorSpace;
    renderer.shadowMap.enabled = !isSoftwareGl;
    renderer.shadowMap.type = THREE.PCFSoftShadowMap;
    renderer.domElement.style.display = 'block';
    renderer.domElement.style.width = '100%';
    renderer.domElement.style.height = '100%';
    renderer.domElement.style.touchAction = 'none';

    mount.replaceChildren(renderer.domElement);

    const scene = new THREE.Scene();
    scene.background = new THREE.Color('#0c1220');
    scene.fog = new THREE.Fog('#0c1220', 8.5, 16);

    const pmrem = new THREE.PMREMGenerator(renderer);
    const roomEnv = new RoomEnvironment();
    const envTarget = pmrem.fromScene(roomEnv, 0.04);
    scene.environment = envTarget.texture;
    roomEnv.dispose();

    const def = EXPLAINER_PRESETS[state.preset];
    const camera = new THREE.PerspectiveCamera(42, width / height, 0.1, 45);
    camera.position.set(...def.cameraPos);

    const controls = new OrbitControls(camera, renderer.domElement);
    controls.target.set(...def.cameraTarget);
    controls.enableDamping = !isSoftwareGl;
    controls.dampingFactor = 0.08;
    controls.enablePan = false;
    controls.minDistance = 2.4;
    controls.maxDistance = 9.2;
    controls.maxPolarAngle = Math.PI * 0.48;
    controls.update();

    const hemiLight = new THREE.HemisphereLight(0x93c5fd, 0x0f172a, 0.85);
    scene.add(hemiLight);

    const keyLight = new THREE.DirectionalLight(0xfff1dc, 2.25);
    keyLight.position.set(4.5, 6.2, 4.2);
    keyLight.castShadow = !isSoftwareGl;
    keyLight.shadow.mapSize.set(1024, 1024);
    keyLight.shadow.camera.near = 1;
    keyLight.shadow.camera.far = 16;
    keyLight.shadow.camera.left = -3.4;
    keyLight.shadow.camera.right = 3.4;
    keyLight.shadow.camera.top = 3.4;
    keyLight.shadow.camera.bottom = -3.4;
    keyLight.shadow.bias = -0.0004;
    scene.add(keyLight);

    const rimLight = new THREE.DirectionalLight(0x38bdf8, 0.9);
    rimLight.position.set(-4.2, 3.0, -3.6);
    scene.add(rimLight);

    // Contact shadow grounding plane
    const shadowTex = createContactShadowTexture();
    const shadowPlane = new THREE.Mesh(
      new THREE.PlaneGeometry(6.8, 6.8),
      new THREE.MeshBasicMaterial({
        map: shadowTex,
        transparent: true,
        depthWrite: false,
      })
    );
    shadowPlane.rotation.x = -Math.PI / 2;
    shadowPlane.position.y = 0.004;
    scene.add(shadowPlane);

    const maxAnisotropy = Math.min(8, renderer.capabilities.getMaxAnisotropy?.() || 1);
    const modelGroup = def.buildGroup(isSoftwareGl, maxAnisotropy);
    scene.add(modelGroup);

    // Record original emissive properties for clean hover/selection highlights
    const origEmissive = new Map<THREE.MeshStandardMaterial, { hex: number; intensity: number }>();
    modelGroup.traverse((child) => {
      if (child instanceof THREE.Mesh) {
        const mats = Array.isArray(child.material) ? child.material : [child.material];
        mats.forEach((m) => {
          if (m instanceof THREE.MeshStandardMaterial && !origEmissive.has(m)) {
            origEmissive.set(m, {
              hex: m.emissive.getHex(),
              intensity: m.emissiveIntensity,
            });
          }
        });
      }
    });

    let currentExplode = explodedTargetRef.current;
    let rafId = 0;
    let renderScheduled = false;
    let awaitingGpu = false;
    let destroyed = false;
    let lastTime = performance.now();

    const applyExplodeAndHighlight = (dt: number): boolean => {
      const target = explodedTargetRef.current;
      const prev = currentExplode;
      currentExplode = THREE.MathUtils.damp(currentExplode, target, 10, Math.min(0.05, dt));
      if (Math.abs(currentExplode - target) < 0.002) {
        currentExplode = target;
      }

      const selectedId = activePartIdRef.current;
      modelGroup.children.forEach((child) => {
        const basePos = child.userData.basePos as THREE.Vector3 | undefined;
        const offset = child.userData.explodeOffset as THREE.Vector3 | undefined;
        if (basePos && offset) {
          child.position.set(
            basePos.x + offset.x * currentExplode,
            basePos.y + offset.y * currentExplode,
            basePos.z + offset.z * currentExplode
          );
        }

        const partId = child.userData.partId as string | undefined;
        if (partId) {
          const isHighlighted = selectedId === partId;
          child.traverse((mesh) => {
            if (mesh instanceof THREE.Mesh) {
              const mats = Array.isArray(mesh.material) ? mesh.material : [mesh.material];
              mats.forEach((m) => {
                if (m instanceof THREE.MeshStandardMaterial) {
                  const base = origEmissive.get(m);
                  if (!base) return;
                  if (isHighlighted) {
                    m.emissive.setHex(0x38bdf8);
                    m.emissiveIntensity = Math.max(0.42, base.intensity + 0.35);
                  } else {
                    m.emissive.setHex(base.hex);
                    m.emissiveIntensity = base.intensity;
                  }
                }
              });
            }
          });
        }
      });

      return Math.abs(currentExplode - target) > 0.002 || Math.abs(prev - currentExplode) > 0.0005;
    };

    const drawFrame = () => {
      renderScheduled = false;
      if (destroyed) return;
      const now = performance.now();
      const dt = Math.max(0.001, (now - lastTime) / 1000);
      lastTime = now;

      const dampingMoved = controls.update();
      const explodeAnimating = applyExplodeAndHighlight(dt);
      renderer.render(scene, camera);

      if (isSoftwareGl) {
        awaitingGpu = true;
        afterDraw(gl, () => {
          awaitingGpu = false;
          if (!destroyed && (dampingMoved || explodeAnimating)) {
            scheduleRender();
          }
        });
      } else if (dampingMoved || explodeAnimating) {
        scheduleRender();
      }
    };

    const scheduleRender = () => {
      if (destroyed || renderScheduled || awaitingGpu) return;
      renderScheduled = true;
      rafId = requestAnimationFrame(drawFrame);
    };

    requestRenderRef.current = scheduleRender;
    resetCameraRef.current = () => {
      camera.position.set(...def.cameraPos);
      controls.target.set(...def.cameraTarget);
      controls.update();
      scheduleRender();
    };

    controls.addEventListener('change', scheduleRender);

    // Raycasting for hover & click part inspection (never swallows orbit drags)
    const raycaster = new THREE.Raycaster();
    const pointerNdc = new THREE.Vector2();
    let downX = 0;
    let downY = 0;

    const findPartIdAtEvent = (e: PointerEvent): string | null => {
      const rect = renderer.domElement.getBoundingClientRect();
      if (rect.width <= 0 || rect.height <= 0) return null;
      pointerNdc.x = ((e.clientX - rect.left) / rect.width) * 2 - 1;
      pointerNdc.y = -((e.clientY - rect.top) / rect.height) * 2 + 1;
      raycaster.setFromCamera(pointerNdc, camera);
      const hits = raycaster.intersectObjects(modelGroup.children, true);
      for (const hit of hits) {
        let obj: THREE.Object3D | null = hit.object;
        while (obj && obj !== modelGroup) {
          if (typeof obj.userData.partId === 'string') {
            return obj.userData.partId;
          }
          obj = obj.parent;
        }
      }
      return null;
    };

    const onPointerDown = (e: PointerEvent) => {
      downX = e.clientX;
      downY = e.clientY;
    };
    const onPointerMove = (e: PointerEvent) => {
      if (e.buttons !== 0) return;
      const hitId = findPartIdAtEvent(e);
      setHoveredPartId((prev) => (prev === hitId ? prev : hitId));
      renderer.domElement.style.cursor = hitId ? 'pointer' : 'grab';
    };
    const onPointerLeave = () => {
      setHoveredPartId(null);
      renderer.domElement.style.cursor = 'grab';
    };
    const onPointerUp = (e: PointerEvent) => {
      const moved = Math.hypot(e.clientX - downX, e.clientY - downY);
      if (moved > 5) return; // Orbit drag — ignore click selection
      const hitId = findPartIdAtEvent(e);
      onSelectPartRef.current(hitId);
      scheduleRender();
    };

    renderer.domElement.addEventListener('pointerdown', onPointerDown);
    renderer.domElement.addEventListener('pointermove', onPointerMove);
    renderer.domElement.addEventListener('pointerleave', onPointerLeave);
    renderer.domElement.addEventListener('pointerup', onPointerUp);

    const onContextLost = (ev: Event) => {
      ev.preventDefault();
      setContextLost(true);
    };
    const onContextRestored = () => {
      setContextLost(false);
      scheduleRender();
    };
    renderer.domElement.addEventListener('webglcontextlost', onContextLost);
    renderer.domElement.addEventListener('webglcontextrestored', onContextRestored);

    const resizeObs = new ResizeObserver((entries) => {
      for (const entry of entries) {
        const w = Math.max(240, Math.round(entry.contentRect.width));
        const h = Math.max(180, Math.round(entry.contentRect.height));
        camera.aspect = w / h;
        camera.updateProjectionMatrix();
        renderer.setSize(w, h, false);
        scheduleRender();
      }
    });
    resizeObs.observe(mount);

    applyExplodeAndHighlight(0.016);
    scheduleRender();

    return () => {
      destroyed = true;
      cancelAnimationFrame(rafId);
      resizeObs.disconnect();
      controls.removeEventListener('change', scheduleRender);
      controls.dispose();
      renderer.domElement.removeEventListener('pointerdown', onPointerDown);
      renderer.domElement.removeEventListener('pointermove', onPointerMove);
      renderer.domElement.removeEventListener('pointerleave', onPointerLeave);
      renderer.domElement.removeEventListener('pointerup', onPointerUp);
      renderer.domElement.removeEventListener('webglcontextlost', onContextLost);
      renderer.domElement.removeEventListener('webglcontextrestored', onContextRestored);

      disposeObject3D(modelGroup);
      shadowPlane.geometry.dispose();
      (shadowPlane.material as THREE.Material).dispose();
      shadowTex.dispose();
      envTarget.dispose();
      pmrem.dispose();
      renderer.dispose();
      requestRenderRef.current = null;
      resetCameraRef.current = null;
      mount.replaceChildren();
    };
  }, [state.open, state.preset]);

  if (!state.open) return null;

  const startCardDrag = (e: React.PointerEvent) => {
    if ((e.target as HTMLElement).closest('button, select, input')) return;
    e.preventDefault();
    const startX = e.clientX;
    const startY = e.clientY;
    const origX = pos.x;
    const origY = pos.y;

    const onMove = (ev: PointerEvent) => {
      setPos({
        x: Math.max(8, Math.min(window.innerWidth - 384, origX + (ev.clientX - startX))),
        y: Math.max(48, Math.min(window.innerHeight - 240, origY + (ev.clientY - startY))),
      });
    };
    const onUp = () => {
      window.removeEventListener('pointermove', onMove);
      window.removeEventListener('pointerup', onUp);
    };
    window.addEventListener('pointermove', onMove);
    window.addEventListener('pointerup', onUp);
  };

  return (
    <div
      ref={cardRef}
      role="region"
      aria-label="Interactive 3D Visual Explainer"
      style={{ left: pos.x, top: pos.y }}
      className="pointer-events-auto fixed z-30 w-[min(372px,92vw)] overflow-hidden rounded-2xl border border-white/15 bg-neutral-950/96 text-slate-100 shadow-[0_20px_56px_rgba(0,0,0,0.65)]"
    >
      {/* Draggable Title Bar (outside WebGL canvas) */}
      <div
        onPointerDown={startCardDrag}
        className="flex cursor-grab items-center justify-between gap-2 border-b border-white/10 bg-slate-950 px-3 py-2 active:cursor-grabbing"
      >
        <div className="flex min-w-0 items-center gap-2">
          <GripHorizontal className="h-3.5 w-3.5 shrink-0 text-slate-400" />
          <Box className="h-3.5 w-3.5 shrink-0 text-sky-400" />
          <div className="min-w-0">
            <div className="truncate text-xs font-semibold text-white">
              {state.title || presetDef.title}
            </div>
            <div className="truncate text-[10px] text-slate-400">{presetDef.workflowLabel}</div>
          </div>
        </div>
        <button
          type="button"
          onClick={onClose}
          title="Close 3D Explainer (Alt+3)"
          aria-label="Close 3D Explainer"
          className="inline-flex h-6 w-6 shrink-0 items-center justify-center rounded-md text-slate-400 hover:bg-white/10 hover:text-white"
        >
          <X className="h-3.5 w-3.5" />
        </button>
      </div>

      {/* Isolated WebGL Canvas Viewport — zero backdrop-filter or blur over canvas */}
      <div className="relative h-[226px] w-full bg-[#0c1220]">
        <div ref={canvasMountRef} className="h-full w-full" />

        {contextLost && (
          <div className="absolute inset-0 flex items-center justify-center bg-slate-950/90 text-xs text-slate-300">
            Restoring 3D viewport...
          </div>
        )}

        {/* Lightweight non-blurred corner callout only when HUD is visible */}
        {!hudHidden && (
          <div className="pointer-events-none absolute inset-x-2.5 top-2.5 flex items-start justify-between gap-2">
            {activePart ? (
              <div className="max-w-[260px] rounded-lg border border-white/15 bg-slate-950/88 px-2.5 py-1.5 text-[11px] shadow-md">
                <div className="flex items-center gap-1.5 font-semibold text-white">
                  <span
                    className="h-2 w-2 shrink-0 rounded-full"
                    style={{ backgroundColor: activePart.accentHex }}
                  />
                  <span className="truncate">{activePart.label}</span>
                </div>
                <div className="mt-0.5 text-[10px] text-sky-300">{activePart.role}</div>
                <div className="mt-0.5 leading-snug text-slate-300">{activePart.summary}</div>
                {activePart.shortcutOrTip && (
                  <div className="mt-1 font-mono text-[10px] text-amber-300">
                    {activePart.shortcutOrTip}
                  </div>
                )}
              </div>
            ) : (
              <div className="rounded-md border border-white/10 bg-slate-950/80 px-2 py-1 text-[10px] text-slate-300">
                Orbit drag · Click any part to inspect
              </div>
            )}

            {softwareNotice && (
              <span className="rounded bg-slate-950/80 px-1.5 py-0.5 font-mono text-[9px] text-slate-400">
                SW
              </span>
            )}
          </div>
        )}
      </div>

      {/* Single Compact Collapsible Bottom Control Dock (no flanking side cards) */}
      <div className="border-t border-white/10 bg-slate-950 px-3 py-2">
        <div className="flex items-center justify-between gap-2">
          <button
            type="button"
            onClick={() => onChangeExploded(state.exploded > 0.5 ? 0 : 1)}
            className={`inline-flex items-center gap-1 rounded-md border px-2 py-1 text-[11px] font-medium transition-colors whitespace-nowrap ${
              state.exploded > 0.5
                ? 'border-sky-500/45 bg-sky-500/20 text-sky-200'
                : 'border-white/12 bg-white/5 text-slate-200 hover:bg-white/10'
            }`}
          >
            <Layers className="h-3 w-3" />
            <span>{state.exploded > 0.5 ? 'Collapse' : 'Explode'}</span>
          </button>

          <select
            value={state.preset}
            onChange={(e) => onChangePreset(e.target.value as ExplainerPresetId)}
            aria-label="Choose 3D explainer model"
            className="min-w-0 flex-1 rounded-md border border-white/12 bg-white/5 px-2 py-1 text-[11px] text-slate-100 focus:outline-none"
          >
            {EXPLAINER_PRESET_LIST.map((item) => (
              <option key={item.id} value={item.id} className="bg-slate-900 text-white">
                {item.shortLabel}
              </option>
            ))}
          </select>

          <button
            type="button"
            onClick={() => setDockExpanded((v) => !v)}
            aria-label={dockExpanded ? 'Collapse 3D tools' : 'Expand 3D tools'}
            className="inline-flex h-6 w-6 shrink-0 items-center justify-center rounded-md border border-white/10 bg-white/5 text-slate-300 hover:text-white"
          >
            {dockExpanded ? <ChevronDown className="h-3 w-3" /> : <ChevronUp className="h-3 w-3" />}
          </button>
        </div>

        {dockExpanded && (
          <div className="mt-2 space-y-2 border-t border-white/8 pt-2">
            <div className="flex items-center gap-2 text-[10px] text-slate-400">
              <span className="shrink-0">Spread</span>
              <input
                type="range"
                min={0}
                max={100}
                value={Math.round(state.exploded * 100)}
                onChange={(e) => onChangeExploded(Number(e.target.value) / 100)}
                className="h-1.5 min-w-0 flex-1 accent-sky-400"
              />
              <span className="w-8 text-right font-mono tabular-nums text-slate-300">
                {Math.round(state.exploded * 100)}%
              </span>
            </div>

            <div className="flex items-center justify-between gap-1.5">
              <button
                type="button"
                onClick={() => resetCameraRef.current?.()}
                className="inline-flex items-center gap-1 rounded-md border border-white/10 bg-white/5 px-2 py-1 text-[10px] font-medium text-slate-200 hover:bg-white/10"
              >
                <RotateCcw className="h-2.5 w-2.5" />
                <span>Reset</span>
              </button>

              <button
                type="button"
                onClick={() => setHudHidden((v) => !v)}
                className="inline-flex items-center gap-1 rounded-md border border-white/10 bg-white/5 px-2 py-1 text-[10px] font-medium text-slate-200 hover:bg-white/10"
              >
                {hudHidden ? <Eye className="h-2.5 w-2.5" /> : <EyeOff className="h-2.5 w-2.5" />}
                <span>{hudHidden ? 'Show HUD' : 'Hide HUD'}</span>
              </button>

              <button
                type="button"
                onClick={() => onPinToNotepad(state.preset, activePart)}
                className="inline-flex items-center gap-1 rounded-md border border-amber-400/35 bg-amber-500/15 px-2 py-1 text-[10px] font-medium text-amber-200 hover:bg-amber-500/25"
              >
                <StickyNote className="h-2.5 w-2.5" />
                <span>Pin Note</span>
              </button>
            </div>
          </div>
        )}
      </div>
    </div>
  );
}
