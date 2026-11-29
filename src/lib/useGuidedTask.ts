import { useCallback, useEffect, useRef, useState } from 'react';
import type { DrawElement, ProviderProfile, UiaElementSummary } from '../types';
import {
  reduceGuide,
  startGuide,
  type ForegroundSignature,
  type GuideEvent,
  type GuideState,
  type GuideStep,
} from './guidedTask';
import { captureScreenContext, invokeTauri, isTauriRuntime, streamAssistantChat } from './runtimeBridge';
import { OPENAI_TOOLS_SCHEMA } from './toolDispatcher';
import { snapPointToUia } from './uiaSnap';

const POLL_MS = 750;
const TICK_MS = 5000;
const CHECK_TOOLS = OPENAI_TOOLS_SCHEMA.filter((t) => (t as any).function?.name === 'report_guide_step');

interface Deps {
  profile: ProviderProfile;
  getUia: () => UiaElementSummary[];
  draw: (els: DrawElement[]) => void;
  speak: (text: string) => void;
}

const readSig = (): Promise<ForegroundSignature | null> =>
  isTauriRuntime() ? invokeTauri<ForegroundSignature>('get_foreground_signature').catch(() => null) : Promise.resolve(null);

/** Runs a guide_task: shows a step, watches the foreground cheaply, and asks the model only when something changed. */
export function useGuidedTask(deps: Deps) {
  const depsRef = useRef(deps);
  depsRef.current = deps;
  const stateRef = useRef<GuideState | null>(null);
  const feedbackRef = useRef('');
  const [active, setActive] = useState(false);

  const showStep = useCallback((step: GuideStep) => {
    const { draw, speak, getUia } = depsRef.current;
    draw(
      step.target
        ? [{ type: 'clear' }, { type: 'pointer', ...snapPointToUia(step.target, getUia()).point, label: step.targetLabel }]
        : [{ type: 'clear' }]
    );
    speak(step.instruction);
  }, []);

  const dispatch = useCallback((e: GuideEvent) => {
    const s = stateRef.current;
    if (!s) return;
    const { state, effect } = reduceGuide(s, e);
    stateRef.current = state;
    const { draw, speak } = depsRef.current;
    if (effect === 'show_step') showStep(state.step);
    if (effect === 'nudge') speak(feedbackRef.current || "Still with me? Say 'done' when you've finished, or ask me anything.");
    if (effect === 'finished') {
      draw([{ type: 'clear' }]);
      speak("That's it — you're done.");
    }
    if (state.status === 'done' || state.status === 'abandoned') {
      stateRef.current = null;
      setActive(false);
    }
    if (effect === 'check') void check(state);
  }, []);

  const check = async (s: GuideState) => {
    const verdict = (status: 'done' | 'not_yet' | 'goal_complete' | 'stuck', nextStep?: GuideStep) =>
      readSig().then((sig) => dispatch({ type: 'verdict', status, nextStep, sig, now: Date.now() }));
    try {
      const { profile } = depsRef.current;
      const ctx = await captureScreenContext(profile.maxImageEdge, {
        activeWindowTitle: '',
        cursorNorm: { x: 500, y: 500 },
        uiaElements: depsRef.current.getUia(),
      });
      const controls = ctx.uiaElements.map((u) => `${u.name} (${u.controlType}) @${Math.round(u.rect.x)},${Math.round(u.rect.y)}`).join('; ');
      const system = `You are checking a live walkthrough. Goal: "${s.goal}". Step ${s.stepIndex + 1} asked the user to: "${s.step.instruction}". Look at the screenshot and call report_guide_step exactly once: status "done" with next_step (instruction, target {x,y} in 0-1000, target_label) if the step is complete, "goal_complete" if the whole goal is achieved, "not_yet" if not done (feedback = a short hint), or "stuck" if the user seems lost. Visible controls: ${controls}${
        profile.capabilities.nativeTools && !profile.capabilities.compactPrompt
          ? ''
          : ' Reply ONLY with: <tool_call>{"name":"report_guide_step","arguments":{"status":"...","feedback":"...","next_step":{"instruction":"...","target":{"x":0,"y":0},"target_label":"..."}}}</tool_call>'
      }`;
      let reported = false;
      await new Promise<void>((resolve) =>
        streamAssistantChat({
          profile,
          messages: [
            { role: 'system', content: system },
            {
              role: 'user',
              content: ctx.screenshotBase64
                ? [{ type: 'text', text: 'Current screen.' }, { type: 'image_url', image_url: { url: `data:image/jpeg;base64,${ctx.screenshotBase64}` } }]
                : 'No screenshot available.',
            },
          ],
          tools: CHECK_TOOLS,
          signal: new AbortController().signal,
          handlers: {
            onDeltaText: () => {},
            onToolCall: (tc) => {
              if (tc.name !== 'report_guide_step' || reported) return;
              reported = true;
              const a = JSON.parse(tc.argumentsJson || '{}');
              feedbackRef.current = a.feedback ?? '';
              const n = a.next_step;
              void verdict(a.status ?? 'not_yet', n && { instruction: String(n.instruction ?? ''), target: n.target, targetLabel: n.target_label });
            },
            onDone: resolve,
            onError: () => resolve(),
          },
        })
      );
      if (!reported) await verdict('not_yet'); // never hang in 'checking'
    } catch {
      await verdict('not_yet');
    }
  };

  const startSeq = useRef(0);
  const start = useCallback(async (goal: string, first: GuideStep) => {
    const seq = ++startSeq.current;
    const sig = await readSig();
    if (seq !== startSeq.current) return; // abandoned (Esc) while reading the signature
    stateRef.current = startGuide(goal, first, sig, Date.now());
    feedbackRef.current = '';
    setActive(true);
    showStep(first);
  }, []);

  useEffect(() => {
    if (!active) return;
    const poll = isTauriRuntime()
      ? window.setInterval(() => void readSig().then((sig) => sig && dispatch({ type: 'signature', sig, now: Date.now() })), POLL_MS)
      : 0;
    const tick = window.setInterval(() => dispatch({ type: 'tick', now: Date.now() }), TICK_MS);
    return () => {
      window.clearInterval(poll);
      window.clearInterval(tick);
    };
  }, [active]);

  return {
    active,
    // For long-lived callbacks: reads live state, not the render snapshot.
    isActive: () => stateRef.current !== null,
    start,
    userDone: useCallback(() => dispatch({ type: 'user_done', now: Date.now() }), []),
    abandon: useCallback(() => {
      startSeq.current++;
      dispatch({ type: 'abandon' });
    }, []),
  };
}
