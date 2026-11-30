import type { ProviderProfile } from '../types';
import { fetchModelsForProfile, isTauriRuntime, streamAssistantChat } from './runtimeBridge';
import { saveProfileToNative } from './nativeChat';

const NOT_CHAT = /embed|whisper|tts|transcri|speech|audio|guard|moderation|image|dall-e|rerank|live|robotics|lyria|banana|computer-use|antigravity|deep-research|aqa|genie|omni|decision|customtools/i;
const rank = (m: string) => (/lite|[-/]mini|haiku|small|instant|8b/i.test(m) ? 0 : /flash|scout|4o|sonnet|grok|vision|pixtral/i.test(m) ? 1 : 2);

/** Models to try in order: the preferred one if offered, then fast chat models (big "thinking" models can stall a 15 s test). */
export function modelCandidates(models: string[], preferred: string): string[] {
  const chat = models.filter((m) => !NOT_CHAT.test(m)).sort((a, b) => rank(a) - rank(b));
  return [...new Set([...(models.includes(preferred) ? [preferred] : []), ...chat])];
}

export const pickModel = (models: string[], preferred: string): string => modelCandidates(models, preferred)[0] ?? preferred;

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
  const available = models.length ? models : profile.availableModels;
  const tries = modelCandidates(models, profile.selectedModel).slice(0, 3);
  let next: ProviderProfile = { ...profile, availableModels: available };
  let error: string | null = null;
  for (const model of tries.length ? tries : [profile.selectedModel]) {
    next = { ...next, selectedModel: model };
    // Rust streams with the model from its saved config, so persist the picked model first.
    if (isTauriRuntime()) await saveProfileToNative(next);
    error = await testChat(next);
    if (!error) return { ok: true, profile: next };
  }
  return { ok: false, profile: next, error: listError ? `${error} (model list: ${listError})` : error! };
}

async function testChat(profile: ProviderProfile): Promise<string | null> {
  const ctl = new AbortController();
  const timer = setTimeout(() => ctl.abort(), 15000);
  try {
    return await new Promise<string | null>((resolve) => {
      ctl.signal.addEventListener('abort', () => resolve(`${profile.selectedModel}: no reply within 15 seconds.`));
      void streamAssistantChat({
        profile,
        allowGeminiFallback: false,
        messages: [{ role: 'user', content: 'Reply with the single word OK.' }],
        signal: ctl.signal,
        handlers: { onDeltaText: () => {}, onToolCall: () => {}, onDone: () => resolve(null), onError: (e) => resolve(`${profile.selectedModel}: ${e}`) },
      });
    });
  } finally {
    clearTimeout(timer);
  }
}
