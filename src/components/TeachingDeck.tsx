import React, { useEffect, useRef, useState } from 'react';
import katex from 'katex';
import {
  Box,
  CheckCircle2,
  ChevronLeft,
  ChevronRight,
  Compass,
  Eye,
  GraduationCap,
  HelpCircle,
  Play,
  StickyNote,
  X,
} from 'lucide-react';
import type {
  ExplainerPresetId,
  PixelRect,
  TeachingLesson,
  TeachingMode,
  TeachingStep,
} from '../types';
import { inferPresetForTopic } from '../lib/explainerPresets';

interface TeachingDeckProps {
  lesson: TeachingLesson | null;
  mode: TeachingMode;
  onChangeMode: (mode: TeachingMode) => void;
  onSelectStep: (index: number) => void;
  onHighlightStep: (step: TeachingStep) => void;
  onTryStepWithClicky: (step: TeachingStep) => void;
  onToggleStepComplete: (stepId: string) => void;
  onOpenLessonInNotepad: (lesson: TeachingLesson) => void;
  onOpen3DExplainer?: (preset: ExplainerPresetId) => void;
  onClose: () => void;
  onBoundsChange?: (rect: PixelRect | null) => void;
}

function renderMathSafe(formula: string): string {
  try {
    return katex.renderToString(formula, {
      displayMode: false,
      throwOnError: false,
      strict: false,
    });
  } catch {
    return formula;
  }
}

export function TeachingDeck({
  lesson,
  mode,
  onChangeMode,
  onSelectStep,
  onHighlightStep,
  onTryStepWithClicky,
  onToggleStepComplete,
  onOpenLessonInNotepad,
  onOpen3DExplainer,
  onClose,
  onBoundsChange,
}: TeachingDeckProps) {
  const cardRef = useRef<HTMLDivElement>(null);
  const [showWhy, setShowWhy] = useState(true);
  const [position, setPosition] = useState<{ x: number; y: number }>(() => ({
    x: 24,
    y: typeof window !== 'undefined' ? Math.max(88, window.innerHeight - 340) : 360,
  }));

  const onBoundsChangeRef = useRef(onBoundsChange);
  onBoundsChangeRef.current = onBoundsChange;

  useEffect(() => {
    if (!lesson || !lesson.active) {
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
    window.addEventListener('resize', report);
    return () => {
      obs.disconnect();
      window.removeEventListener('resize', report);
      onBoundsChangeRef.current?.(null);
    };
  }, [lesson?.id, lesson?.active, position.x, position.y, showWhy]);

  if (!lesson || !lesson.active || lesson.steps.length === 0) return null;

  const safeIdx = Math.max(0, Math.min(lesson.steps.length - 1, lesson.currentStepIndex));
  const currentStep = lesson.steps[safeIdx];
  const completedCount = lesson.steps.filter((s) => s.completed).length;
  const progressPct = Math.round(((safeIdx + 1) / lesson.steps.length) * 100);

  const startDrag = (e: React.MouseEvent) => {
    if ((e.target as HTMLElement).closest('button')) return;
    e.preventDefault();
    const startX = e.clientX;
    const startY = e.clientY;
    const origX = position.x;
    const origY = position.y;

    const onMove = (mv: MouseEvent) => {
      setPosition({
        x: Math.max(12, Math.min(window.innerWidth - 380, origX + (mv.clientX - startX))),
        y: Math.max(52, Math.min(window.innerHeight - 160, origY + (mv.clientY - startY))),
      });
    };
    const onUp = () => {
      window.removeEventListener('mousemove', onMove);
      window.removeEventListener('mouseup', onUp);
    };
    window.addEventListener('mousemove', onMove);
    window.addEventListener('mouseup', onUp);
  };

  return (
    <aside
      ref={cardRef}
      style={{ left: position.x, top: position.y }}
      aria-label="Interactive Teaching Deck"
      className="fixed z-40 w-[min(430px,calc(100vw-24px))] overflow-hidden rounded-xl border border-slate-700/80 bg-slate-900/95 text-slate-100 shadow-2xl backdrop-blur-xl"
    >
      {/* Draggable Header */}
      <div
        onMouseDown={startDrag}
        className="flex cursor-grab items-center justify-between gap-3 border-b border-slate-800 bg-slate-950/75 px-4 py-2.5 active:cursor-grabbing"
      >
        <div className="min-w-0">
          <div className="flex items-center gap-2">
            <GraduationCap className="h-4 w-4 shrink-0 text-blue-400" />
            <h3 className="truncate font-display text-sm font-semibold text-white">
              {lesson.title}
            </h3>
          </div>
          <div className="mt-0.5 flex items-center gap-1.5 text-[11px] text-slate-400 tabular-nums">
            <span>Step {safeIdx + 1} of {lesson.steps.length}</span>
            <span aria-hidden="true">·</span>
            <span className="capitalize">{lesson.level}</span>
            <span aria-hidden="true">·</span>
            <span>{completedCount}/{lesson.steps.length} completed</span>
          </div>
        </div>

        <button
          type="button"
          onClick={onClose}
          aria-label="Close teaching deck"
          className="rounded-lg p-1.5 text-slate-400 transition-colors hover:bg-slate-800 hover:text-white shrink-0"
        >
          <X className="h-4 w-4" />
        </button>
      </div>

      {/* Linear Progress Strip */}
      <div className="h-1 w-full bg-slate-800">
        <div
          style={{ transform: `scaleX(${progressPct / 100})` }}
          className="h-full w-full origin-left bg-blue-500 transition-transform duration-200 ease-out"
        />
      </div>

      {/* Mode Selector + Step Dots */}
      <div className="flex items-center justify-between gap-3 border-b border-slate-800/80 px-4 py-2">
        <div className="flex items-center gap-1 rounded-lg bg-slate-950 p-0.5 text-[11px]">
          <button
            type="button"
            onClick={() => onChangeMode('tutor')}
            className={`inline-flex items-center gap-1 rounded-md px-2.5 py-1 font-medium transition-colors whitespace-nowrap shrink-0 ${
              mode === 'tutor'
                ? 'bg-slate-800 text-white'
                : 'text-slate-400 hover:text-slate-200'
            }`}
          >
            <Eye className="h-3 w-3 text-emerald-400" />
            <span>Tutor: Show Only</span>
          </button>
          <button
            type="button"
            onClick={() => onChangeMode('copilot')}
            className={`inline-flex items-center gap-1 rounded-md px-2.5 py-1 font-medium transition-colors whitespace-nowrap shrink-0 ${
              mode === 'copilot'
                ? 'bg-slate-800 text-white'
                : 'text-slate-400 hover:text-slate-200'
            }`}
          >
            <Play className="h-3 w-3 text-blue-400" />
            <span>Co-Pilot: Assist</span>
          </button>
        </div>

        <div className="flex items-center gap-1" role="tablist" aria-label="Lesson steps">
          {lesson.steps.map((s, idx) => {
            const isCurrent = idx === safeIdx;
            return (
              <button
                key={s.id}
                type="button"
                role="tab"
                aria-selected={isCurrent}
                onClick={() => onSelectStep(idx)}
                title={s.title}
                className={`h-2 rounded-full transition-all ${
                  isCurrent
                    ? 'w-5 bg-blue-400'
                    : s.completed
                    ? 'w-2 bg-emerald-400'
                    : 'w-2 bg-slate-700 hover:bg-slate-500'
                }`}
              />
            );
          })}
        </div>
      </div>

      {/* Current Step Body */}
      <div className="space-y-3 p-4">
        <div className="flex items-start justify-between gap-2">
          <h4 className="font-display text-sm font-semibold text-white">
            {currentStep.title}
          </h4>
          {currentStep.completed && (
            <span className="inline-flex items-center gap-1 text-[11px] font-medium text-emerald-400 whitespace-nowrap shrink-0">
              <CheckCircle2 className="h-3.5 w-3.5" />
              <span>Done</span>
            </span>
          )}
        </div>

        <p className="text-[13px] leading-relaxed text-slate-200">
          {currentStep.instruction}
        </p>

        {currentStep.formula && (
          <div
            className="overflow-x-auto rounded-lg border border-slate-800 bg-slate-950/75 px-3 py-2 text-center text-slate-100"
            dangerouslySetInnerHTML={{ __html: renderMathSafe(currentStep.formula) }}
          />
        )}

        {showWhy && (
          <div className="space-y-1.5 rounded-lg border border-slate-800 bg-slate-950/60 px-3 py-2.5 text-xs text-slate-300">
            <p className="leading-relaxed">{currentStep.whyItMatters}</p>
            {currentStep.shortcutHint && (
              <div className="font-mono text-[11px] text-slate-400">
                Tip: {currentStep.shortcutHint}
              </div>
            )}
          </div>
        )}

        {/* Action Strip */}
        <div className="flex flex-wrap items-center justify-between gap-2 pt-1">
          <div className="flex items-center gap-1.5">
            <button
              type="button"
              onClick={() => onHighlightStep(currentStep)}
              className="inline-flex items-center gap-1.5 rounded-lg border border-slate-700 bg-slate-800 px-2.5 py-1.5 text-xs font-medium text-slate-100 transition-colors hover:bg-slate-700 whitespace-nowrap shrink-0"
            >
              <Compass className="h-3.5 w-3.5 text-rose-400" />
              <span>Highlight</span>
            </button>

            <button
              type="button"
              onClick={() => onTryStepWithClicky(currentStep)}
              className="inline-flex items-center gap-1.5 rounded-lg border border-blue-500/40 bg-blue-600/20 px-2.5 py-1.5 text-xs font-medium text-blue-200 transition-colors hover:bg-blue-600/30 whitespace-nowrap shrink-0"
            >
              <Play className="h-3 w-3" />
              <span>{mode === 'tutor' ? 'Show Demo' : 'Try with Clicky'}</span>
            </button>

            <button
              type="button"
              onClick={() => setShowWhy((v) => !v)}
              title="Toggle explanation and shortcut hint"
              className="inline-flex items-center gap-1 rounded-lg border border-slate-800 bg-slate-950 px-2 py-1.5 text-xs text-slate-300 transition-colors hover:bg-slate-800 hover:text-white whitespace-nowrap shrink-0"
            >
              <HelpCircle className="h-3.5 w-3.5" />
              <span>Why</span>
            </button>
          </div>

          <div className="flex items-center gap-1.5">
            {onOpen3DExplainer && (
              <button
                type="button"
                onClick={() =>
                  onOpen3DExplainer(lesson.explainerPreset ?? inferPresetForTopic(lesson.topic))
                }
                title="Open interactive 3D visual explainer for this lesson"
                className="inline-flex items-center gap-1 rounded-lg border border-sky-500/35 bg-sky-500/15 px-2.5 py-1.5 text-xs font-medium text-sky-200 transition-colors hover:bg-sky-500/25 whitespace-nowrap shrink-0"
              >
                <Box className="h-3.5 w-3.5 text-sky-400" />
                <span>3D View</span>
              </button>
            )}

            <button
              type="button"
              onClick={() => onOpenLessonInNotepad(lesson)}
              title="Open full lesson & linked regions in Notepad"
              className="inline-flex items-center gap-1 rounded-lg border border-slate-800 bg-slate-950 px-2.5 py-1.5 text-xs font-medium text-slate-200 transition-colors hover:bg-slate-800 hover:text-white whitespace-nowrap shrink-0"
            >
              <StickyNote className="h-3.5 w-3.5 text-amber-300" />
              <span>Notepad</span>
            </button>
          </div>
        </div>

        {/* Navigation Row */}
        <div className="flex items-center justify-between gap-2 border-t border-slate-800 pt-2.5">
          <button
            type="button"
            disabled={safeIdx === 0}
            onClick={() => onSelectStep(safeIdx - 1)}
            className="inline-flex items-center gap-1 rounded-lg border border-slate-800 bg-slate-950 px-2.5 py-1.5 text-xs font-medium text-slate-300 transition-colors hover:bg-slate-800 hover:text-white disabled:opacity-35 whitespace-nowrap shrink-0"
          >
            <ChevronLeft className="h-3.5 w-3.5" />
            <span>Previous</span>
          </button>

          <button
            type="button"
            onClick={() => onToggleStepComplete(currentStep.id)}
            className={`inline-flex items-center gap-1.5 rounded-lg px-3 py-1.5 text-xs font-medium transition-colors whitespace-nowrap shrink-0 ${
              currentStep.completed
                ? 'border border-emerald-500/40 bg-emerald-500/15 text-emerald-300 hover:bg-emerald-500/25'
                : 'bg-blue-600 text-white hover:bg-blue-500'
            }`}
          >
            <CheckCircle2 className="h-3.5 w-3.5" />
            <span>{currentStep.completed ? 'Completed' : 'Mark Step Done'}</span>
          </button>

          <button
            type="button"
            disabled={safeIdx >= lesson.steps.length - 1}
            onClick={() => onSelectStep(safeIdx + 1)}
            className="inline-flex items-center gap-1 rounded-lg border border-slate-800 bg-slate-950 px-2.5 py-1.5 text-xs font-medium text-slate-300 transition-colors hover:bg-slate-800 hover:text-white disabled:opacity-35 whitespace-nowrap shrink-0"
          >
            <span>Next</span>
            <ChevronRight className="h-3.5 w-3.5" />
          </button>
        </div>
      </div>
    </aside>
  );
}
