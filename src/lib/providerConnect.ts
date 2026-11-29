import type { ProviderProfile } from '../types';
import { fetchModelsForProfile, isTauriRuntime, streamAssistantChat } from './runtimeBridge';
import { saveProfileToNative } from './nativeChat';

const NOT_CHAT = /embed|whisper|tts|transcri|speech|audio|guard|moderation|image|dall-e|rerank/i;
const FAST_VISION = /flash|mini|4o|sonnet|haiku|small|scout|vision|pixtral|grok/i;

/** Chooses a usable chat model: the preferred one if offered, else a fast vision-capable one. */
export function pickModel(models: string[], preferred: string): string {
  if (models.includes(preferred)) return preferred;
  const chat = models.filter((m) => !NOT_CHAT.test(m));
  return chat.find((m) => FAST_VISION.test(m)) ?? chat[0] ?? preferred;
}

/** Saves the key, finds a model, and proves the provider answers. Returns the updated profile or the exact error. */
export async function connectProfile(
  profile: ProviderProfile
): Promise<{ ok: true; profile: ProviderProfile } | { ok: false; error: string; profile: ProviderProfile }> {
  let models: string[] = [];
  let listError = '';
  try {
    models = await fetchModelsForProfile(profile); // in Tauri this also stores the key in Credential Manager
  } catch (err) {
    listError = String(err instanceof Error ? err.message : err);
  }
  const next = { ...profile, availableModels: models.length ? models : profile.availableModels, selectedModel: pickModel(models, profile.selectedModel) };

  // Rust streams with the model from its saved config, so persist the picked model first.
  if (isTauriRuntime()) await saveProfileToNative(next);

  const ctl = new AbortController();
  const timer = setTimeout(() => ctl.abort(), 20000);
  try {
    const error = await new Promise<string | null>((resolve) => {
      ctl.signal.addEventListener('abort', () => resolve('No reply within 20 seconds.'));
      void streamAssistantChat({
        profile: next,
        allowGeminiFallback: false,
        messages: [{ role: 'user', content: 'Reply with the single word OK.' }],
        signal: ctl.signal,
        handlers: { onDeltaText: () => {}, onToolCall: () => {}, onDone: () => resolve(null), onError: (e) => resolve(e) },
      });
    });
    if (error) return { ok: false, profile: next, error: listError ? `${error} (model list: ${listError})` : error };
    return { ok: true, profile: next };
  } finally {
    clearTimeout(timer);
  }
}
