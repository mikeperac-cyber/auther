import React, { useCallback, useEffect, useRef, useState } from 'react';
import katex from 'katex';
import {
  Box,
  CheckCircle2,
  Compass,
  GripHorizontal,
  ImagePlus,
  MonitorUp,
  Move,
  Play,
  RotateCcw,
  Search,
  StickyNote,
  X,
} from 'lucide-react';
import {
  getContainedMediaBounds,
  pixelRectToNorm,
  type ViewportBounds,
} from '../lib/coordinates';
import type { TeachingLevel, UiaElementSummary } from '../types';

export type SandboxInteractionEvent =
  | { kind: 'search_input'; value: string }
  | { kind: 'run_button'; count: number }
  | { kind: 'drag_completed' }
  | { kind: 'formula_to_notepad' };

interface LiveDeviceScreenStageProps {
  isTauri: boolean;
  liveStream: MediaStream | null;
  snapshotDataUrl: string | null;
  activeLessonId?: string | null;
  sandboxRunCount?: number;
  sandboxDropped?: boolean;
  onSandboxDropChange?: (dropped: boolean) => void;
  onSandboxInteraction?: (event: SandboxInteractionEvent) => void;
  onStartDemoLesson?: (lessonId?: string) => void;
  onTeachCustomTopic?: (topic: string, level: TeachingLevel) => void;
  onShareRealScreen?: () => void;
  onOpenNotepad?: () => void;
  onToggle3DExplainer?: () => void;
  onStageUiaChange?: (elements: UiaElementSummary[]) => void;
  onUploadScreenImage: (file: File) => void;
  onVideoElementReady: (el: HTMLVideoElement | null) => void;
  onStageBoundsChange: (bounds: ViewportBounds) => void;
  onContextMenu?: (e: React.MouseEvent) => void;
}

function renderFormulaHtml(): string {
  try {
    return katex.renderToString(
      'x_{norm} = \\frac{x_{px} - origin_x}{width_{px}} \\times 1000',
      { displayMode: false, throwOnError: false, strict: false }
    );
  } catch {
    return 'x_norm = ((x_px - origin_x) / width_px) * 1000';
  }
}

export function LiveDeviceScreenStage({
  isTauri,
  liveStream,
  snapshotDataUrl,
  activeLessonId,
  sandboxRunCount = 0,
  sandboxDropped = false,
  onSandboxDropChange,
  onSandboxInteraction,
  onStartDemoLesson,
  onShareRealScreen,
  onOpenNotepad,
  onToggle3DExplainer,
  onStageUiaChange,
  onUploadScreenImage,
  onVideoElementReady,
  onStageBoundsChange,
  onContextMenu,
}: LiveDeviceScreenStageProps) {
  const stageRef = useRef<HTMLDivElement>(null);
  const videoRef = useRef<HTMLVideoElement | null>(null);
  const uploadInputRef = useRef<HTMLInputElement>(null);
  const practiceCardRef = useRef<HTMLDivElement>(null);

  const searchInputRef = useRef<HTMLInputElement>(null);
  const runBtnRef = useRef<HTMLButtonElement>(null);
  const dragCardRef = useRef<HTMLDivElement>(null);
  const dropZoneRef = useRef<HTMLDivElement>(null);
  const formulaCardRef = useRef<HTMLDivElement>(null);

  const [mediaSize, setMediaSize] = useState<{ w: number; h: number } | null>(null);
  const [searchValue, setSearchValue] = useState('');
  const [localRunCount, setLocalRunCount] = useState(sandboxRunCount);
  const [dragOverZone, setDragOverZone] = useState(false);
  const [hintDismissed, setHintDismissed] = useState(false);
  const [practiceClosedForLesson, setPracticeClosedForLesson] = useState<string | null>(null);
  const [practicePos, setPracticePos] = useState<{ x: number; y: number }>(() => ({
    x: typeof window !== 'undefined' ? Math.max(24, window.innerWidth - 368) : 520,
    y: 72,
  }));

  const onStageUiaChangeRef = useRef(onStageUiaChange);
  onStageUiaChangeRef.current = onStageUiaChange;
  const onStageBoundsChangeRef = useRef(onStageBoundsChange);
  onStageBoundsChangeRef.current = onStageBoundsChange;
  const onVideoElementReadyRef = useRef(onVideoElementReady);
  onVideoElementReadyRef.current = onVideoElementReady;

  const lastBoundsKeyRef = useRef('');
  const lastUiaKeyRef = useRef('');

  useEffect(() => {
    setLocalRunCount(sandboxRunCount);
  }, [sandboxRunCount]);

  useEffect(() => {
    if (!activeLessonId) {
      setPracticeClosedForLesson(null);
    }
  }, [activeLessonId]);

  const showFloatingPractice =
    !isTauri &&
    !liveStream &&
    !snapshotDataUrl &&
    Boolean(activeLessonId) &&
    activeLessonId !== 'lesson_ui_coaching' &&
    practiceClosedForLesson !== activeLessonId;

  const measureSandboxUia = useCallback(
    (container: ViewportBounds) => {
      const cb = onStageUiaChangeRef.current;
      if (!cb) return;
      if (!showFloatingPractice) {
        if (lastUiaKeyRef.current !== '[]') {
          lastUiaKeyRef.current = '[]';
          cb([]);
        }
        return;
      }

      const defs: Array<{
        id: string;
        name: string;
        controlType: string;
        ref: React.RefObject<HTMLElement | null>;
      }> = [
        { id: 'demo-search', name: 'Practice Search Bar', controlType: 'Edit', ref: searchInputRef },
        { id: 'demo-run-btn', name: 'Run Practice Step', controlType: 'Button', ref: runBtnRef },
        { id: 'demo-drag-card', name: 'Sample Lesson Card', controlType: 'Card', ref: dragCardRef },
        { id: 'demo-drop-zone', name: 'Completed Drop Zone', controlType: 'Pane', ref: dropZoneRef },
        { id: 'demo-formula-card', name: 'Coordinate Formula Card', controlType: 'Document', ref: formulaCardRef },
      ];

      const collected: UiaElementSummary[] = [];
      for (const item of defs) {
        const el = item.ref.current;
        if (!el) continue;
        const r = el.getBoundingClientRect();
        if (r.width <= 0 || r.height <= 0) continue;
        collected.push({
          id: item.id,
          name: item.name,
          controlType: item.controlType,
          rect: pixelRectToNorm(
            { x: r.left, y: r.top, w: r.width, h: r.height },
            container
          ),
        });
      }
      const key = JSON.stringify(collected);
      if (key !== lastUiaKeyRef.current) {
        lastUiaKeyRef.current = key;
        cb(collected);
      }
    },
    [showFloatingPractice]
  );

  const recalcBounds = useCallback(() => {
    const el = stageRef.current;
    if (!el) return;
    const rect = el.getBoundingClientRect();
    const container: ViewportBounds = {
      originX: rect.left,
      originY: rect.top,
      widthPx: rect.width,
      heightPx: rect.height,
    };
    const resolvedBounds =
      mediaSize && mediaSize.w > 0 && mediaSize.h > 0
        ? getContainedMediaBounds(container, mediaSize.w, mediaSize.h)
        : container;

    const boundsKey = `${resolvedBounds.originX}|${resolvedBounds.originY}|${resolvedBounds.widthPx}|${resolvedBounds.heightPx}`;
    if (boundsKey !== lastBoundsKeyRef.current) {
      lastBoundsKeyRef.current = boundsKey;
      onStageBoundsChangeRef.current(resolvedBounds);
    }
    measureSandboxUia(container);
  }, [mediaSize, measureSandboxUia]);

  useEffect(() => {
    if (isTauri) return;
    recalcBounds();
    const el = stageRef.current;
    if (!el) return;
    const obs = new ResizeObserver(recalcBounds);
    obs.observe(el);
    if (practiceCardRef.current) obs.observe(practiceCardRef.current);
    window.addEventListener('resize', recalcBounds);
    return () => {
      obs.disconnect();
      window.removeEventListener('resize', recalcBounds);
    };
  }, [isTauri, recalcBounds, sandboxDropped, showFloatingPractice, practicePos.x, practicePos.y]);

  useEffect(() => {
    const video = videoRef.current;
    onVideoElementReadyRef.current(video);
    if (!video) return;
    if (liveStream) {
      video.srcObject = liveStream;
      void video.play().catch(() => {});
    } else {
      video.srcObject = null;
      if (!snapshotDataUrl) setMediaSize(null);
    }
  }, [liveStream, snapshotDataUrl]);

  // Native Tauri Desktop Mode: completely unobstructed transparent desktop layer
  if (isTauri) {
    return null;
  }

  const handleFileDrop = (e: React.DragEvent) => {
    e.preventDefault();
    const file = Array.from(e.dataTransfer.files).find((f) => f.type.startsWith('image/'));
    if (file) onUploadScreenImage(file);
  };

  const startPracticeDrag = (e: React.MouseEvent) => {
    if ((e.target as HTMLElement).closest('button, input')) return;
    e.preventDefault();
    const startX = e.clientX;
    const startY = e.clientY;
    const origX = practicePos.x;
    const origY = practicePos.y;

    const onMove = (mv: MouseEvent) => {
      setPracticePos({
        x: Math.max(12, Math.min(window.innerWidth - 352, origX + (mv.clientX - startX))),
        y: Math.max(52, Math.min(window.innerHeight - 200, origY + (mv.clientY - startY))),
      });
    };
    const onUp = () => {
      window.removeEventListener('mousemove', onMove);
      window.removeEventListener('mouseup', onUp);
    };
    window.addEventListener('mousemove', onMove);
    window.addEventListener('mouseup', onUp);
  };

  const showFloatingHintBar =
    !liveStream && !snapshotDataUrl && !activeLessonId && !hintDismissed;

  return (
    <main
      ref={stageRef}
      onDragOver={(e) => e.preventDefault()}
      onDrop={handleFileDrop}
      onContextMenu={onContextMenu}
      className="relative flex flex-1 items-center justify-center overflow-hidden bg-slate-950 select-none"
    >
      {liveStream && (
        <video
          ref={videoRef}
          autoPlay
          playsInline
          muted
          onLoadedMetadata={(e) => {
            const v = e.currentTarget;
            if (v.videoWidth && v.videoHeight) {
              setMediaSize({ w: v.videoWidth, h: v.videoHeight });
            }
          }}
          className="h-full w-full object-contain"
        />
      )}

      {!liveStream && snapshotDataUrl && (
        <img
          src={snapshotDataUrl}
          alt="Shared device screen"
          referrerPolicy="no-referrer"
          onLoad={(e) => {
            const img = e.currentTarget;
            if (img.naturalWidth && img.naturalHeight) {
              setMediaSize({ w: img.naturalWidth, h: img.naturalHeight });
            }
          }}
          className="h-full w-full object-contain"
        />
      )}

      <input
        ref={uploadInputRef}
        type="file"
        accept="image/*"
        className="hidden"
        onChange={(e) => {
          const file = e.target.files?.[0];
          if (file) onUploadScreenImage(file);
          e.target.value = '';
        }}
      />

      {/* Compact, non-intrusive floating first-run launcher bar (never a full window) */}
      {showFloatingHintBar && (
        <div className="fixed bottom-5 left-1/2 z-20 flex -translate-x-1/2 flex-wrap items-center justify-center gap-1.5 glass-panel rounded-2xl px-2.5 py-2 text-xs text-slate-200">
          <button
            type="button"
            onClick={() => onStartDemoLesson?.('lesson_screen_basics')}
            className="inline-flex items-center gap-1.5 btn-primary rounded-lg px-3 py-1 text-[11px] font-semibold text-white whitespace-nowrap shrink-0"
          >
            <Compass className="h-3 w-3" />
            <span>Try Guided Demo</span>
          </button>

          {onShareRealScreen && (
            <button
              type="button"
              onClick={onShareRealScreen}
              className="inline-flex items-center gap-1.5 rounded-lg border border-white/10 bg-white/5 px-2.5 py-1 text-[11px] font-medium text-slate-100 transition-colors hover:bg-white/10 whitespace-nowrap shrink-0"
            >
              <MonitorUp className="h-3 w-3 text-slate-400" />
              <span>Share Screen</span>
            </button>
          )}

          <button
            type="button"
            onClick={() => uploadInputRef.current?.click()}
            className="inline-flex items-center gap-1.5 rounded-lg border border-white/10 bg-white/5 px-2.5 py-1 text-[11px] font-medium text-slate-200 transition-colors hover:bg-white/10 whitespace-nowrap shrink-0"
          >
            <ImagePlus className="h-3 w-3 text-slate-400" />
            <span>Screenshot / Ctrl+V</span>
          </button>

          {onOpenNotepad && (
            <button
              type="button"
              onClick={onOpenNotepad}
              className="inline-flex items-center gap-1.5 rounded-lg border border-white/10 bg-white/5 px-2.5 py-1 text-[11px] font-medium text-slate-200 transition-colors hover:bg-white/10 whitespace-nowrap shrink-0"
            >
              <StickyNote className="h-3 w-3 text-slate-400" />
              <span>Notepad</span>
            </button>
          )}

          {onToggle3DExplainer && (
            <button
              type="button"
              onClick={onToggle3DExplainer}
              className="inline-flex items-center gap-1.5 rounded-lg border border-white/10 bg-white/5 px-2.5 py-1 text-[11px] font-medium text-slate-200 transition-colors hover:bg-white/10 whitespace-nowrap shrink-0"
            >
              <Box className="h-3 w-3 text-slate-400" />
              <span>3D View</span>
            </button>
          )}

          <span className="hidden sm:inline font-mono text-[10px] text-slate-400 px-1 whitespace-nowrap">
            Hold Alt+Space · Alt+D Dictate
          </span>

          <button
            type="button"
            onClick={() => setHintDismissed(true)}
            title="Dismiss hint"
            aria-label="Dismiss hint"
            className="flex h-6 w-6 items-center justify-center rounded-lg text-slate-400 transition-colors hover:bg-white/10 hover:text-white"
          >
            <X className="h-3 w-3" />
          </button>
        </div>
      )}

      {/* Compact draggable floating practice target card (only shown when running a built-in demo without a shared screen) */}
      {showFloatingPractice && (
        <div
          ref={practiceCardRef}
          style={{ left: practicePos.x, top: practicePos.y }}
          className="fixed z-20 flex w-[336px] flex-col gap-3 rounded-xl border border-white/15 bg-neutral-950/92 p-3.5 text-slate-100 shadow-[0_18px_48px_rgba(0,0,0,0.72)] backdrop-blur-xl select-text"
        >
          <div
            onMouseDown={startPracticeDrag}
            className="flex cursor-grab items-center justify-between gap-2 border-b border-white/10 pb-2 active:cursor-grabbing"
          >
            <div className="flex items-center gap-1.5 text-[11px] font-medium text-slate-300">
              <GripHorizontal className="h-3.5 w-3.5 text-slate-500" />
              <span>Practice Targets</span>
            </div>
            <div className="flex items-center gap-2">
              <span className="font-mono text-[10px] text-slate-400 tabular-nums">
                Runs: {localRunCount}
              </span>
              <button
                type="button"
                onClick={() => setPracticeClosedForLesson(activeLessonId ?? 'closed')}
                title="Hide practice card"
                className="flex h-5 w-5 items-center justify-center rounded text-slate-400 hover:bg-white/10 hover:text-white"
              >
                <X className="h-3 w-3" />
              </button>
            </div>
          </div>

          {/* Search & Run Button */}
          <div className="flex items-center gap-1.5">
            <div className="relative flex-1">
              <Search className="pointer-events-none absolute top-1/2 left-2.5 h-3 w-3 -translate-y-1/2 text-slate-400" />
              <input
                ref={searchInputRef}
                type="text"
                value={searchValue}
                onChange={(e) => {
                  const val = e.target.value;
                  setSearchValue(val);
                  onSandboxInteraction?.({ kind: 'search_input', value: val });
                }}
                placeholder="Practice search..."
                className="w-full rounded-lg border border-white/12 bg-black/50 py-1.5 pr-2 pl-7 text-[11px] text-white placeholder-slate-500 focus:border-blue-500 focus:outline-none"
              />
            </div>
            <button
              ref={runBtnRef}
              type="button"
              onClick={() => {
                const next = localRunCount + 1;
                setLocalRunCount(next);
                onSandboxInteraction?.({ kind: 'run_button', count: next });
              }}
              className="inline-flex items-center gap-1 rounded-lg bg-blue-600 px-2.5 py-1.5 text-[11px] font-medium text-white hover:bg-blue-500 whitespace-nowrap shrink-0"
            >
              <Play className="h-3 w-3" />
              <span>Run</span>
            </button>
          </div>

          {/* Compact Drag Card & Drop Zone */}
          <div className="grid grid-cols-2 gap-2">
            <div
              ref={dragCardRef}
              draggable={!sandboxDropped}
              onDragStart={(e) => {
                e.dataTransfer.setData('text/plain', 'sample-lesson-card');
                e.dataTransfer.effectAllowed = 'move';
              }}
              className={`rounded-lg border p-2.5 transition-colors ${
                sandboxDropped
                  ? 'border-white/8 bg-white/3 opacity-55'
                  : 'cursor-grab border-white/15 bg-white/5 hover:border-rose-500/50 active:cursor-grabbing'
              }`}
            >
              <div className="flex items-center justify-between gap-1 text-[11px] font-semibold text-white">
                <span>Sample Card</span>
                <Move className="h-3 w-3 text-rose-400 shrink-0" />
              </div>
              <p className="mt-1 text-[10px] text-slate-400">
                {sandboxDropped ? 'Moved to zone' : 'Drag to right box'}
              </p>
            </div>

            <div
              ref={dropZoneRef}
              onDragOver={(e) => {
                e.preventDefault();
                setDragOverZone(true);
              }}
              onDragLeave={() => setDragOverZone(false)}
              onDrop={(e) => {
                e.preventDefault();
                setDragOverZone(false);
                if (e.dataTransfer.getData('text/plain') === 'sample-lesson-card') {
                  onSandboxDropChange?.(true);
                  onSandboxInteraction?.({ kind: 'drag_completed' });
                }
              }}
              className={`rounded-lg border border-dashed p-2.5 transition-colors ${
                sandboxDropped
                  ? 'border-emerald-500/60 bg-emerald-500/10'
                  : dragOverZone
                  ? 'border-blue-400 bg-blue-500/10'
                  : 'border-white/15 bg-black/30'
              }`}
            >
              <div className="flex items-center gap-1 text-[11px] font-semibold text-white">
                {sandboxDropped && <CheckCircle2 className="h-3 w-3 text-emerald-400 shrink-0" />}
                <span>{sandboxDropped ? 'Done' : 'Drop Zone'}</span>
              </div>
              {sandboxDropped ? (
                <button
                  type="button"
                  onClick={() => onSandboxDropChange?.(false)}
                  className="mt-1 inline-flex items-center gap-1 text-[10px] text-slate-300 hover:text-white"
                >
                  <RotateCcw className="h-2.5 w-2.5" />
                  <span>Reset</span>
                </button>
              ) : (
                <p className="mt-1 text-[10px] text-slate-500">Drop card here</p>
              )}
            </div>
          </div>

          {/* Compact Formula Card */}
          <div
            ref={formulaCardRef}
            className="flex items-center justify-between gap-2 rounded-lg border border-white/10 bg-black/40 px-2.5 py-2"
          >
            <div
              className="overflow-x-auto text-[11px] text-white"
              dangerouslySetInnerHTML={{ __html: renderFormulaHtml() }}
            />
            <button
              type="button"
              onClick={() => onSandboxInteraction?.({ kind: 'formula_to_notepad' })}
              title="Send formula to Notepad"
              className="inline-flex items-center gap-1 rounded-md border border-white/10 bg-white/5 px-2 py-1 text-[10px] font-medium text-slate-200 hover:bg-white/10 whitespace-nowrap shrink-0"
            >
              <StickyNote className="h-3 w-3 text-slate-400" />
              <span>Note</span>
            </button>
          </div>
        </div>
      )}
    </main>
  );
}
