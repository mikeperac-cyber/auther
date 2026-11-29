import { describe, expect, it } from 'vitest';
import { isGuideAdvanceUtterance, reduceGuide, startGuide, type GuideState } from '../guidedTask';

const sigA = { windowTitle: 'Untitled - Notepad', focusedName: 'Text editor' };
const sigB = { ...sigA, windowTitle: 'Font' };
const step = { instruction: 'Open the Format menu' };
const next = { instruction: 'Click Font...' };
const s0 = () => startGuide('change the font', step, sigA, 0);
const checking = (): GuideState => reduceGuide(s0(), { type: 'user_done', now: 10 }).state;

describe('reduceGuide', () => {
  it('starts showing step 0 with a baseline', () => {
    expect(s0()).toMatchObject({ status: 'showing', stepIndex: 0, baseline: sigA });
  });

  it('checks on a foreground change, debounced by 1200 ms', () => {
    expect(reduceGuide(s0(), { type: 'signature', sig: sigA, now: 5000 }).effect).toBeNull();
    expect(reduceGuide(s0(), { type: 'signature', sig: sigB, now: 1199 }).effect).toBeNull();
    const r = reduceGuide(s0(), { type: 'signature', sig: sigB, now: 1200 });
    expect(r).toMatchObject({ effect: 'check', state: { status: 'checking' } });
  });

  it('keeps one check in flight', () => {
    expect(reduceGuide(checking(), { type: 'signature', sig: sigB, now: 9000 }).effect).toBeNull();
    expect(reduceGuide(checking(), { type: 'user_done', now: 9000 }).effect).toBeNull();
  });

  it('checks immediately when the user says done', () => {
    expect(reduceGuide(s0(), { type: 'user_done', now: 1 }).effect).toBe('check');
  });

  it('advances on done with a next step', () => {
    const r = reduceGuide(checking(), { type: 'verdict', status: 'done', nextStep: next, sig: sigB, now: 20 });
    expect(r.effect).toBe('show_step');
    expect(r.state).toMatchObject({ status: 'showing', stepIndex: 1, step: next, baseline: sigB, checksThisStep: 0 });
  });

  it('finishes on goal_complete or done without a next step', () => {
    for (const status of ['goal_complete', 'done'] as const) {
      const r = reduceGuide(checking(), { type: 'verdict', status, sig: sigB, now: 20 });
      expect(r).toMatchObject({ effect: 'finished', state: { status: 'done' } });
    }
  });

  it('nudges after three not_yet verdicts and on stuck', () => {
    let s = checking();
    const effects = [];
    for (let i = 0; i < 3; i++) {
      const r = reduceGuide(s, { type: 'verdict', status: 'not_yet', sig: sigB, now: 20 });
      effects.push(r.effect);
      s = { ...r.state, status: 'checking' };
    }
    expect(effects).toEqual([null, null, 'nudge']);
    expect(reduceGuide(checking(), { type: 'verdict', status: 'stuck', sig: sigB, now: 20 }).effect).toBe('nudge');
  });

  it('nudges once after 60 s of no change; a change re-arms it', () => {
    const r1 = reduceGuide(s0(), { type: 'tick', now: 60000 });
    expect(r1.effect).toBe('nudge');
    expect(reduceGuide(r1.state, { type: 'tick', now: 130000 }).effect).toBeNull();
    const changed = reduceGuide(r1.state, { type: 'signature', sig: sigB, now: 60500 }).state;
    expect(changed.nudged).toBe(false);
  });

  it('stops at 25 steps', () => {
    const s = { ...checking(), stepIndex: 24 };
    expect(reduceGuide(s, { type: 'verdict', status: 'done', nextStep: next, sig: sigB, now: 1 })).toMatchObject({
      effect: 'finished',
      state: { status: 'done' },
    });
  });

  it('stops auto-checking after 3 checks on a step until the user says done', () => {
    const s = { ...s0(), checksThisStep: 3 };
    expect(reduceGuide(s, { type: 'signature', sig: sigB, now: 99999 }).effect).toBeNull();
    expect(reduceGuide(s, { type: 'user_done', now: 99999 }).effect).toBe('check');
  });

  it('abandons from any state', () => {
    expect(reduceGuide(checking(), { type: 'abandon' })).toMatchObject({ effect: null, state: { status: 'abandoned' } });
  });
});

it('recognises advance utterances', () => {
  for (const t of ['done', 'ok next', 'I did it', 'what now?']) expect(isGuideAdvanceUtterance(t)).toBe(true);
  expect(isGuideAdvanceUtterance('how do I export a pdf')).toBe(false);
});
