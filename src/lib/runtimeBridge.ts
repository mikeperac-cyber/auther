import type {
  DiscoveredServer,
  GeminiStatusInfo,
  ParsedToolCall,
  PixelRect,
  ProviderProfile,
  ScreenContextPayload,
  UiaElementSummary,
} from '../types';

export function isTauriRuntime(): boolean {
  return typeof window !== 'undefined' && '__TAURI_INTERNALS__' in window;
}

export function isLocalhostUrl(rawUrl: string): boolean {
  try {
    const u = new URL(rawUrl);
    return u.hostname === 'localhost' || u.hostname === '127.0.0.1' || u.hostname === '::1';
  } catch {
    return false;
  }
}

export const DEFAULT_GEMINI_PROFILE: ProviderProfile = {
  id: 'gemini-builtin',
  name: 'Built-in Gemini (Server)',
  kind: 'gemini',
  baseUrl: '/api/gemini',
  apiKey: '',
  customHeaders: {},
  selectedModel: 'gemini-4-hydrogen',
  availableModels: ['gemini-4-hydrogen', 'gemini-3.1-flash-lite'],
  capabilities: { vision: true, nativeTools: true, compactPrompt: false },
  maxImageEdge: 1280,
  realtimeWsEnabled: false,
};

export const DEFAULT_PROFILES: ProviderProfile[] = [
  DEFAULT_GEMINI_PROFILE,
  {
    id: 'ollama-local',
    name: 'Ollama (Local)',
    kind: 'ollama',
    baseUrl: 'http://localhost:11434/v1',
    apiKey: '',
    customHeaders: {},
    selectedModel: 'qwen2.5:7b',
    availableModels: [],
    capabilities: { vision: true, nativeTools: true, compactPrompt: true },
    maxImageEdge: 1280,
    realtimeWsEnabled: false,
  },
  {
    id: 'lmstudio-local',
    name: 'LM Studio (Local)',
    kind: 'lmstudio',
    baseUrl: 'http://localhost:1234/v1',
    apiKey: '',
    customHeaders: {},
    selectedModel: 'local-model',
    availableModels: [],
    capabilities: { vision: true, nativeTools: true, compactPrompt: true },
    maxImageEdge: 1280,
    realtimeWsEnabled: false,
  },
  {
    id: 'bionic-local',
    name: 'Bionic / llama.cpp (Local)',
    kind: 'bionic',
    baseUrl: 'http://localhost:8080/v1',
    apiKey: '',
    customHeaders: {},
    selectedModel: 'default',
    availableModels: [],
    capabilities: { vision: false, nativeTools: false, compactPrompt: true },
    maxImageEdge: 768,
    realtimeWsEnabled: false,
  },
  {
    id: 'openai-cloud',
    name: 'OpenAI-Compatible Cloud',
    kind: 'custom',
    baseUrl: 'https://api.openai.com/v1',
    apiKey: '',
    customHeaders: {},
    selectedModel: 'gpt-4o-mini',
    availableModels: [],
    capabilities: { vision: true, nativeTools: true, compactPrompt: false },
    maxImageEdge: 1568,
    realtimeWsEnabled: false,
  },
];

export async function fetchGeminiStatus(): Promise<GeminiStatusInfo> {
  try {
    // Native has no Gemini server; Gemini runs as a normal key-based profile there.
    if (isTauriRuntime()) throw new Error('no server');
    const resp = await fetch('/api/gemini/status', {
      method: 'GET',
      signal: AbortSignal.timeout(4000),
    });
    if (!resp.ok) {
      return {
        configured: false,
        defaultModel: 'gemini-4-hydrogen',
        models: ['gemini-4-hydrogen', 'gemini-3.1-flash-lite'],
      };
    }
    return (await resp.json()) as GeminiStatusInfo;
  } catch {
    return {
      configured: false,
      defaultModel: 'gemini-4-hydrogen',
      models: ['gemini-4-hydrogen', 'gemini-3.1-flash-lite'],
    };
  }
}

export async function invokeTauri<T>(cmd: string, args?: Record<string, unknown>): Promise<T> {
  const { invoke } = await import('@tauri-apps/api/core');
  return invoke<T>(cmd, args);
}

export async function syncInteractiveRects(rects: PixelRect[]): Promise<void> {
  if (!isTauriRuntime()) return;
  try {
    await invokeTauri('set_overlay_interactive_rects', { rects });
  } catch {
    // Non-fatal outside Windows overlay
  }
}

export async function probeLocalServers(): Promise<DiscoveredServer[]> {
  if (isTauriRuntime()) {
    try {
      return await invokeTauri<DiscoveredServer[]>('probe_local_servers');
    } catch {
      // Fallback to browser probing
    }
  }

  const candidates: Array<{ kind: DiscoveredServer['kind']; name: string; baseUrl: string }> = [
    { kind: 'lmstudio', name: 'LM Studio', baseUrl: 'http://localhost:1234/v1' },
    { kind: 'ollama', name: 'Ollama', baseUrl: 'http://localhost:11434/v1' },
    { kind: 'bionic', name: 'Bionic / llama.cpp', baseUrl: 'http://localhost:8080/v1' },
    { kind: 'bionic', name: 'Bionic Gateway (:3001)', baseUrl: 'http://localhost:3001/v1' },
  ];

  const results = await Promise.all(
    candidates.map(async (c): Promise<DiscoveredServer> => {
      const start = performance.now();
      try {
        const resp = await fetch(`${c.baseUrl}/models`, {
          method: 'GET',
          signal: AbortSignal.timeout(1800),
        });
        if (!resp.ok) {
          return { ...c, reachable: false, models: [] };
        }
        const json = (await resp.json()) as {
          data?: Array<{ id?: string }>;
          models?: Array<{ id?: string; name?: string }>;
        };
        const ids = [
          ...(json.data?.map((m) => m.id).filter((x): x is string => Boolean(x)) ?? []),
          ...(json.models?.map((m) => m.id ?? m.name).filter((x): x is string => Boolean(x)) ?? []),
        ];
        return {
          ...c,
          reachable: true,
          models: Array.from(new Set(ids)),
          latencyMs: Math.round(performance.now() - start),
        };
      } catch {
        return { ...c, reachable: false, models: [] };
      }
    })
  );

  return results;
}

export async function fetchModelsForProfile(profile: ProviderProfile): Promise<string[]> {
  if (isTauriRuntime()) {
    const { saveProfileToNative } = await import('./nativeChat');
    await saveProfileToNative(profile);
    return invokeTauri<string[]>('fetch_models', { profileId: profile.id });
  }
  if (profile.kind === 'gemini') {
    const status = await fetchGeminiStatus();
    return status.models.length > 0
      ? status.models
      : ['gemini-4-hydrogen', 'gemini-3.1-flash-lite'];
  }

  const cleanBase = profile.baseUrl.replace(/\/+$/, '');
  if (!cleanBase) throw new Error('Base URL is required');

  // Direct browser fetch for localhost endpoints so user's local Ollama/LM Studio/Bionic works directly
  if (isLocalhostUrl(cleanBase)) {
    try {
      const headers: Record<string, string> = { ...profile.customHeaders };
      if (profile.apiKey?.trim()) {
        headers.Authorization = `Bearer ${profile.apiKey.trim()}`;
      }
      const resp = await fetch(`${cleanBase}/models`, {
        method: 'GET',
        headers,
        signal: AbortSignal.timeout(4500),
      });
      if (resp.ok) {
        const json = (await resp.json()) as {
          data?: Array<{ id?: string }>;
          models?: Array<{ id?: string; name?: string }>;
        };
        const ids = [
          ...(json.data?.map((m) => m.id).filter((x): x is string => Boolean(x)) ?? []),
          ...(json.models?.map((m) => m.id ?? m.name).filter((x): x is string => Boolean(x)) ?? []),
        ];
        return Array.from(new Set(ids));
      }
    } catch {
      // Fall through to Express proxy if browser CORS blocked localhost
    }
  }

  const resp = await fetch('/api/llm/models', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({
      baseUrl: cleanBase,
      apiKey: profile.apiKey,
      customHeaders: profile.customHeaders,
    }),
  });
  const json = (await resp.json()) as { models?: string[]; error?: string };
  if (!resp.ok) {
    throw new Error(json.error || `Failed to fetch /models (HTTP ${resp.status})`);
  }
  return json.models ?? [];
}

export function sampleVideoFrameBase64(
  video: HTMLVideoElement | null,
  maxEdge: 768 | 1280 | 1568
): string {
  if (!video || video.readyState < 2 || !video.videoWidth || !video.videoHeight) {
    return '';
  }
  const scale = Math.min(1, maxEdge / Math.max(video.videoWidth, video.videoHeight));
  const canvas = document.createElement('canvas');
  canvas.width = Math.max(320, Math.round(video.videoWidth * scale));
  canvas.height = Math.max(180, Math.round(video.videoHeight * scale));
  const ctx = canvas.getContext('2d');
  if (!ctx) return '';
  ctx.drawImage(video, 0, 0, canvas.width, canvas.height);
  const dataUrl = canvas.toDataURL('image/jpeg', 0.8);
  return dataUrl.split(',')[1] ?? '';
}

/**
 * Captures the real device screen context: native Windows DXGI/xcap + UIA in Tauri,
 * or live sampled frame from the active getDisplayMedia <video> stream / uploaded frame in browser mode.
 */
export async function captureScreenContext(
  maxEdge: 768 | 1280 | 1568,
  state: {
    activeWindowTitle: string;
    cursorNorm: { x: number; y: number };
    uiaElements: UiaElementSummary[];
    liveVideoElement?: HTMLVideoElement | null;
    overrideScreenshotBase64?: string | null;
  }
): Promise<ScreenContextPayload> {
  if (isTauriRuntime()) {
    try {
      return await invokeTauri<ScreenContextPayload>('capture_screen_and_uia', { maxEdge });
    } catch {
      // Fall through cleanly if capture command failed momentarily
    }
  }

  let screenshotBase64 = state.overrideScreenshotBase64 || '';
  if (!screenshotBase64 && state.liveVideoElement) {
    screenshotBase64 = sampleVideoFrameBase64(state.liveVideoElement, maxEdge);
  }

  const widthPx =
    state.liveVideoElement?.videoWidth ||
    (typeof window !== 'undefined' ? window.innerWidth : 1280);
  const heightPx =
    state.liveVideoElement?.videoHeight ||
    (typeof window !== 'undefined' ? window.innerHeight : 720);

  return {
    screenshotBase64,
    widthPx,
    heightPx,
    originX: 0,
    originY: 0,
    scaleFactor: typeof window !== 'undefined' ? window.devicePixelRatio || 1 : 1,
    activeWindowTitle: state.activeWindowTitle,
    cursorNorm: state.cursorNorm,
    uiaElements: state.uiaElements.slice(0, 40),
  };
}

export interface StreamHandlers {
  onDeltaText: (chunk: string) => void;
  onToolCall: (call: ParsedToolCall) => void;
  onDone: () => void;
  onError: (err: string) => void;
}

export class XmlToolCallStreamParser {
  private buffer = '';

  push(chunk: string): { visibleText: string; toolCalls: ParsedToolCall[] } {
    this.buffer += chunk;
    const toolCalls: ParsedToolCall[] = [];
    let visibleText = '';

    while (true) {
      const start = this.buffer.indexOf('<tool_call>');
      if (start === -1) {
        // Hold back partial `<tool_call` prefix at tail
        const partialIdx = this.buffer.lastIndexOf('<');
        if (partialIdx !== -1 && '<tool_call>'.startsWith(this.buffer.slice(partialIdx))) {
          visibleText += this.buffer.slice(0, partialIdx);
          this.buffer = this.buffer.slice(partialIdx);
        } else {
          visibleText += this.buffer;
          this.buffer = '';
        }
        break;
      }

      if (start > 0) {
        visibleText += this.buffer.slice(0, start);
        this.buffer = this.buffer.slice(start);
      }

      const end = this.buffer.indexOf('</tool_call>');
      if (end === -1) {
        break;
      }

      const rawJson = this.buffer.slice('<tool_call>'.length, end).trim();
      this.buffer = this.buffer.slice(end + '</tool_call>'.length);

      try {
        const parsed = JSON.parse(rawJson) as { name?: string; arguments?: unknown };
        if (parsed.name) {
          toolCalls.push({
            id: `xml_${crypto.randomUUID?.() ?? Math.random().toString(36).slice(2)}`,
            name: parsed.name,
            argumentsJson:
              typeof parsed.arguments === 'string'
                ? parsed.arguments
                : JSON.stringify(parsed.arguments ?? {}),
          });
        }
      } catch {
        // Ignore malformed tool block without crashing stream
      }
    }

    return { visibleText, toolCalls };
  }

  flushRemaining(): string {
    const rest = this.buffer;
    this.buffer = '';
    return rest;
  }
}

export async function streamOpenAiCompatChat(params: {
  profile: ProviderProfile;
  messages: Array<Record<string, unknown>>;
  tools?: Array<Record<string, unknown>>;
  signal: AbortSignal;
  handlers: StreamHandlers;
}): Promise<void> {
  const { profile, messages, tools, signal, handlers } = params;
  const cleanBase = profile.baseUrl.replace(/\/+$/, '');
  const payload: Record<string, unknown> = {
    model: profile.selectedModel,
    messages,
    stream: true,
  };
  if (tools && tools.length > 0 && profile.capabilities.nativeTools && !profile.capabilities.compactPrompt) {
    payload.tools = tools;
  }

  // Optional Realtime WebSocket Mode
  if (profile.realtimeWsEnabled && cleanBase.startsWith('http')) {
    const wsUrl = cleanBase.replace(/^http/, 'ws') + `/realtime?model=${encodeURIComponent(profile.selectedModel)}`;
    try {
      await new Promise<void>((resolve, reject) => {
        const ws = new WebSocket(wsUrl);
        const xmlParser = new XmlToolCallStreamParser();
        signal.addEventListener('abort', () => ws.close());
        ws.onopen = () => {
          const lastUser = messages[messages.length - 1];
          ws.send(
            JSON.stringify({
              type: 'conversation.item.create',
              item: {
                type: 'message',
                role: 'user',
                content: [{ type: 'input_text', text: String(lastUser?.content ?? '') }],
              },
            })
          );
          ws.send(JSON.stringify({ type: 'response.create' }));
        };
        ws.onmessage = (ev) => {
          try {
            const msg = JSON.parse(String(ev.data)) as { type?: string; delta?: string; name?: string; arguments?: string };
            if (msg.type === 'response.text.delta' && msg.delta) {
              const { visibleText, toolCalls } = xmlParser.push(msg.delta);
              if (visibleText) handlers.onDeltaText(visibleText);
              toolCalls.forEach(handlers.onToolCall);
            } else if (msg.type === 'response.function_call_arguments.done' && msg.name) {
              handlers.onToolCall({
                id: `ws_${Date.now()}`,
                name: msg.name,
                argumentsJson: msg.arguments ?? '{}',
              });
            } else if (msg.type === 'response.done') {
              ws.close();
              handlers.onDone();
              resolve();
            }
          } catch {
            // ignore
          }
        };
        ws.onerror = () => reject(new Error('Realtime WebSocket handshake failed; falling back to HTTP SSE'));
      });
      return;
    } catch {
      // Fall back smoothly to standard REST/SSE below
    }
  }

  let response: Response | null = null;
  if (isLocalhostUrl(cleanBase)) {
    try {
      const headers: Record<string, string> = {
        'Content-Type': 'application/json',
        Accept: 'text/event-stream',
        ...profile.customHeaders,
      };
      if (profile.apiKey?.trim()) {
        headers.Authorization = `Bearer ${profile.apiKey.trim()}`;
      }
      response = await fetch(`${cleanBase}/chat/completions`, {
        method: 'POST',
        headers,
        body: JSON.stringify(payload),
        signal,
      });
    } catch {
      response = null;
    }
  }

  if (!response) {
    response = await fetch('/api/llm/chat', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({
        baseUrl: cleanBase,
        apiKey: profile.apiKey,
        customHeaders: profile.customHeaders,
        payload,
      }),
      signal,
    });
  }

  if (!response.ok || !response.body) {
    const errBody = await response.text().catch(() => '');
    let msg = `Provider error HTTP ${response.status}`;
    try {
      const parsed = JSON.parse(errBody) as { error?: string | { message?: string } };
      if (typeof parsed.error === 'string') msg = parsed.error;
      else if (parsed.error?.message) msg = parsed.error.message;
    } catch {
      if (errBody) msg = `${msg}: ${errBody.slice(0, 180)}`;
    }
    handlers.onError(msg);
    return;
  }

  const reader = response.body.getReader();
  const decoder = new TextDecoder();
  const xmlParser = new XmlToolCallStreamParser();
  const nativeToolAcc = new Map<number, { id: string; name: string; args: string }>();
  let sseBuf = '';

  const flushNativeTools = () => {
    for (const tc of nativeToolAcc.values()) {
      if (tc.name) {
        handlers.onToolCall({
          id: tc.id || `tc_${Math.random().toString(36).slice(2)}`,
          name: tc.name,
          argumentsJson: tc.args || '{}',
        });
      }
    }
    nativeToolAcc.clear();
  };

  while (true) {
    const { done, value } = await reader.read();
    if (done) break;
    sseBuf += decoder.decode(value, { stream: true });

    let nlIdx: number;
    while ((nlIdx = sseBuf.indexOf('\n')) !== -1) {
      const line = sseBuf.slice(0, nlIdx).trim();
      sseBuf = sseBuf.slice(nlIdx + 1);
      if (!line.startsWith('data:')) continue;
      const data = line.slice(5).trim();
      if (data === '[DONE]') {
        const rest = xmlParser.flushRemaining();
        if (rest) handlers.onDeltaText(rest);
        flushNativeTools();
        handlers.onDone();
        return;
      }

      try {
        const json = JSON.parse(data) as {
          choices?: Array<{
            delta?: {
              content?: string;
              tool_calls?: Array<{
                index?: number;
                id?: string;
                function?: { name?: string; arguments?: string };
              }>;
            };
          }>;
        };
        const delta = json.choices?.[0]?.delta;
        if (delta?.content) {
          const { visibleText, toolCalls } = xmlParser.push(delta.content);
          if (visibleText) handlers.onDeltaText(visibleText);
          toolCalls.forEach(handlers.onToolCall);
        }
        if (Array.isArray(delta?.tool_calls)) {
          for (const tc of delta.tool_calls) {
            const idx = tc.index ?? 0;
            const prev = nativeToolAcc.get(idx) ?? { id: '', name: '', args: '' };
            if (tc.id) prev.id = tc.id;
            if (tc.function?.name) prev.name += tc.function.name;
            if (tc.function?.arguments) prev.args += tc.function.arguments;
            nativeToolAcc.set(idx, prev);
          }
        }
      } catch {
        // Ignore keep-alive comments or partial JSON
      }
    }
  }

  const tail = xmlParser.flushRemaining();
  if (tail) handlers.onDeltaText(tail);
  flushNativeTools();
  handlers.onDone();
}

export async function streamGeminiChat(params: {
  model?: string;
  messages: Array<Record<string, unknown>>;
  tools?: Array<Record<string, unknown>>;
  signal: AbortSignal;
  handlers: StreamHandlers;
}): Promise<void> {
  const { model, messages, tools, signal, handlers } = params;
  const response = await fetch('/api/gemini/chat', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({
      model: model || 'gemini-4-hydrogen',
      messages,
      tools,
    }),
    signal,
  });

  if (!response.ok || !response.body) {
    const errBody = await response.text().catch(() => '');
    let msg = `Gemini error HTTP ${response.status}`;
    try {
      const parsed = JSON.parse(errBody) as { error?: string };
      if (parsed.error) msg = parsed.error;
    } catch {
      if (errBody) msg = `${msg}: ${errBody.slice(0, 180)}`;
    }
    handlers.onError(msg);
    return;
  }

  const reader = response.body.getReader();
  const decoder = new TextDecoder();
  let sseBuf = '';

  while (true) {
    const { done, value } = await reader.read();
    if (done) break;
    sseBuf += decoder.decode(value, { stream: true });

    let nlIdx: number;
    while ((nlIdx = sseBuf.indexOf('\n')) !== -1) {
      const line = sseBuf.slice(0, nlIdx).trim();
      sseBuf = sseBuf.slice(nlIdx + 1);
      if (!line.startsWith('data:')) continue;
      const raw = line.slice(5).trim();
      if (!raw) continue;
      try {
        const evt = JSON.parse(raw) as {
          deltaText?: string;
          toolCall?: ParsedToolCall;
          done?: boolean;
          error?: string;
        };
        if (evt.error) {
          handlers.onError(evt.error);
          return;
        }
        if (evt.deltaText) handlers.onDeltaText(evt.deltaText);
        if (evt.toolCall) handlers.onToolCall(evt.toolCall);
        if (evt.done) {
          handlers.onDone();
          return;
        }
      } catch {
        // Ignore partial chunk
      }
    }
  }

  handlers.onDone();
}

export async function streamAssistantChat(params: {
  profile: ProviderProfile;
  fallbackGeminiProfile?: ProviderProfile | null;
  allowGeminiFallback?: boolean;
  geminiConfigured?: boolean;
  messages: Array<Record<string, unknown>>;
  tools?: Array<Record<string, unknown>>;
  signal: AbortSignal;
  handlers: StreamHandlers;
  onProviderResolved?: (providerLabel: string, usedFallback: boolean) => void;
}): Promise<void> {
  const {
    profile,
    fallbackGeminiProfile,
    allowGeminiFallback = true,
    geminiConfigured = false,
    messages,
    tools,
    signal,
    handlers,
    onProviderResolved,
  } = params;

  if (isTauriRuntime()) {
    const { streamTauriChat, resolveNativeProfile } = await import('./nativeChat');
    onProviderResolved?.(`${profile.name} (${profile.selectedModel})`, false);
    await streamTauriChat({ profile: resolveNativeProfile(profile), messages, tools, signal, handlers });
    return;
  }

  if (profile.kind === 'gemini') {
    onProviderResolved?.(profile.selectedModel || 'gemini-4-hydrogen', false);
    await streamGeminiChat({
      model: profile.selectedModel,
      messages,
      tools,
      signal,
      handlers,
    });
    return;
  }

  let erroredMsg: string | null = null;
  let emittedContent = false;

  await streamOpenAiCompatChat({
    profile,
    messages,
    tools,
    signal,
    handlers: {
      onDeltaText: (chunk) => {
        emittedContent = true;
        handlers.onDeltaText(chunk);
      },
      onToolCall: (tc) => {
        emittedContent = true;
        handlers.onToolCall(tc);
      },
      onDone: () => {
        onProviderResolved?.(`${profile.name} (${profile.selectedModel})`, false);
        handlers.onDone();
      },
      onError: (err) => {
        erroredMsg = err;
      },
    },
  });

  if (erroredMsg) {
    const canFallback =
      !emittedContent &&
      allowGeminiFallback &&
      geminiConfigured &&
      !signal.aborted;
    if (canFallback) {
      const gemModel = fallbackGeminiProfile?.selectedModel || 'gemini-4-hydrogen';
      onProviderResolved?.(gemModel, true);
      await streamGeminiChat({
        model: gemModel,
        messages,
        tools,
        signal,
        handlers,
      });
      return;
    }
    handlers.onError(erroredMsg);
  }
}
