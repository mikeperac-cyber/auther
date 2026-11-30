import type { NormalizedPoint } from '../types';

/** Cheap foreground fingerprint (no pixels) used to decide when a step might be done. */
export interface ForegroundSignature {
  windowTitle: string;
  focusedName: string;
}
export interface GuideStep {
  instruction: string;
  target?: NormalizedPoint;
  targetLabel?: string;
}
export type GuideStatus = 'showing' | 'checking' | 'done' | 'abandoned';
export interface GuideState {
  status: GuideStatus;
  goal: string;
  stepIndex: number;
  step: GuideStep;
  baseline: ForegroundSignature | null;
  lastCheckAt: number;
  lastChangeAt: number;
  checksThisStep: number;
  nudged: boolean;
}
export type GuideEvent =
  | { type: 'signature'; sig: ForegroundSignature; now: number }
  | { type: 'user_done'; now: number }
  | { type: 'verdict'; status: 'done' | 'not_yet' | 'goal_complete' | 'stuck'; nextStep?: GuideStep; sig: ForegroundSignature | null; now: number }
  | { type: 'tick'; now: number }
  | { type: 'abandon' };
export type GuideEffect = 'check' | 'nudge' | 'show_step' | 'finished' | null;

const DEBOUNCE_MS = 1200;
const IDLE_NUDGE_MS = 60000;
const MAX_STEPS = 25;
const MAX_CHECKS_PER_STEP = 3;

export function startGuide(goal: string, first: GuideStep, sig: ForegroundSignature | null, now: number): GuideState {
  return { status: 'showing', goal, stepIndex: 0, step: first, baseline: sig, lastCheckAt: now, lastChangeAt: now, checksThisStep: 0, nudged: false };
}

const sameSig = (a: ForegroundSignature | null, b: ForegroundSignature) =>
  !!a && a.windowTitle === b.windowTitle && a.focusedName === b.focusedName;

export function reduceGuide(s: GuideState, e: GuideEvent): { state: GuideState; effect: GuideEffect } {
  const none = (state = s) => ({ state, effect: null as GuideEffect });
  if (e.type === 'abandon') return none({ ...s, status: 'abandoned' });
  if (s.status === 'done' || s.status === 'abandoned') return none();

  switch (e.type) {
    case 'signature': {
      if (s.status !== 'showing' || sameSig(s.baseline, e.sig)) return none();
      const changed = { ...s, lastChangeAt: e.now, nudged: false };
      // After MAX checks on one step, stop spending model calls until the user says done.
      if (e.now - s.lastCheckAt < DEBOUNCE_MS || s.checksThisStep >= MAX_CHECKS_PER_STEP) return none(changed);
      return { state: { ...changed, status: 'checking', lastCheckAt: e.now }, effect: 'check' };
    }
    case 'user_done':
      if (s.status !== 'showing') return none();
      return { state: { ...s, status: 'checking', lastCheckAt: e.now }, effect: 'check' };
    case 'tick':
      if (s.status !== 'showing' || s.nudged || e.now - s.lastChangeAt < IDLE_NUDGE_MS) return none();
      return { state: { ...s, nudged: true }, effect: 'nudge' };
    case 'verdict': {
      const base = { ...s, status: 'showing' as const, baseline: e.sig ?? s.baseline, lastCheckAt: e.now, lastChangeAt: e.now };
      if (e.status === 'goal_complete' || (e.status === 'done' && (!e.nextStep || s.stepIndex + 1 >= MAX_STEPS))) {
        return { state: { ...base, status: 'done' }, effect: 'finished' };
      }
      if (e.status === 'done') {
        return { state: { ...base, stepIndex: s.stepIndex + 1, step: e.nextStep!, checksThisStep: 0, nudged: false }, effect: 'show_step' };
      }
      const checks = s.checksThisStep + 1;
      const nudge = e.status === 'stuck' || checks >= MAX_CHECKS_PER_STEP;
      return { state: { ...base, checksThisStep: checks }, effect: nudge ? 'nudge' : null };
    }
  }
}

export function isGuideAdvanceUtterance(text: string): boolean {
  return /^\s*(ok(ay)?[\s,]*)?(done|next|i did it|did it|finished|what now|what'?s next|got it)\W*$/i.test(text.trim());
}
