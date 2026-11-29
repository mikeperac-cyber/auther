import { beforeEach, describe, expect, it, vi } from 'vitest';

const invoke = vi.fn();
let emit: (payload: unknown) => void = () => {};
const unlisten = vi.fn();
vi.mock('@tauri-apps/api/core', () => ({ invoke: (...a: unknown[]) => invoke(...a) }));
vi.mock('@tauri-apps/api/event', () => ({
  listen: async (_: string, cb: (e: { payload: unknown }) => void) => {
    emit = (payload) => cb({ payload });
    return unlisten;
  },
}));

import {
  resolveNativeProfile,
  streamTauriChat,
  syncProfilesToNative,
  toNativeMessages,
} from '../nativeChat';
import { DEFAULT_GEMINI_PROFILE, DEFAULT_PROFILES } from '../runtimeBridge';

const handlers = () => ({ onDeltaText: vi.fn(), onToolCall: vi.fn(), onDone: vi.fn(), onError: vi.fn() });

beforeEach(() => {
  invoke.mockReset().mockResolvedValue(undefined);
  unlisten.mockReset();
});

describe('toNativeMessages', () => {
  it('collapses text + image parts', () => {
    const out = toNativeMessages([
      { role: 'user', content: [{ type: 'text', text: 'a' }, { type: 'image_url', image_url: { url: 'data:image/jpeg;base64,QUJD' } }] },
    ]);
    expect(out).toEqual([{ role: 'user', content: 'a', imageBase64: 'QUJD' }]);
  });
  it('maps tool results and tool-call-only assistant turns', () => {
    expect(toNativeMessages([{ role: 'tool', name: 'click_ui_element', content: 'ok' }])).toEqual([
      { role: 'user', content: 'Tool result (click_ui_element): ok' },
    ]);
    expect(
      toNativeMessages([{ role: 'assistant', content: '', tool_calls: [{ function: { name: 'click_ui_element' } }] }])
    ).toEqual([{ role: 'assistant', content: '[called click_ui_element]' }]);
  });
});

describe('resolveNativeProfile', () => {
  it('points gemini at the OpenAI-compatible endpoint', () => {
    const p = resolveNativeProfile(DEFAULT_GEMINI_PROFILE);
    expect(p.baseUrl).toBe('https://generativelanguage.googleapis.com/v1beta/openai');
    expect(p.capabilities.nativeTools).toBe(true);
    expect(resolveNativeProfile(DEFAULT_PROFILES[1])).toBe(DEFAULT_PROFILES[1]);
  });
});

describe('streamTauriChat', () => {
  const start = async (h = handlers(), signal = new AbortController().signal) => {
    await streamTauriChat({ profile: DEFAULT_PROFILES[1], messages: [{ role: 'user', content: 'hi' }], tools: [{ x: 1 }], signal, handlers: h });
    const turnId = invoke.mock.calls.find((c) => c[0] === 'stream_chat_turn')![1].request.turnId as string;
    return { h, turnId };
  };

  it('forwards deltas, tool calls and done for its own turn only', async () => {
    const { h, turnId } = await start();
    expect(invoke.mock.calls[0][1].request.tools).toEqual([{ x: 1 }]);
    emit({ turnId: 'other', deltaText: 'nope', done: false });
    emit({ turnId, deltaText: 'Hi', done: false });
    emit({ turnId, toolCall: { id: '1', name: 'draw_on_screen', argumentsJson: '{}' }, done: false });
    emit({ turnId, done: true });
    expect(h.onDeltaText.mock.calls).toEqual([['Hi']]);
    expect(h.onToolCall).toHaveBeenCalledWith({ id: '1', name: 'draw_on_screen', argumentsJson: '{}' });
    expect(h.onDone).toHaveBeenCalledOnce();
    expect(unlisten).toHaveBeenCalled();
  });

  it('drops late events after abort and cancels the Rust turn', async () => {
    const ctl = new AbortController();
    const { h, turnId } = await start(handlers(), ctl.signal);
    ctl.abort();
    await new Promise((r) => setTimeout(r, 0)); // invokeTauri imports lazily
    emit({ turnId, deltaText: 'late', done: false });
    expect(h.onDeltaText).not.toHaveBeenCalled();
    expect(invoke).toHaveBeenCalledWith('cancel_chat_turn', { turnId });
    expect(unlisten).toHaveBeenCalled();
  });

  it('reports error events', async () => {
    const { h, turnId } = await start();
    emit({ turnId, error: 'Provider HTTP 401', done: true });
    expect(h.onError).toHaveBeenCalledWith('Provider HTTP 401');
    expect(h.onDone).not.toHaveBeenCalled();
  });
});

describe('syncProfilesToNative', () => {
  it('saves keys separately, deletes removed profiles, strips keys', async () => {
    const [a, b, c] = [
      { ...DEFAULT_PROFILES[1], id: 'a', apiKey: 'sk-a' },
      { ...DEFAULT_PROFILES[1], id: 'b', apiKey: '' },
      { ...DEFAULT_PROFILES[1], id: 'c' },
    ];
    const out = await syncProfilesToNative([a, b], [a, c]);
    const saveA = invoke.mock.calls.find((x) => x[0] === 'save_profile' && x[1].profile.id === 'a')![1];
    expect(saveA.apiKey).toBe('sk-a');
    expect(saveA.profile.apiKey).toBeUndefined();
    expect(invoke).toHaveBeenCalledWith('delete_profile', { profileId: 'c' });
    expect(out.every((p) => p.apiKey === '')).toBe(true);
  });
});
