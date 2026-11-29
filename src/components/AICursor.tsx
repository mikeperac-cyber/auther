import { useCallback, useEffect, useRef, useState } from 'react';
import {
  AnimatePresence,
  motion,
  type MotionValue,
  useMotionValue,
  useSpring,
  useTransform,
} from 'motion/react';
import {
  Box,
  Copy,
  ExternalLink,
  EyeOff,
  Grab,
  Keyboard,
  Mic,
  MousePointer2,
  MousePointerClick,
  PenTool,
  Pin,
  PinOff,
  RotateCcw,
  Search,
  StickyNote,
  X,
} from 'lucide-react';
import type {
  CursorActivityState,
  DragGhostState,
  NormalizedPoint,
  NormalizedRect,
  PinnedCursorTarget,
  PixelRect,
  UiaElementSummary,
  VoiceCaptionState,
} from '../types';
import { normRectToPixel, normToPixel, pixelToNorm, type ViewportBounds } from '../lib/coordinates';
import { buildDragTetherPath } from '../lib/dragTether';
import { PIN_COLOR_PRESETS } from '../lib/pinPresets';
import { resolveContextualUiaAction, type ContextualUiaAction } from '../lib/uiaActions';

interface AICursorProps {
  position: NormalizedPoint;
  osCursorNorm?: NormalizedPoint | null;
  pinnedTargets?: PinnedCursorTarget[];
  activePinId?: string | null;
  uiaElements?: UiaElementSummary[];
  label?: string;
  visible: boolean;
  followCursor: boolean;
  activated: boolean;
  activityState: CursorActivityState;
  bounds: ViewportBounds;
  targetFlash: { point: NormalizedPoint; button: string; key: number } | null;
  dragGhost?: DragGhostState | null;
  voiceCaption?: VoiceCaptionState | null;
  externalContextMenu?: { x: number; y: number; key: number } | null;
  onJumpToSearch?: () => void;
  onResetPosition?: () => void;
  onHideCursor?: () => void;
  onStartPinPick?: () => void;
  onActivatePin?: (pinId: string) => void;
  onUnpinAll?: () => void;
  onStartDrag?: (source: { point: NormalizedPoint; label?: string; rect?: NormalizedRect }) => void;
  onReleaseDrag?: (dropPoint: NormalizedPoint) => void;
  onContextualUiaAction?: (action: ContextualUiaAction) => void;
  onOpenNotepad?: () => void;
  onPinCaptionToNotepad?: (caption: VoiceCaptionState) => void;
  onDismissCaption?: () => void;
  onStartDictation?: () => void;
  onToggle3DExplainer?: () => void;
  onMenuBoundsChange?: (rect: PixelRect | null) => void;
  resetSignal?: number;
}

const FOLLOW_SPRING_CONFIG = {
  stiffness: 280,
  damping: 26,
  mass: 0.55,
  restDelta: 0.01,
};

const TRAIL_ECHOES = [
  { stiffness: 215, damping: 25, mass: 0.62, maxOpacity: 0.42, scale: 0.92, blur: 0 },
  { stiffness: 170, damping: 23, mass: 0.68, maxOpacity: 0.28, scale: 0.84, blur: 0.4 },
  { stiffness: 130, damping: 21, mass: 0.74, maxOpacity: 0.17, scale: 0.76, blur: 0.8 },
  { stiffness: 98, damping: 19, mass: 0.8, maxOpacity: 0.09, scale: 0.68, blur: 1.2 },
] as const;

interface CursorTrailEchoProps {
  targetX: MotionValue<number>;
  targetY: MotionValue<number>;
  leadX: MotionValue<number>;
  leadY: MotionValue<number>;
  trailPower: MotionValue<number>;
  config: (typeof TRAIL_ECHOES)[number];
}

function CursorTrailEcho({
  targetX,
  targetY,
  leadX,
  leadY,
  trailPower,
  config,
}: CursorTrailEchoProps) {
  const echoX = useSpring(targetX, {
    stiffness: config.stiffness,
    damping: config.damping,
    mass: config.mass,
    restDelta: 0.01,
  });
  const echoY = useSpring(targetY, {
    stiffness: config.stiffness,
    damping: config.damping,
    mass: config.mass,
    restDelta: 0.01,
  });

  const opacity = useTransform(
    [leadX, leadY, echoX, echoY, trailPower],
    ([lx, ly, ex, ey, power]: number[]) => {
      const dist = Math.hypot(lx - ex, ly - ey);
      const motionFactor = Math.min(1, Math.max(0, (dist - 2) / 26));
      return Math.min(config.maxOpacity, power * motionFactor * config.maxOpacity);
    }
  );

  return (
    <motion.div
      aria-hidden="true"
      style={{
        x: echoX,
        y: echoY,
        opacity,
        scale: config.scale,
        filter: config.blur > 0 ? `blur(${config.blur}px)` : undefined,
      }}
      className="pointer-events-none absolute left-0 top-0 origin-top-left"
    >
      <svg
        width="24"
        height="24"
        viewBox="0 0 24 24"
        fill="none"
        className="-translate-x-1 -translate-y-0.5 drop-shadow-[0_0_8px_rgba(255,59,48,0.6)]"
      >
        <path
          d="M4.6 2.8L17.6 14.1C18.4 14.8 17.9 16 16.8 16L11 15.8L6.4 19.8C5.6 20.5 4.4 19.9 4.4 18.8L4.6 2.8Z"
          fill="#FF3B30"
        />
      </svg>
    </motion.div>
  );
}

export function AICursor(props: AICursorProps) {
  const hasPins = (props.pinnedTargets?.length ?? 0) > 0;
  const shouldRender = props.visible || props.followCursor || hasPins || Boolean(props.dragGhost);
  if (!shouldRender) return null;
  return <AICursorCanvas {...props} />;
}

function AICursorCanvas({
  position,
  osCursorNorm,
  pinnedTargets = [],
  activePinId,
  uiaElements = [],
  label,
  followCursor,
  activated,
  activityState,
  bounds,
  targetFlash,
  dragGhost,
  voiceCaption,
  externalContextMenu,
  onJumpToSearch,
  onResetPosition,
  onHideCursor,
  onStartPinPick,
  onActivatePin,
  onUnpinAll,
  onStartDrag,
  onReleaseDrag,
  onContextualUiaAction,
  onOpenNotepad,
  onPinCaptionToNotepad,
  onDismissCaption,
  onStartDictation,
  onToggle3DExplainer,
  onMenuBoundsChange,
  resetSignal,
}: AICursorProps) {
  const activePin = activePinId
    ? pinnedTargets.find((p) => p.id === activePinId) ?? null
    : null;
  const activePreset = activePin ? PIN_COLOR_PRESETS[activePin.color] ?? PIN_COLOR_PRESETS.rose : null;
  const isDragging = activityState === 'dragging' || Boolean(dragGhost);
  const isAutonomousDrag = isDragging && !dragGhost?.interactive;
  const isAutonomousAction =
    activityState === 'pointing' ||
    activityState === 'drawing' ||
    activityState === 'writing' ||
    activityState === 'clicking' ||
    isAutonomousDrag;

  const [menuPos, setMenuPos] = useState<{ x: number; y: number } | null>(null);
  const menuRef = useRef<HTMLDivElement>(null);

  const openMenuAt = useCallback((rawX: number, rawY: number) => {
    const w = typeof window !== 'undefined' ? window.innerWidth : 1280;
    const h = typeof window !== 'undefined' ? window.innerHeight : 720;
    setMenuPos({
      x: Math.max(8, Math.min(w - 224, rawX)),
      y: Math.max(8, Math.min(h - 280, rawY)),
    });
  }, []);

  useEffect(() => {
    if (!externalContextMenu) return;
    openMenuAt(externalContextMenu.x, externalContextMenu.y);
  }, [externalContextMenu, openMenuAt]);

  const onMenuBoundsChangeRef = useRef(onMenuBoundsChange);
  onMenuBoundsChangeRef.current = onMenuBoundsChange;

  useEffect(() => {
    if (!menuPos) {
      onMenuBoundsChangeRef.current?.(null);
      return;
    }

    const reportMenuBounds = () => {
      const el = menuRef.current;
      if (!el) return;
      const r = el.getBoundingClientRect();
      onMenuBoundsChangeRef.current?.({
        x: Math.round(r.left),
        y: Math.round(r.top),
        w: Math.round(r.width),
        h: Math.round(r.height),
      });
    };
    reportMenuBounds();

    const onPointerDown = (e: MouseEvent) => {
      if (menuRef.current && !menuRef.current.contains(e.target as Node)) {
        setMenuPos(null);
      }
    };
    const onKeyDown = (e: KeyboardEvent) => {
      if (e.key === 'Escape') {
        setMenuPos(null);
      }
    };
    window.addEventListener('mousedown', onPointerDown);
    window.addEventListener('keydown', onKeyDown);
    return () => {
      window.removeEventListener('mousedown', onPointerDown);
      window.removeEventListener('keydown', onKeyDown);
      onMenuBoundsChangeRef.current?.(null);
    };
  }, [menuPos]);

  const initialPx = normToPixel(position, bounds);
  const targetX = useMotionValue(initialPx.x);
  const targetY = useMotionValue(initialPx.y);
  const springX = useSpring(targetX, FOLLOW_SPRING_CONFIG);
  const springY = useSpring(targetY, FOLLOW_SPRING_CONFIG);

  const sourcePx = dragGhost ? normToPixel(dragGhost.sourcePoint, bounds) : null;
  const sourceX = useMotionValue(sourcePx?.x ?? initialPx.x);
  const sourceY = useMotionValue(sourcePx?.y ?? initialPx.y);

  const sourcePxX = sourcePx?.x;
  const sourcePxY = sourcePx?.y;

  useEffect(() => {
    if (sourcePxX === undefined || sourcePxY === undefined) return;
    sourceX.set(sourcePxX);
    sourceY.set(sourcePxY);
  }, [sourcePxX, sourcePxY, sourceX, sourceY]);

  const tetherPath = useTransform(
    [sourceX, sourceY, springX, springY],
    ([sx, sy, tx, ty]: number[]) => buildDragTetherPath({ x: sx, y: sy }, { x: tx, y: ty })
  );

  // Release interactive drag-and-drop ghost on pointer click or Escape
  useEffect(() => {
    if (!dragGhost?.interactive) return;
    let armed = false;
    const armTimer = window.setTimeout(() => {
      armed = true;
    }, 60);

    const onPointerDown = (e: MouseEvent) => {
      if (!armed) return;
      if (e.button !== 0) return;
      e.preventDefault();
      e.stopPropagation();
      onReleaseDrag?.(pixelToNorm(e.clientX, e.clientY, bounds));
    };
    const onKeyDown = (e: KeyboardEvent) => {
      if (e.key === 'Escape') {
        e.preventDefault();
        onReleaseDrag?.(pixelToNorm(springX.get(), springY.get(), bounds));
      }
    };

    window.addEventListener('mousedown', onPointerDown, true);
    window.addEventListener('keydown', onKeyDown, true);
    return () => {
      window.clearTimeout(armTimer);
      window.removeEventListener('mousedown', onPointerDown, true);
      window.removeEventListener('keydown', onKeyDown, true);
    };
  }, [bounds, dragGhost?.interactive, onReleaseDrag, springX, springY]);

  const trailActiveTarget = useMotionValue(isAutonomousAction ? 1 : 0);
  const trailPower = useSpring(trailActiveTarget, { stiffness: 180, damping: 24 });
  const trailTimerRef = useRef<number | null>(null);

  const lastBrowserMouseRef = useRef<{ x: number; y: number } | null>(null);
  const hasInitializedRef = useRef(false);
  const [hoveredUiaAction, setHoveredUiaAction] = useState<ContextualUiaAction | null>(null);
  const hoveredUiaIdRef = useRef<string | null>(null);

  const syncHoveredUia = useCallback(
    (normPt: NormalizedPoint | null | undefined) => {
      const next = resolveContextualUiaAction(normPt, uiaElements);
      const nextId = next ? `${next.element.id}:${next.kind}` : null;
      if (hoveredUiaIdRef.current !== nextId) {
        hoveredUiaIdRef.current = nextId;
        setHoveredUiaAction(next);
      }
    },
    [uiaElements]
  );

  useEffect(() => {
    if (osCursorNorm) {
      syncHoveredUia(osCursorNorm);
    } else if (uiaElements.length === 0 && hoveredUiaIdRef.current !== null) {
      hoveredUiaIdRef.current = null;
      setHoveredUiaAction(null);
    }
  }, [osCursorNorm, syncHoveredUia, uiaElements.length]);

  useEffect(() => {
    if (resetSignal) {
      lastBrowserMouseRef.current = null;
    }
  }, [resetSignal]);

  // Activate fading motion trail during rapid click-to-action sequences & target flashes
  useEffect(() => {
    if (isAutonomousAction || targetFlash) {
      if (trailTimerRef.current) {
        window.clearTimeout(trailTimerRef.current);
        trailTimerRef.current = null;
      }
      trailActiveTarget.set(1);
      if (!isAutonomousAction && targetFlash) {
        trailTimerRef.current = window.setTimeout(() => {
          trailActiveTarget.set(0);
          trailTimerRef.current = null;
        }, 550);
      }
    } else {
      if (trailTimerRef.current) window.clearTimeout(trailTimerRef.current);
      trailTimerRef.current = window.setTimeout(() => {
        trailActiveTarget.set(0);
        trailTimerRef.current = null;
      }, 320);
    }

    return () => {
      if (trailTimerRef.current) {
        window.clearTimeout(trailTimerRef.current);
        trailTimerRef.current = null;
      }
    };
  }, [isAutonomousAction, targetFlash, trailActiveTarget]);

  // Continuously drive target MotionValues from browser mouse without forcing React re-renders
  useEffect(() => {
    if ((!followCursor && !dragGhost?.interactive) || (activePin && !dragGhost?.interactive) || menuPos) return;
    const onMove = (e: MouseEvent) => {
      const targetEl = e.target as HTMLElement | null;
      if (targetEl?.closest('[data-uia-action-badge="true"]')) {
        return;
      }

      const clampedX = Math.min(window.innerWidth - 36, Math.max(6, e.clientX + 24));
      const clampedY = Math.min(window.innerHeight - 36, Math.max(6, e.clientY + 20));
      lastBrowserMouseRef.current = { x: clampedX, y: clampedY };

      if (!osCursorNorm && uiaElements.length > 0) {
        syncHoveredUia(pixelToNorm(e.clientX, e.clientY, bounds));
      }

      if (!isAutonomousAction && !osCursorNorm) {
        if (!hasInitializedRef.current) {
          springX.jump(clampedX);
          springY.jump(clampedY);
          hasInitializedRef.current = true;
        }
        targetX.set(clampedX);
        targetY.set(clampedY);
      }
    };
    window.addEventListener('mousemove', onMove, { passive: true });
    return () => window.removeEventListener('mousemove', onMove);
  }, [
    activePin,
    bounds,
    dragGhost?.interactive,
    followCursor,
    isAutonomousAction,
    menuPos,
    osCursorNorm,
    springX,
    springY,
    syncHoveredUia,
    targetX,
    targetY,
    uiaElements.length,
  ]);

  // Smoothly spring to OS cursor stream, active pinned anchor, or autonomous command coordinates
  useEffect(() => {
    let nextPx = normToPixel(position, bounds);
    if (!isAutonomousAction) {
      if (activePin && !dragGhost?.interactive) {
        nextPx = normToPixel(activePin.point, bounds);
      } else if (followCursor || dragGhost?.interactive) {
        if (osCursorNorm) {
          const osPx = normToPixel(osCursorNorm, bounds);
          nextPx = {
            x: Math.min(bounds.originX + bounds.widthPx - 36, Math.max(bounds.originX + 6, osPx.x + 24)),
            y: Math.min(bounds.originY + bounds.heightPx - 36, Math.max(bounds.originY + 6, osPx.y + 20)),
          };
        } else if (lastBrowserMouseRef.current) {
          nextPx = lastBrowserMouseRef.current;
        }
      }
    }

    if (!hasInitializedRef.current) {
      springX.jump(nextPx.x);
      springY.jump(nextPx.y);
      hasInitializedRef.current = true;
    }
    targetX.set(nextPx.x);
    targetY.set(nextPx.y);
  }, [
    activePin?.id,
    activePin?.point.x,
    activePin?.point.y,
    bounds.originX,
    bounds.originY,
    bounds.widthPx,
    bounds.heightPx,
    dragGhost?.interactive,
    followCursor,
    isAutonomousAction,
    osCursorNorm?.x,
    osCursorNorm?.y,
    position.x,
    position.y,
    springX,
    springY,
    targetX,
    targetY,
  ]);

  const flashPx = targetFlash ? normToPixel(targetFlash.point, bounds) : null;
  const sourceRectPx = dragGhost?.sourceRect ? normRectToPixel(dragGhost.sourceRect, bounds) : null;
  const hoveredUiaRectPx =
    hoveredUiaAction && !isAutonomousAction && !activePin && !isDragging
      ? normRectToPixel(hoveredUiaAction.element.rect, bounds)
      : null;

  return (
    <div className="pointer-events-none fixed inset-0 z-40 overflow-hidden">
      {/* Subtle hover outline around supported UIA control under cursor */}
      {hoveredUiaRectPx && hoveredUiaAction && (
        <div
          style={{
            left: hoveredUiaRectPx.x,
            top: hoveredUiaRectPx.y,
            width: hoveredUiaRectPx.w,
            height: hoveredUiaRectPx.h,
          }}
          className="absolute rounded-md border border-dashed border-sky-400/55 bg-sky-500/6"
        />
      )}

      {/* Color-coded bounding highlights & secondary pin markers for all pinned elements */}
      <AnimatePresence>
        {pinnedTargets.map((pin) => {
          const preset = PIN_COLOR_PRESETS[pin.color] ?? PIN_COLOR_PRESETS.rose;
          const rectPx = pin.rect ? normRectToPixel(pin.rect, bounds) : null;
          const ptPx = normToPixel(pin.point, bounds);
          const isActive = activePin?.id === pin.id;

          return (
            <motion.div
              key={pin.id}
              initial={{ opacity: 0, scale: 0.96 }}
              animate={{ opacity: 1, scale: 1 }}
              exit={{ opacity: 0, scale: 0.88 }}
              transition={{ duration: 0.16, ease: [0.16, 1, 0.3, 1] }}
            >
              {rectPx && (
                <div
                  style={{
                    left: rectPx.x,
                    top: rectPx.y,
                    width: rectPx.w,
                    height: rectPx.h,
                  }}
                  className={`absolute rounded-lg border transition-opacity ${preset.borderClass} ${preset.bgClass} ${
                    isActive ? 'opacity-100' : 'opacity-70'
                  }`}
                />
              )}

              {!isActive && (
                <div
                  style={{ left: ptPx.x, top: ptPx.y }}
                  onContextMenu={(e) => {
                    e.preventDefault();
                    e.stopPropagation();
                    openMenuAt(e.clientX, e.clientY);
                  }}
                  className="pointer-events-auto absolute left-0 top-0 cursor-context-menu"
                >
                  <span
                    aria-hidden="true"
                    className={`absolute -left-1.5 -top-1.5 h-3 w-3 rounded-full border ${preset.ringClass}`}
                  />
                  <div
                    className={`ml-3 -mt-1 inline-flex items-center gap-1.5 whitespace-nowrap rounded-lg border px-2 py-0.5 text-[11px] font-medium shadow-md backdrop-blur-md ${preset.badgeClass}`}
                  >
                    <span className={`h-1.5 w-1.5 rounded-full ${preset.dotClass}`} aria-hidden="true" />
                    <span>{pin.label}</span>
                  </div>
                </div>
              )}
            </motion.div>
          );
        })}
      </AnimatePresence>

      {/* Drag-and-Drop Ghost Source Anchor & Live Tether Line back to source point */}
      <AnimatePresence>
        {dragGhost && sourcePx && (
          <motion.div
            key="drag-tether-layer"
            initial={{ opacity: 0 }}
            animate={{ opacity: 1 }}
            exit={{ opacity: 0 }}
            transition={{ duration: 0.14 }}
            className="pointer-events-none fixed inset-0"
          >
            {sourceRectPx && (
              <div
                style={{
                  left: sourceRectPx.x,
                  top: sourceRectPx.y,
                  width: sourceRectPx.w,
                  height: sourceRectPx.h,
                }}
                className="absolute rounded-lg border border-dashed border-rose-400/60 bg-rose-500/8"
              />
            )}
            <svg className="h-full w-full overflow-visible" aria-hidden="true">
              <motion.path
                d={tetherPath}
                fill="none"
                stroke="rgba(255, 59, 48, 0.24)"
                strokeWidth={5}
                strokeLinecap="round"
              />
              <motion.path
                d={tetherPath}
                fill="none"
                stroke="#FF3B30"
                strokeWidth={1.75}
                strokeLinecap="round"
                strokeDasharray="6 4"
              />
              <circle
                cx={sourcePx.x}
                cy={sourcePx.y}
                r={8}
                fill="rgba(255, 59, 48, 0.16)"
                stroke="rgba(252, 165, 165, 0.85)"
                strokeWidth={1.25}
                strokeDasharray="3 2"
              />
              <circle cx={sourcePx.x} cy={sourcePx.y} r={3.5} fill="#FF3B30" />
            </svg>
          </motion.div>
        )}
      </AnimatePresence>

      {/* 220ms crimson target-lock ring before click execution */}
      {flashPx && targetFlash && (
        <motion.div
          key={targetFlash.key}
          initial={{ scale: 0.4, opacity: 0.95 }}
          animate={{ scale: 2.2, opacity: 0 }}
          transition={{ duration: 0.24, ease: [0.16, 1, 0.3, 1] }}
          style={{
            left: flashPx.x - 18,
            top: flashPx.y - 18,
          }}
          className="absolute h-9 w-9 rounded-full border-2 border-rose-500 bg-rose-500/20"
        />
      )}

      {/* Subtle fading motion trail during rapid click-to-action sequences */}
      {TRAIL_ECHOES.map((cfg, idx) => (
        <CursorTrailEcho
          key={idx}
          targetX={targetX}
          targetY={targetY}
          leadX={springX}
          leadY={springY}
          trailPower={trailPower}
          config={cfg}
        />
      ))}

      {/* Spring-physics independent companion cursor */}
      <motion.div
        style={{ x: springX, y: springY }}
        animate={{
          scale: activityState === 'clicking' ? 0.85 : 1,
        }}
        transition={{ type: 'spring', stiffness: 420, damping: 24 }}
        onContextMenu={(e) => {
          e.preventDefault();
          e.stopPropagation();
          openMenuAt(e.clientX, e.clientY);
        }}
        className="pointer-events-auto absolute left-0 top-0 cursor-context-menu"
      >
        {/* Called / Activated State while coexisting (unpinned, not dragging) */}
        {activated && !isAutonomousAction && !activePin && !isDragging ? (
          <div className="flex h-5 items-center gap-[3px] px-0.5" aria-hidden="true">
            {[0.45, 0.85, 1, 0.65, 0.4].map((peak, idx) => (
              <motion.span
                key={idx}
                animate={{
                  scaleY: [0.35, peak, 0.35],
                  opacity: [0.6, 1, 0.6],
                }}
                transition={{
                  duration: 0.68,
                  repeat: Infinity,
                  delay: idx * 0.09,
                  ease: 'easeInOut',
                }}
                className="h-3.5 w-[2.5px] origin-center rounded-sm bg-rose-500 shadow-[0_0_8px_rgba(255,59,48,0.85)]"
              />
            ))}
          </div>
        ) : (
          <div className="relative">
            {/* Precision Color-Coded Anchor Ring when pinned to a screen element */}
            {activePin && activePreset && !isAutonomousAction && !isDragging && (
              <span
                aria-hidden="true"
                className={`absolute -left-1.5 -top-1.5 h-3.5 w-3.5 rounded-full border ${activePreset.ringClass}`}
              />
            )}

            {/* Cursor Glyph: Ghost Grabbing Hand when dragging, Crimson Arrow otherwise */}
            {isDragging ? (
              <div
                data-cursor-mode="dragging"
                className="relative -translate-x-2 -translate-y-2 flex items-center justify-center"
              >
                <span
                  aria-hidden="true"
                  className="absolute h-7 w-7 rounded-full border border-dashed border-rose-400/75 bg-rose-500/15"
                />
                <svg
                  width="22"
                  height="22"
                  viewBox="0 0 24 24"
                  fill="none"
                  className="drop-shadow-[0_0_10px_rgba(255,59,48,0.9)]"
                >
                  <path
                    d="M8.5 11.2V6.8C8.5 5.9 9.2 5.2 10 5.2C10.8 5.2 11.5 5.9 11.5 6.8V10.5M11.5 10.5V5.8C11.5 4.9 12.2 4.2 13 4.2C13.8 4.2 14.5 4.9 14.5 5.8V10.5M14.5 10.5V6.6C14.5 5.7 15.2 5 16 5C16.8 5 17.5 5.7 17.5 6.6V11.2M17.5 11.2V8.5C17.5 7.7 18.1 7.1 18.9 7.1C19.7 7.1 20.3 7.7 20.3 8.5V14.2C20.3 17.9 17.5 20.6 13.8 20.6H12.2C9.7 20.6 7.8 19.3 6.5 17.3L4.4 13.9C3.9 13.1 4.2 12.1 5 11.6C5.8 11.1 6.8 11.4 7.3 12.2L8.5 13.9V11.2Z"
                    fill="#FF3B30"
                    fillOpacity="0.82"
                    stroke="#FCA5A5"
                    strokeWidth="1.2"
                    strokeLinecap="round"
                    strokeLinejoin="round"
                  />
                </svg>
              </div>
            ) : (
              <svg
                width="24"
                height="24"
                viewBox="0 0 24 24"
                fill="none"
                className="-translate-x-1 -translate-y-0.5 drop-shadow-[0_0_9px_rgba(255,59,48,0.85)]"
              >
                <path
                  d="M4.6 2.8L17.6 14.1C18.4 14.8 17.9 16 16.8 16L11 15.8L6.4 19.8C5.6 20.5 4.4 19.9 4.4 18.8L4.6 2.8Z"
                  fill="#FF3B30"
                  stroke="#FCA5A5"
                  strokeWidth="0.9"
                  strokeLinejoin="round"
                />
              </svg>
            )}

            {/* Drag-and-Drop Ghost Badge */}
            {isDragging && (
              <div className="ml-5 -mt-1 inline-flex items-center gap-1.5 whitespace-nowrap rounded-lg border border-dashed border-rose-400/60 bg-neutral-950/88 px-2 py-0.5 text-[11px] font-medium text-rose-100 opacity-90 shadow-lg backdrop-blur-md">
                <Grab className="h-3 w-3 text-rose-400" />
                <span>{dragGhost?.elementLabel || label || 'Dragging'}</span>
              </div>
            )}

            {/* Color-Coded Anchored Pin Label */}
            {activePin && activePreset && !isAutonomousAction && !isDragging && (
              <div
                className={`ml-6 -mt-1 inline-flex items-center gap-1.5 whitespace-nowrap rounded-lg border px-2 py-0.5 text-[11px] font-medium shadow-lg backdrop-blur-md ${activePreset.badgeClass}`}
              >
                <Pin className={`h-3 w-3 ${activePreset.iconClass}`} />
                <span>{activePin.label}</span>
                {activated && (
                  <span className="ml-0.5 flex h-3 items-center gap-[2px]" aria-hidden="true">
                    {[0.45, 0.95, 0.55].map((peak, idx) => (
                      <motion.span
                        key={idx}
                        animate={{ scaleY: [0.35, peak, 0.35] }}
                        transition={{ duration: 0.65, repeat: Infinity, delay: idx * 0.12 }}
                        className={`h-2.5 w-[2px] rounded-sm ${activePreset.dotClass}`}
                      />
                    ))}
                  </span>
                )}
              </div>
            )}

            {/* Floating Contextual UIA Action Icon directly next to cursor when hovering supported UI elements */}
            {hoveredUiaAction && !activePin && !isAutonomousAction && !isDragging && (
              <button
                type="button"
                data-uia-action-badge="true"
                onClick={(e) => {
                  e.stopPropagation();
                  onContextualUiaAction?.(hoveredUiaAction);
                }}
                title={`${hoveredUiaAction.label}: ${hoveredUiaAction.element.name} (${hoveredUiaAction.element.controlType})`}
                className="pointer-events-auto ml-5 -mt-1.5 inline-flex items-center gap-1 whitespace-nowrap rounded-md border border-white/15 bg-neutral-950/92 px-1.5 py-0.5 text-[10px] font-medium text-slate-100 shadow-md backdrop-blur-md transition-colors hover:border-white/30 hover:bg-neutral-900"
              >
                {hoveredUiaAction.kind === 'copy' && <Copy className="h-2.5 w-2.5 text-sky-400" />}
                {hoveredUiaAction.kind === 'open' && <ExternalLink className="h-2.5 w-2.5 text-emerald-400" />}
                {hoveredUiaAction.kind === 'search' && <Search className="h-2.5 w-2.5 text-blue-400" />}
                {hoveredUiaAction.kind === 'toggle' && (
                  <MousePointerClick className="h-2.5 w-2.5 text-amber-400" />
                )}
                <span>{hoveredUiaAction.label}</span>
              </button>
            )}

            {/* Autonomous Command Callout Chip */}
            {isAutonomousAction && !isDragging && (
              <div className="ml-6 -mt-1 inline-flex items-center gap-1.5 whitespace-nowrap rounded-lg border border-white/15 bg-neutral-950/92 px-2 py-0.5 text-[11px] font-medium text-slate-100 shadow-lg backdrop-blur-md">
                {activityState === 'drawing' && <PenTool className="h-3 w-3 text-rose-400" />}
                {activityState === 'writing' && <Keyboard className="h-3 w-3 text-emerald-400" />}
                {(activityState === 'clicking' || activityState === 'pointing') && (
                  <MousePointer2 className="h-3 w-3 text-rose-400" />
                )}
                <span>
                  {label ||
                    (activityState === 'drawing'
                      ? 'Drawing'
                      : activityState === 'writing'
                      ? 'Writing'
                      : activityState === 'clicking'
                      ? 'Clicking'
                      : 'Pointing')}
                </span>
              </div>
            )}
          </div>
        )}

        {/* Live Cursor-Adjacent Voice Caption Strip */}
        <AnimatePresence>
          {voiceCaption && voiceCaption.mode !== 'idle' && (
            <motion.div
              key="cursor-voice-caption"
              initial={{ opacity: 0, scale: 0.94, y: 4 }}
              animate={{ opacity: 1, scale: 1, y: 0 }}
              exit={{ opacity: 0, scale: 0.94, y: 4 }}
              transition={{ duration: 0.16, ease: [0.16, 1, 0.3, 1] }}
              onMouseDown={(e) => e.stopPropagation()}
              className={`pointer-events-auto absolute w-[min(276px,72vw)] rounded-xl border border-white/15 bg-neutral-950/94 px-2.5 py-2 text-xs text-slate-100 shadow-[0_14px_38px_rgba(0,0,0,0.58)] backdrop-blur-xl ${
                (osCursorNorm?.x ?? position.x) > 640
                  ? 'right-7'
                  : 'left-7'
              } ${
                (osCursorNorm?.y ?? position.y) > 740
                  ? 'bottom-7'
                  : 'top-4'
              }`}
            >
              <div className="flex items-center justify-between gap-2">
                <div className="flex min-w-0 items-center gap-1.5">
                  <span
                    className={`rounded px-1.5 py-0.5 font-mono text-[9px] font-semibold uppercase tracking-wider ${
                      voiceCaption.mode === 'hold_to_talk'
                        ? 'bg-rose-500/25 text-rose-200'
                        : voiceCaption.mode === 'dictating'
                        ? 'bg-emerald-500/25 text-emerald-200'
                        : voiceCaption.mode === 'speaking'
                        ? 'bg-sky-500/25 text-sky-200'
                        : voiceCaption.mode === 'thinking'
                        ? 'bg-amber-500/25 text-amber-200'
                        : 'bg-rose-500/20 text-rose-200'
                    }`}
                  >
                    {voiceCaption.mode === 'hold_to_talk'
                      ? voiceCaption.snapshotCaptured
                        ? 'Hold · Screen Grab'
                        : 'Hold to Talk'
                      : voiceCaption.mode === 'dictating'
                      ? voiceCaption.dictationTargetLabel
                        ? `Dictate -> ${voiceCaption.dictationTargetLabel}`
                        : 'Dictating'
                      : voiceCaption.mode === 'thinking'
                      ? 'Thinking'
                      : voiceCaption.mode === 'speaking'
                      ? 'Speaking'
                      : 'Listening'}
                  </span>

                  {(voiceCaption.mode === 'listening' ||
                    voiceCaption.mode === 'hold_to_talk' ||
                    voiceCaption.mode === 'dictating' ||
                    voiceCaption.mode === 'speaking') && (
                    <span className="flex h-3 items-center gap-[2px]" aria-hidden="true">
                      {[0.4, 0.9, 0.65, 0.95].map((peak, idx) => (
                        <motion.span
                          key={idx}
                          animate={{ scaleY: [0.3, peak, 0.3] }}
                          transition={{ duration: 0.6, repeat: Infinity, delay: idx * 0.1 }}
                          className={`h-2.5 w-[2px] rounded-sm ${
                            voiceCaption.mode === 'dictating'
                              ? 'bg-emerald-400'
                              : voiceCaption.mode === 'speaking'
                              ? 'bg-sky-400'
                              : 'bg-rose-400'
                          }`}
                        />
                      ))}
                    </span>
                  )}
                </div>

                <div className="flex items-center gap-0.5 shrink-0">
                  {(voiceCaption.assistantText || voiceCaption.userText) && onPinCaptionToNotepad && (
                    <button
                      type="button"
                      onClick={() => onPinCaptionToNotepad(voiceCaption)}
                      title="Pin caption to Floating Notepad"
                      className="rounded p-1 text-slate-400 hover:bg-white/10 hover:text-amber-200"
                    >
                      <StickyNote className="h-3 w-3" />
                    </button>
                  )}
                  {(voiceCaption.assistantText || voiceCaption.userText) && (
                    <button
                      type="button"
                      onClick={() => {
                        const txt = voiceCaption.assistantText || voiceCaption.userText;
                        void navigator.clipboard?.writeText(txt);
                      }}
                      title="Copy caption"
                      className="rounded p-1 text-slate-400 hover:bg-white/10 hover:text-white"
                    >
                      <Copy className="h-3 w-3" />
                    </button>
                  )}
                  {onDismissCaption && (
                    <button
                      type="button"
                      onClick={onDismissCaption}
                      title="Dismiss caption"
                      className="rounded p-1 text-slate-400 hover:bg-white/10 hover:text-white"
                    >
                      <X className="h-3 w-3" />
                    </button>
                  )}
                </div>
              </div>

              {voiceCaption.userText && (
                <p className="mt-1.5 line-clamp-2 text-[11px] italic leading-snug text-slate-300">
                  “{voiceCaption.userText}”
                </p>
              )}

              {voiceCaption.assistantText && (
                <p className="mt-1 line-clamp-3 text-[11px] leading-snug text-white">
                  {voiceCaption.assistantText}
                </p>
              )}

              {!voiceCaption.userText && !voiceCaption.assistantText && (
                <p className="mt-1 text-[11px] text-slate-400">
                  {voiceCaption.mode === 'hold_to_talk'
                    ? 'Speak your question, release key to run...'
                    : voiceCaption.mode === 'dictating'
                    ? 'Speak cleanly into the focused field...'
                    : 'Listening for your voice...'}
                </p>
              )}
            </motion.div>
          )}
        </AnimatePresence>
      </motion.div>

      {/* Right-Click Quick Action Context Menu */}
      {menuPos && (
        <div
          ref={menuRef}
          role="menu"
          aria-label="Clicky companion cursor actions"
          style={{ left: menuPos.x, top: menuPos.y }}
          onContextMenu={(e) => e.preventDefault()}
          className="pointer-events-auto fixed z-50 w-52 rounded-xl border border-white/15 bg-neutral-950/96 p-1.5 text-xs text-slate-100 shadow-2xl backdrop-blur-xl"
        >
          <button
            type="button"
            role="menuitem"
            onClick={() => {
              setMenuPos(null);
              onJumpToSearch?.();
            }}
            className="flex w-full items-center gap-2 rounded-lg px-2.5 py-1.5 text-left text-slate-100 transition-colors hover:bg-white/10 whitespace-nowrap"
          >
            <Search className="h-3.5 w-3.5 shrink-0 text-blue-400" />
            <span>Jump to Search</span>
          </button>

          <button
            type="button"
            role="menuitem"
            onClick={() => {
              setMenuPos(null);
              onStartPinPick?.();
            }}
            className="flex w-full items-center gap-2 rounded-lg px-2.5 py-1.5 text-left text-slate-100 transition-colors hover:bg-white/10 whitespace-nowrap"
          >
            <Pin className="h-3.5 w-3.5 shrink-0 text-emerald-400" />
            <span>Pin Element...</span>
          </button>

          <button
            type="button"
            role="menuitem"
            onClick={() => {
              setMenuPos(null);
              onStartDictation?.();
            }}
            className="flex w-full items-center gap-2 rounded-lg px-2.5 py-1.5 text-left text-slate-100 transition-colors hover:bg-white/10 whitespace-nowrap"
          >
            <Mic className="h-3.5 w-3.5 shrink-0 text-emerald-400" />
            <span>Dictate (Alt+D)</span>
          </button>

          <button
            type="button"
            role="menuitem"
            onClick={() => {
              setMenuPos(null);
              onToggle3DExplainer?.();
            }}
            className="flex w-full items-center gap-2 rounded-lg px-2.5 py-1.5 text-left text-slate-100 transition-colors hover:bg-white/10 whitespace-nowrap"
          >
            <Box className="h-3.5 w-3.5 shrink-0 text-sky-400" />
            <span>3D Explainer (Alt+3)</span>
          </button>

          <button
            type="button"
            role="menuitem"
            onClick={() => {
              setMenuPos(null);
              onOpenNotepad?.();
            }}
            className="flex w-full items-center gap-2 rounded-lg px-2.5 py-1.5 text-left text-slate-100 transition-colors hover:bg-white/10 whitespace-nowrap"
          >
            <StickyNote className="h-3.5 w-3.5 shrink-0 text-[#D96B62]" />
            <span>Open Notepad</span>
          </button>

          {!dragGhost ? (
            <button
              type="button"
              role="menuitem"
              onClick={() => {
                const originMenu = menuPos;
                setMenuPos(null);
                const pt = hoveredUiaAction
                  ? {
                      x: hoveredUiaAction.element.rect.x + hoveredUiaAction.element.rect.w / 2,
                      y: hoveredUiaAction.element.rect.y + hoveredUiaAction.element.rect.h / 2,
                    }
                  : pixelToNorm(originMenu.x, originMenu.y, bounds);
                onStartDrag?.({
                  point: pt,
                  label: hoveredUiaAction?.element.name || 'Grabbed Element',
                  rect: hoveredUiaAction?.element.rect,
                });
              }}
              className="flex w-full items-center gap-2 rounded-lg px-2.5 py-1.5 text-left text-slate-100 transition-colors hover:bg-white/10 whitespace-nowrap"
            >
              <Grab className="h-3.5 w-3.5 shrink-0 text-rose-400" />
              <span>Grab & Drag</span>
            </button>
          ) : (
            <button
              type="button"
              role="menuitem"
              onClick={() => {
                const originMenu = menuPos;
                setMenuPos(null);
                onReleaseDrag?.(pixelToNorm(originMenu.x, originMenu.y, bounds));
              }}
              className="flex w-full items-center gap-2 rounded-lg px-2.5 py-1.5 text-left text-rose-200 transition-colors hover:bg-rose-500/15 whitespace-nowrap"
            >
              <Grab className="h-3.5 w-3.5 shrink-0 text-rose-400" />
              <span>Release Drag</span>
            </button>
          )}

          {pinnedTargets.length > 0 && (
            <>
              <div className="my-1 h-px bg-white/10" role="separator" />
              {pinnedTargets.slice(0, 3).map((pin) => {
                const preset = PIN_COLOR_PRESETS[pin.color] ?? PIN_COLOR_PRESETS.rose;
                return (
                  <button
                    key={pin.id}
                    type="button"
                    role="menuitem"
                    onClick={() => {
                      setMenuPos(null);
                      onActivatePin?.(pin.id);
                    }}
                    className="flex w-full items-center gap-2 rounded-lg px-2.5 py-1.5 text-left text-slate-200 transition-colors hover:bg-white/10"
                  >
                    <span className={`h-2 w-2 shrink-0 rounded-full ${preset.dotClass}`} />
                    <span className="truncate">Jump: {pin.label}</span>
                  </button>
                );
              })}
            </>
          )}

          <div className="my-1 h-px bg-white/10" role="separator" />

          <button
            type="button"
            role="menuitem"
            onClick={() => {
              setMenuPos(null);
              onResetPosition?.();
            }}
            className="flex w-full items-center gap-2 rounded-lg px-2.5 py-1.5 text-left text-slate-100 transition-colors hover:bg-white/10 whitespace-nowrap"
          >
            <RotateCcw className="h-3.5 w-3.5 shrink-0 text-slate-300" />
            <span>Reset Position</span>
          </button>

          {pinnedTargets.length > 0 && (
            <button
              type="button"
              role="menuitem"
              onClick={() => {
                setMenuPos(null);
                onUnpinAll?.();
              }}
              className="flex w-full items-center gap-2 rounded-lg px-2.5 py-1.5 text-left text-slate-100 transition-colors hover:bg-white/10 whitespace-nowrap"
            >
              <PinOff className="h-3.5 w-3.5 shrink-0 text-amber-400" />
              <span>Unpin All</span>
            </button>
          )}

          <button
            type="button"
            role="menuitem"
            onClick={() => {
              setMenuPos(null);
              onHideCursor?.();
            }}
            className="flex w-full items-center gap-2 rounded-lg px-2.5 py-1.5 text-left text-rose-300 transition-colors hover:bg-rose-500/15 whitespace-nowrap"
          >
            <EyeOff className="h-3.5 w-3.5 shrink-0 text-rose-400" />
            <span>Hide Cursor</span>
          </button>
        </div>
      )}
    </div>
  );
}
