import type { ProviderProfile } from '../types';
import { invokeTauri, XmlToolCallStreamParser, type StreamHandlers } from './runtimeBridge';

export interface NativeChatMessage {
  role: 'system' | 'user' | 'assistant';
  content: string;
  imageBase64?: string;
}

const GEMINI_OPENAI_BASE = 'https://generativelanguage.googleapis.com/v1beta/openai';

/** Flattens OpenAI-style messages into the Rust `ChatMessage` shape (text + one optional image). */
export function toNativeMessages(messages: Array<Record<string, unknown>>): NativeChatMessage[] {
  return messages.map((m) => {
    let content = '';
    let imageBase64: string | undefined;
    if (Array.isArray(m.content)) {
      const texts: string[] = [];
      for (const part of m.content as Array<Record<string, any>>) {
        if (part.type === 'text') texts.push(String(part.text ?? ''));
        if (part.type === 'image_url' && !imageBase64) {
          imageBase64 = String(part.image_url?.url ?? '').split(',')[1] || undefined;
        }
      }
      content = texts.join('\n');
    } else {
      content = String(m.content ?? '');
    }
    if (m.role === 'tool') {
      return { role: 'user', content: `Tool result (${String(m.name ?? 'tool')}): ${content}` };
    }
    const calls = m.tool_calls as Array<{ function?: { name?: string } }> | undefined;
    if (m.role === 'assistant' && !content && calls?.length) {
      content = calls.map((c) => `[called ${c.function?.name ?? 'tool'}]`).join(' ');
    }
    const role = m.role === 'system' || m.role === 'assistant' ? m.role : 'user';
    return imageBase64 ? { role, content, imageBase64 } : { role, content };
  });
}

export function resolveNativeProfile(p: ProviderProfile): ProviderProfile {
  if (p.kind !== 'gemini') return p;
  return { ...p, baseUrl: GEMINI_OPENAI_BASE, capabilities: { ...p.capabilities, nativeTools: true } };
}

/** Saves one profile to Rust config with its key in Credential Manager; returns the key-less copy. */
export async function saveProfileToNative(p: ProviderProfile): Promise<ProviderProfile> {
  const { apiKey, ...rest } = resolveNativeProfile(p);
  // Empty key keeps any key already stored for this profile.
  await invokeTauri('save_profile', { profile: rest, apiKey: apiKey?.trim() || null });
  return { ...p, apiKey: '' };
}

export async function syncProfilesToNative(
  next: ProviderProfile[],
  previous: ProviderProfile[]
): Promise<ProviderProfile[]> {
  const saved = await Promise.all(next.map(saveProfileToNative));
  const keep = new Set(next.map((p) => p.id));
  await Promise.all(
    previous.filter((p) => !keep.has(p.id)).map((p) => invokeTauri('delete_profile', { profileId: p.id }))
  );
  return saved;
}

interface LlmDelta {
  turnId: string;
  deltaText?: string | null;
  toolCall?: { id: string; name: string; argumentsJson: string } | null;
  done: boolean;
  error?: string | null;
}

export async function streamTauriChat(params: {
  profile: ProviderProfile;
  messages: Array<Record<string, unknown>>;
  tools?: Array<Record<string, unknown>>;
  signal: AbortSignal;
  handlers: StreamHandlers;
}): Promise<void> {
  const { profile, messages, tools, signal, handlers } = params;
  const { listen } = await import('@tauri-apps/api/event');
  const turnId = `turn_${Date.now()}_${Math.random().toString(36).slice(2, 8)}`;
  // Rust already extracts <tool_call> blocks; this parser only strips them from visible text.
  const xml = new XmlToolCallStreamParser();
  let finished = false;
  let unlisten: (() => void) | null = null;
  const finish = (fn?: () => void) => {
    if (finished) return;
    finished = true;
    unlisten?.();
    fn?.();
  };

  unlisten = await listen<LlmDelta>('aether://llm-delta', ({ payload }) => {
    if (finished || payload.turnId !== turnId) return;
    if (payload.error) return finish(() => handlers.onError(payload.error!));
    if (payload.deltaText) {
      const { visibleText } = xml.push(payload.deltaText);
      if (visibleText) handlers.onDeltaText(visibleText);
    }
    if (payload.toolCall) handlers.onToolCall(payload.toolCall);
    if (payload.done) finish(handlers.onDone);
  });

  if (signal.aborted) return finish(); // aborted while we were subscribing
  signal.addEventListener('abort', () => {
    if (finished) return;
    finish();
    void invokeTauri('cancel_chat_turn', { turnId }).catch(() => {});
  });

  try {
    await invokeTauri('stream_chat_turn', {
      request: { turnId, profileId: profile.id, messages: toNativeMessages(messages), tools: tools ?? null },
    });
    // Completion comes from the `done` event: events can land after invoke resolves.
  } catch (err) {
    finish(() => handlers.onError(String(err)));
  }
}
