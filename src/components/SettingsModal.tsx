import { connectProfile } from '../lib/providerConnect';
import { useEffect, useState } from 'react';
import {
  CheckCircle2,
  Cpu,
  Plus,
  RefreshCw,
  Search,
  Shield,
  Trash2,
  Volume2,
  Wifi,
  X,
} from 'lucide-react';
import type {
  AudioConfig,
  DiscoveredServer,
  GeminiStatusInfo,
  ProviderKind,
  ProviderProfile,
  SafetyMode,
} from '../types';
import { fetchModelsForProfile, isTauriRuntime, probeLocalServers } from '../lib/runtimeBridge';

interface SettingsModalProps {
  open: boolean;
  profiles: ProviderProfile[];
  activeProfileId: string;
  geminiStatus: GeminiStatusInfo;
  autoFallbackToGemini: boolean;
  audioConfig: AudioConfig;
  safetyMode: SafetyMode;
  wakeShortcut: string;
  onClose: () => void;
  onSaveProfiles: (profiles: ProviderProfile[], activeId: string) => void;
  onToggleAutoFallback: (enabled: boolean) => void;
  onSaveAudio: (audio: AudioConfig) => void;
  onSaveSafety: (mode: SafetyMode) => void;
  onSaveWakeShortcut: (shortcut: string) => void;
}

const PRESET_TEMPLATES: Array<{ label: string; kind: ProviderKind; baseUrl: string; model: string }> = [
  { label: 'Ollama Local', kind: 'ollama', baseUrl: 'http://localhost:11434/v1', model: 'qwen2.5:7b' },
  { label: 'LM Studio', kind: 'lmstudio', baseUrl: 'http://localhost:1234/v1', model: 'local-model' },
  { label: 'Bionic / llama.cpp', kind: 'bionic', baseUrl: 'http://localhost:8080/v1', model: 'default' },
  { label: 'OpenRouter', kind: 'custom', baseUrl: 'https://openrouter.ai/api/v1', model: 'openai/gpt-4o-mini' },
  { label: 'Groq', kind: 'custom', baseUrl: 'https://api.groq.com/openai/v1', model: 'meta-llama/llama-4-scout-17b-16e-instruct' },
  { label: 'DeepSeek', kind: 'custom', baseUrl: 'https://api.deepseek.com/v1', model: 'deepseek-chat' },
  { label: 'OpenAI', kind: 'custom', baseUrl: 'https://api.openai.com/v1', model: 'gpt-4o-mini' },
  { label: 'Google Gemini', kind: 'custom', baseUrl: 'https://generativelanguage.googleapis.com/v1beta/openai', model: 'gemini-3.5-flash-lite' },
  { label: 'Anthropic Claude', kind: 'custom', baseUrl: 'https://api.anthropic.com/v1', model: 'claude-sonnet-5-5' },
  { label: 'Mistral', kind: 'custom', baseUrl: 'https://api.mistral.ai/v1', model: 'mistral-small-latest' },
  { label: 'xAI Grok', kind: 'custom', baseUrl: 'https://api.x.ai/v1', model: 'grok-4' },
  { label: 'Cerebras', kind: 'custom', baseUrl: 'https://api.cerebras.ai/v1', model: 'llama3.1-8b' },
  { label: 'Together AI', kind: 'custom', baseUrl: 'https://api.together.xyz/v1', model: 'meta-llama/Llama-4-Scout-17B-16E-Instruct' },
  { label: 'Fireworks', kind: 'custom', baseUrl: 'https://api.fireworks.ai/inference/v1', model: 'accounts/fireworks/models/llama4-scout-instruct-basic' },
  { label: 'NVIDIA NIM', kind: 'custom', baseUrl: 'https://integrate.api.nvidia.com/v1', model: 'meta/llama-3.2-11b-vision-instruct' },
  { label: 'SambaNova', kind: 'custom', baseUrl: 'https://api.sambanova.ai/v1', model: 'Llama-4-Maverick-17B-128E-Instruct' },
  { label: 'Hugging Face', kind: 'custom', baseUrl: 'https://router.huggingface.co/v1', model: 'meta-llama/Llama-4-Scout-17B-16E-Instruct' },
  { label: 'Perplexity', kind: 'custom', baseUrl: 'https://api.perplexity.ai', model: 'sonar' },
  { label: 'Cohere', kind: 'custom', baseUrl: 'https://api.cohere.ai/compatibility/v1', model: 'command-a-vision-07-2025' },
  { label: 'GitHub Models', kind: 'custom', baseUrl: 'https://models.github.ai/inference', model: 'openai/gpt-4o-mini' },
];

export function SettingsModal({
  open,
  profiles,
  activeProfileId,
  geminiStatus,
  autoFallbackToGemini,
  audioConfig,
  safetyMode,
  wakeShortcut,
  onClose,
  onSaveProfiles,
  onToggleAutoFallback,
  onSaveAudio,
  onSaveSafety,
  onSaveWakeShortcut,
}: SettingsModalProps) {
  const [tab, setTab] = useState<'providers' | 'audio' | 'safety'>('providers');
  const [connectStatus, setConnectStatus] = useState<{ ok: boolean; text: string } | null>(null);
  const [connecting, setConnecting] = useState(false);
  const [draftProfiles, setDraftProfiles] = useState<ProviderProfile[]>(profiles);
  const [selectedId, setSelectedId] = useState<string>(activeProfileId);
  const [modelSearch, setModelSearch] = useState('');
  const [headersText, setHeadersText] = useState('{}');
  const [refreshingModels, setRefreshingModels] = useState(false);
  const [modelError, setModelError] = useState<string | null>(null);
  const [probing, setProbing] = useState(false);
  const [discovered, setDiscovered] = useState<DiscoveredServer[]>([]);

  useEffect(() => {
    if (open) {
      setDraftProfiles(profiles);
      setSelectedId(activeProfileId);
      const current = profiles.find((p) => p.id === activeProfileId) ?? profiles[0];
      setHeadersText(JSON.stringify(current?.customHeaders ?? {}, null, 2));
      setModelError(null);
    }
  }, [open, profiles, activeProfileId]);

  if (!open) return null;

  const activeProfile =
    draftProfiles.find((p) => p.id === selectedId) ?? draftProfiles[0];

  const updateSelected = (patch: Partial<ProviderProfile>) => {
    if (!activeProfile) return;
    setDraftProfiles((prev) =>
      prev.map((p) => (p.id === activeProfile.id ? { ...p, ...patch } : p))
    );
  };

  const handleSelectProfile = (id: string) => {
    setSelectedId(id);
    const next = draftProfiles.find((p) => p.id === id);
    setHeadersText(JSON.stringify(next?.customHeaders ?? {}, null, 2));
    setModelError(null);
  };

  const handleAddProfile = (preset?: (typeof PRESET_TEMPLATES)[number]) => {
    const id = `profile_${Date.now()}`;
    const created: ProviderProfile = {
      id,
      name: preset ? preset.label : 'Custom OpenAI Endpoint',
      kind: preset?.kind ?? 'custom',
      baseUrl: preset?.baseUrl ?? 'https://api.openai.com/v1',
      apiKey: '',
      customHeaders: {},
      selectedModel: preset?.model ?? 'gpt-4o-mini',
      availableModels: [],
      capabilities: {
        vision: preset?.kind !== 'bionic',
        nativeTools: preset?.kind !== 'bionic',
        compactPrompt: preset?.kind !== 'custom',
      },
      maxImageEdge: 1280,
      realtimeWsEnabled: false,
    };
    const next = [...draftProfiles, created];
    setDraftProfiles(next);
    setSelectedId(id);
    setHeadersText('{}');
    onSaveProfiles(next, id);
  };

  const handleDeleteProfile = (id: string) => {
    if (draftProfiles.length <= 1) return;
    const next = draftProfiles.filter((p) => p.id !== id);
    const nextActive = selectedId === id ? next[0].id : selectedId;
    setDraftProfiles(next);
    setSelectedId(nextActive);
    onSaveProfiles(next, nextActive);
  };

  const handleConnect = async () => {
    if (!activeProfile) return;
    setConnecting(true);
    setConnectStatus(null);
    const res = await connectProfile(activeProfile);
    const updated = draftProfiles.map((p) => (p.id === res.profile.id ? res.profile : p));
    setDraftProfiles(updated);
    onSaveProfiles(updated, res.ok ? res.profile.id : selectedId); // a working provider becomes the active one
    setConnectStatus(
      res.ok
        ? { ok: true, text: `Connected. Using ${res.profile.selectedModel}.` }
        : { ok: false, text: 'error' in res ? res.error : '' }
    );
    setConnecting(false);
  };

  const handleRefreshModels = async () => {
    if (!activeProfile) return;
    setRefreshingModels(true);
    setModelError(null);
    try {
      const models = await fetchModelsForProfile(activeProfile);
      const nextModel =
        models.length > 0 && !models.includes(activeProfile.selectedModel)
          ? models[0]
          : activeProfile.selectedModel;
      const updated = draftProfiles.map((p) =>
        p.id === activeProfile.id
          ? { ...p, availableModels: models, selectedModel: nextModel }
          : p
      );
      setDraftProfiles(updated);
      onSaveProfiles(updated, selectedId);
    } catch (err) {
      setModelError(err instanceof Error ? err.message : 'Failed fetching /v1/models');
    } finally {
      setRefreshingModels(false);
    }
  };

  const handleProbeLocal = async () => {
    setProbing(true);
    try {
      const found = await probeLocalServers();
      setDiscovered(found);
    } finally {
      setProbing(false);
    }
  };

  const handleApplyDiscovered = (srv: DiscoveredServer) => {
    const existing = draftProfiles.find(
      (p) => p.baseUrl.replace(/\/+$/, '') === srv.baseUrl.replace(/\/+$/, '')
    );
    if (existing) {
      const updated = draftProfiles.map((p) =>
        p.id === existing.id
          ? {
              ...p,
              availableModels: srv.models,
              selectedModel: srv.models[0] ?? p.selectedModel,
            }
          : p
      );
      setDraftProfiles(updated);
      setSelectedId(existing.id);
      onSaveProfiles(updated, existing.id);
      return;
    }

    const id = `local_${Date.now()}`;
    const created: ProviderProfile = {
      id,
      name: `${srv.name} (Auto)`,
      kind: srv.kind,
      baseUrl: srv.baseUrl,
      apiKey: '',
      customHeaders: {},
      selectedModel: srv.models[0] ?? 'local-model',
      availableModels: srv.models,
      capabilities: { vision: true, nativeTools: true, compactPrompt: true },
      maxImageEdge: 1280,
      realtimeWsEnabled: false,
    };
    const next = [...draftProfiles, created];
    setDraftProfiles(next);
    setSelectedId(id);
    onSaveProfiles(next, id);
  };

  const handleCommitHeaders = (raw: string) => {
    setHeadersText(raw);
    try {
      const parsed = JSON.parse(raw || '{}') as Record<string, string>;
      updateSelected({ customHeaders: parsed });
    } catch {
      // Wait for valid JSON
    }
  };

  const filteredModels = (activeProfile?.availableModels ?? []).filter((m) =>
    m.toLowerCase().includes(modelSearch.toLowerCase())
  );

  return (
    <div className="fixed inset-0 z-50 flex items-center justify-center bg-black/60 p-4 backdrop-blur-md">
      <div className="flex h-[min(700px,90vh)] w-[min(980px,96vw)] flex-col overflow-hidden glass-panel rounded-3xl text-slate-100">
        {/* Header */}
        <div className="flex items-center justify-between border-b border-slate-800 px-6 py-4">
          <div>
            <h2 className="font-display text-lg font-semibold tracking-tight text-white">
              Settings
            </h2>
            <p className="mt-0.5 text-xs text-slate-400">
              Connect any AI provider, set up voice, and choose how much AetherCursor may do on its own.
            </p>
          </div>
          <button
            type="button"
            onClick={() => {
              onSaveProfiles(draftProfiles, selectedId);
              onClose();
            }}
            className="rounded-lg p-2 text-slate-400 transition-colors hover:bg-slate-800 hover:text-white"
            aria-label="Close settings"
          >
            <X className="h-5 w-5" />
          </button>
        </div>

        {/* Navigation Tabs */}
        <div className="flex items-center gap-2 border-b border-slate-800 px-6 py-2.5">
          <button
            type="button"
            onClick={() => setTab('providers')}
            className={`inline-flex items-center gap-2 rounded-lg px-3 py-1.5 text-xs font-medium transition-colors whitespace-nowrap ${
              tab === 'providers'
                ? 'bg-blue-600 text-white'
                : 'text-slate-400 hover:bg-slate-800 hover:text-slate-100'
            }`}
          >
            <Cpu className="h-3.5 w-3.5" />
            <span>AI Providers & Models</span>
          </button>
          <button
            type="button"
            onClick={() => setTab('audio')}
            className={`inline-flex items-center gap-2 rounded-lg px-3 py-1.5 text-xs font-medium transition-colors whitespace-nowrap ${
              tab === 'audio'
                ? 'bg-blue-600 text-white'
                : 'text-slate-400 hover:bg-slate-800 hover:text-slate-100'
            }`}
          >
            <Volume2 className="h-3.5 w-3.5" />
            <span>Voice & Audio (STT/TTS)</span>
          </button>
          <button
            type="button"
            onClick={() => setTab('safety')}
            className={`inline-flex items-center gap-2 rounded-lg px-3 py-1.5 text-xs font-medium transition-colors whitespace-nowrap ${
              tab === 'safety'
                ? 'bg-blue-600 text-white'
                : 'text-slate-400 hover:bg-slate-800 hover:text-slate-100'
            }`}
          >
            <Shield className="h-3.5 w-3.5" />
            <span>Safety & Shortcuts</span>
          </button>
        </div>

        {/* Body */}
        <div className="flex-1 overflow-y-auto scrollbar-hud p-6">
          {tab === 'providers' && (
            <div className="grid grid-cols-1 gap-6 lg:grid-cols-12">
              {/* Left Sidebar: Profile List & Local Discovery */}
              <div className="space-y-4 lg:col-span-4">
                <div className="flex items-center justify-between">
                  <span className="text-xs font-medium text-slate-400">Saved Profiles</span>
                  <button
                    type="button"
                    onClick={() => handleAddProfile()}
                    className="inline-flex items-center gap-1 rounded-md bg-slate-800 px-2.5 py-1 text-xs font-medium text-slate-200 hover:bg-slate-700"
                  >
                    <Plus className="h-3.5 w-3.5" />
                    <span>Add</span>
                  </button>
                </div>

                <div className="space-y-1.5">
                  {draftProfiles.map((p) => {
                    const isSelected = p.id === activeProfile?.id;
                    return (
                      <div
                        key={p.id}
                        className={`flex items-center justify-between rounded-lg border px-3 py-2 text-left transition-colors ${
                          isSelected
                            ? 'border-blue-500/60 bg-blue-600/15 text-white'
                            : 'border-slate-800 bg-slate-950/40 text-slate-300 hover:border-slate-700'
                        }`}
                      >
                        <button
                          type="button"
                          onClick={() => handleSelectProfile(p.id)}
                          className="min-w-0 flex-1 text-left"
                        >
                          <div className="truncate text-xs font-semibold">{p.name}</div>
                          <div className="truncate font-mono text-[11px] text-slate-400">
                            {p.selectedModel || 'No model'}
                          </div>
                        </button>
                        {draftProfiles.length > 1 && (
                          <button
                            type="button"
                            onClick={() => handleDeleteProfile(p.id)}
                            className="ml-2 rounded p-1 text-slate-500 hover:bg-slate-800 hover:text-rose-400"
                            aria-label={`Delete ${p.name}`}
                          >
                            <Trash2 className="h-3.5 w-3.5" />
                          </button>
                        )}
                      </div>
                    );
                  })}
                </div>

                {/* Quick Presets */}
                <div className="border-t border-slate-800 pt-4">
                  <span className="text-xs font-medium text-slate-400">Quick Presets</span>
                  <div className="mt-2 grid grid-cols-2 gap-1.5">
                    {PRESET_TEMPLATES.map((preset) => (
                      <button
                        key={preset.label}
                        type="button"
                        onClick={() => handleAddProfile(preset)}
                        className="truncate rounded-md border border-slate-800 bg-slate-950/50 px-2.5 py-1.5 text-left text-xs text-slate-300 hover:border-slate-700 hover:text-white"
                      >
                        + {preset.label}
                      </button>
                    ))}
                  </div>
                </div>

                {/* Auto-Detect Local Servers */}
                <div className="border-t border-slate-800 pt-4">
                  <button
                    type="button"
                    onClick={handleProbeLocal}
                    disabled={probing}
                    className="flex w-full items-center justify-center gap-2 rounded-lg border border-slate-700 bg-slate-800 px-3 py-2 text-xs font-medium text-slate-100 hover:bg-slate-700 disabled:opacity-50"
                  >
                    <Wifi className={`h-3.5 w-3.5 ${probing ? 'animate-pulse text-blue-400' : ''}`} />
                    <span>{probing ? 'Scanning localhost ports...' : 'Scan Local Servers (Ollama / LM Studio / Bionic)'}</span>
                  </button>

                  {discovered.length > 0 && (
                    <div className="mt-2.5 space-y-1.5">
                      {discovered.map((srv) => (
                        <div
                          key={`${srv.name}-${srv.baseUrl}`}
                          className="flex items-center justify-between rounded-lg border border-slate-800 bg-slate-950/60 px-3 py-2 text-xs"
                        >
                          <div className="min-w-0">
                            <div className="flex items-center gap-1.5 font-medium text-slate-200">
                              <span>{srv.name}</span>
                              <span aria-hidden="true">·</span>
                              <span className={srv.reachable ? 'text-emerald-400' : 'text-slate-500'}>
                                {srv.reachable ? `${srv.models.length} models` : 'offline'}
                              </span>
                            </div>
                            <div className="truncate font-mono text-[11px] text-slate-500">
                              {srv.baseUrl}
                            </div>
                          </div>
                          {srv.reachable && (
                            <button
                              type="button"
                              onClick={() => handleApplyDiscovered(srv)}
                              className="ml-2 inline-flex items-center gap-1 rounded bg-emerald-600/20 px-2 py-1 text-[11px] font-medium text-emerald-300 hover:bg-emerald-600/30 shrink-0"
                            >
                              <CheckCircle2 className="h-3 w-3" />
                              <span>Use</span>
                            </button>
                          )}
                        </div>
                      ))}
                    </div>
                  )}
                </div>
              </div>

              {/* Right Panel: Selected Profile Editor */}
              {activeProfile && (
                <div className="space-y-4 lg:col-span-8">
                  {!isTauriRuntime() && (<div className="flex flex-wrap items-center justify-between gap-2 rounded-xl border border-slate-800 bg-slate-950/60 px-4 py-2.5 text-xs">
                    <div className="flex items-center gap-2">
                      <span className="font-medium text-slate-200">
                        Built-in Server Gemini
                      </span>
                      <span aria-hidden="true">·</span>
                      <span
                        className={
                          geminiStatus.configured ? 'text-emerald-400' : 'text-amber-300'
                        }
                      >
                        {geminiStatus.configured
                          ? 'Ready via Settings > Secrets'
                          : 'Set GEMINI_API_KEY in Settings > Secrets'}
                      </span>
                    </div>
                    <label className="inline-flex cursor-pointer items-center gap-2 text-slate-300">
                      <span>Auto-fallback when local server is offline</span>
                      <input
                        type="checkbox"
                        checked={autoFallbackToGemini}
                        onChange={(e) => onToggleAutoFallback(e.target.checked)}
                        className="h-4 w-4 rounded border-slate-600 bg-slate-900 text-blue-600"
                      />
                    </label>
                  </div>)}

                  {activeProfile.kind === 'gemini' && !isTauriRuntime() ? (
                    <div className="space-y-4 rounded-xl border border-slate-800 bg-slate-950/60 p-4">
                      <div>
                        <h3 className="text-sm font-semibold text-white">
                          Built-in Gemini Reasoning (Server-Managed)
                        </h3>
                        <p className="mt-1 text-xs leading-relaxed text-slate-400">
                          Uses the server-side Google GenAI SDK with multimodal screen context and native tool calling. Managed automatically through your environment Secrets panel—no browser key input needed.
                        </p>
                      </div>
                      <label className="block">
                        <span className="text-xs font-medium text-slate-300">Gemini Model</span>
                        <select
                          value={activeProfile.selectedModel}
                          onChange={(e) => updateSelected({ selectedModel: e.target.value })}
                          className="mt-1.5 w-full rounded-lg border border-slate-700 bg-slate-950 px-3 py-2 font-mono text-xs text-white focus:border-blue-500 focus:outline-none"
                        >
                          {(geminiStatus.models.length > 0
                            ? geminiStatus.models
                            : ['gemini-4-hydrogen', 'gemini-3.1-flash-lite']
                          ).map((m) => (
                            <option key={m} value={m}>
                              {m}
                            </option>
                          ))}
                        </select>
                      </label>
                    </div>
                  ) : (
                    <>
                      <div className="grid grid-cols-1 gap-4 sm:grid-cols-2">
                        <label className="block">
                          <span className="text-xs font-medium text-slate-300">Profile Name</span>
                          <input
                            type="text"
                            value={activeProfile.name}
                            onChange={(e) => updateSelected({ name: e.target.value })}
                            className="mt-1.5 w-full rounded-lg border border-slate-700 bg-slate-950 px-3 py-2 text-sm text-white focus:border-blue-500 focus:outline-none"
                          />
                        </label>
                        <label className="block">
                          <span className="text-xs font-medium text-slate-300">Base URL (OpenAI v1)</span>
                          <input
                            type="text"
                            value={activeProfile.baseUrl}
                            onChange={(e) => updateSelected({ baseUrl: e.target.value })}
                            placeholder="https://openrouter.ai/api/v1"
                            className="mt-1.5 w-full rounded-lg border border-slate-700 bg-slate-950 px-3 py-2 font-mono text-xs text-white focus:border-blue-500 focus:outline-none"
                          />
                        </label>
                      </div>

                      <div className="grid grid-cols-1 gap-4 sm:grid-cols-2">
                        <label className="block">
                          <span className="text-xs font-medium text-slate-300">API Key (paste, then Connect & test)</span>
                          <input
                            type="password"
                            value={activeProfile.apiKey ?? ''}
                            onChange={(e) => updateSelected({ apiKey: e.target.value })}
                            placeholder="sk-..."
                            className="mt-1.5 w-full rounded-lg border border-slate-700 bg-slate-950 px-3 py-2 font-mono text-xs text-white focus:border-blue-500 focus:outline-none"
                          />
                        </label>

                        <label className="block">
                          <span className="text-xs font-medium text-slate-300">Manual / Active Model ID</span>
                          <input
                            type="text"
                            value={activeProfile.selectedModel}
                            onChange={(e) => updateSelected({ selectedModel: e.target.value })}
                            placeholder="qwen2.5:7b or gpt-4o-mini"
                            className="mt-1.5 w-full rounded-lg border border-slate-700 bg-slate-950 px-3 py-2 font-mono text-xs text-white focus:border-blue-500 focus:outline-none"
                          />
                        </label>
                      </div>

                      {/* Live /v1/models Discovery */}
                      <div className="rounded-xl border border-slate-800 bg-slate-950/60 p-4">
                        <div className="flex flex-wrap items-center justify-between gap-2">
                          <div>
                            <h3 className="text-xs font-semibold text-slate-200">
                              Live Model Discovery (/v1/models)
                            </h3>
                            <p className="text-[11px] text-slate-400">
                              Fetches available models directly from the configured Base URL.
                            </p>
                          </div>
                          <button
                            type="button"
                            onClick={handleConnect}
                            disabled={connecting}
                            className="inline-flex items-center gap-1.5 btn-primary rounded-lg px-3.5 py-1.5 text-xs font-semibold text-white disabled:opacity-50"
                          >
                            <span>{connecting ? 'Testing…' : 'Connect & test'}</span>
                          </button>
                          <button
                            type="button"
                            onClick={handleRefreshModels}
                            disabled={refreshingModels}
                            className="inline-flex items-center gap-1.5 rounded-lg bg-blue-600 px-3 py-1.5 text-xs font-medium text-white hover:bg-blue-500 disabled:opacity-50"
                          >
                            <RefreshCw className={`h-3.5 w-3.5 ${refreshingModels ? 'animate-spin' : ''}`} />
                            <span>Refresh Models</span>
                          </button>
                        </div>

                    {connectStatus && (
                      <p
                        role="status"
                        className={`mt-2 rounded-md border px-3 py-1.5 text-xs ${connectStatus.ok ? 'border-emerald-500/30 bg-emerald-500/10 text-emerald-300' : 'border-rose-500/30 bg-rose-500/10 text-rose-300'}`}
                      >
                        {connectStatus.text}
                      </p>
                    )}
                    {modelError && (
                      <p className="mt-2 rounded-md border border-rose-500/30 bg-rose-500/10 px-3 py-1.5 text-xs text-rose-300">
                        {modelError}
                      </p>
                    )}

                    {activeProfile.availableModels.length > 0 && (
                      <div className="mt-3 space-y-2">
                        <div className="relative">
                          <Search className="pointer-events-none absolute top-2.5 left-3 h-3.5 w-3.5 text-slate-500" />
                          <input
                            type="text"
                            value={modelSearch}
                            onChange={(e) => setModelSearch(e.target.value)}
                            placeholder="Filter discovered models..."
                            className="w-full rounded-lg border border-slate-800 bg-slate-900 py-1.5 pr-3 pl-8 text-xs text-white focus:border-blue-500 focus:outline-none"
                          />
                        </div>
                        <div className="max-h-32 overflow-y-auto scrollbar-hud grid grid-cols-1 gap-1 sm:grid-cols-2">
                          {filteredModels.map((m) => (
                            <button
                              key={m}
                              type="button"
                              onClick={() => updateSelected({ selectedModel: m })}
                              className={`truncate rounded-md px-2.5 py-1.5 text-left font-mono text-[11px] transition-colors ${
                                activeProfile.selectedModel === m
                                  ? 'bg-blue-600 text-white'
                                  : 'bg-slate-900 text-slate-300 hover:bg-slate-800'
                              }`}
                            >
                              {m}
                            </button>
                          ))}
                        </div>
                      </div>
                    )}
                      </div>
                    </>
                  )}

                  {/* Adaptive Capabilities & Image Compression */}
                  <div className="grid grid-cols-1 gap-4 sm:grid-cols-2">
                    <div className="space-y-2.5 rounded-xl border border-slate-800 bg-slate-950/60 p-4">
                      <span className="block text-xs font-semibold text-slate-200">
                        Model Capabilities
                      </span>
                      <label className="flex items-center justify-between text-xs text-slate-300">
                        <span>Supports Vision (image_url)</span>
                        <input
                          type="checkbox"
                          checked={activeProfile.capabilities.vision}
                          onChange={(e) =>
                            updateSelected({
                              capabilities: { ...activeProfile.capabilities, vision: e.target.checked },
                            })
                          }
                          className="h-4 w-4 rounded border-slate-600 bg-slate-900 text-blue-600"
                        />
                      </label>
                      <label className="flex items-center justify-between text-xs text-slate-300">
                        <span>Native Tool Calling (tools)</span>
                        <input
                          type="checkbox"
                          checked={activeProfile.capabilities.nativeTools}
                          onChange={(e) =>
                            updateSelected({
                              capabilities: {
                                ...activeProfile.capabilities,
                                nativeTools: e.target.checked,
                              },
                            })
                          }
                          className="h-4 w-4 rounded border-slate-600 bg-slate-900 text-blue-600"
                        />
                      </label>
                      <label className="flex items-center justify-between text-xs text-slate-300">
                        <span>Compact Prompt (&lt;10B XML fallback)</span>
                        <input
                          type="checkbox"
                          checked={activeProfile.capabilities.compactPrompt}
                          onChange={(e) =>
                            updateSelected({
                              capabilities: {
                                ...activeProfile.capabilities,
                                compactPrompt: e.target.checked,
                              },
                            })
                          }
                          className="h-4 w-4 rounded border-slate-600 bg-slate-900 text-blue-600"
                        />
                      </label>
                      {activeProfile.kind !== 'gemini' && (
                        <label className="flex items-center justify-between text-xs text-slate-300">
                          <span>Realtime WebSocket (/v1/realtime)</span>
                          <input
                            type="checkbox"
                            checked={activeProfile.realtimeWsEnabled}
                            onChange={(e) =>
                              updateSelected({ realtimeWsEnabled: e.target.checked })
                            }
                            className="h-4 w-4 rounded border-slate-600 bg-slate-900 text-blue-600"
                          />
                        </label>
                      )}
                    </div>

                    <div className="space-y-3 rounded-xl border border-slate-800 bg-slate-950/60 p-4">
                      <div>
                        <span className="block text-xs font-semibold text-slate-200">
                          Screenshot Compression Max Edge
                        </span>
                        <div className="mt-2 grid grid-cols-3 gap-1.5">
                          {([768, 1280, 1568] as const).map((edge) => (
                            <button
                              key={edge}
                              type="button"
                              onClick={() => updateSelected({ maxImageEdge: edge })}
                              className={`rounded-md py-1.5 font-mono text-xs font-medium tabular-nums transition-colors ${
                                activeProfile.maxImageEdge === edge
                                  ? 'bg-blue-600 text-white'
                                  : 'bg-slate-900 text-slate-400 hover:text-white'
                              }`}
                            >
                              {edge}px
                            </button>
                          ))}
                        </div>
                      </div>

                      {activeProfile.kind !== 'gemini' && (
                        <label className="block">
                          <span className="text-xs font-medium text-slate-300">
                            Custom Headers (JSON)
                          </span>
                          <textarea
                            rows={2}
                            value={headersText}
                            onChange={(e) => handleCommitHeaders(e.target.value)}
                            className="mt-1 w-full rounded-lg border border-slate-800 bg-slate-900 p-2 font-mono text-[11px] text-slate-200 focus:border-blue-500 focus:outline-none"
                          />
                        </label>
                      )}
                    </div>
                  </div>
                </div>
              )}
            </div>
          )}

          {tab === 'audio' && (
            <div className="grid grid-cols-1 gap-6 md:grid-cols-2">
              <div className="space-y-4 rounded-xl border border-slate-800 bg-slate-950/60 p-5">
                <h3 className="font-display text-sm font-semibold text-white">
                  Speech-to-Text (STT)
                </h3>
                <div className="grid grid-cols-3 gap-2">
                  <button
                    type="button"
                    onClick={() => onSaveAudio({ ...audioConfig, sttMode: 'native' })}
                    className={`rounded-lg px-2.5 py-2 text-xs font-medium ${
                      audioConfig.sttMode === 'native'
                        ? 'bg-blue-600 text-white'
                        : 'bg-slate-900 text-slate-300'
                    }`}
                  >
                    Browser Speech
                  </button>
                  <button
                    type="button"
                    onClick={() => onSaveAudio({ ...audioConfig, sttMode: 'gemini' })}
                    className={`rounded-lg px-2.5 py-2 text-xs font-medium ${
                      audioConfig.sttMode === 'gemini'
                        ? 'bg-blue-600 text-white'
                        : 'bg-slate-900 text-slate-300'
                    }`}
                  >
                    Built-in Gemini
                  </button>
                  <button
                    type="button"
                    onClick={() => onSaveAudio({ ...audioConfig, sttMode: 'openai_compat' })}
                    className={`rounded-lg px-2.5 py-2 text-xs font-medium ${
                      audioConfig.sttMode === 'openai_compat'
                        ? 'bg-blue-600 text-white'
                        : 'bg-slate-900 text-slate-300'
                    }`}
                  >
                    OpenAI Whisper
                  </button>
                </div>

                {audioConfig.sttMode === 'gemini' ? (
                  <p className="rounded-lg border border-slate-800 bg-slate-900/70 px-3 py-2.5 text-xs leading-relaxed text-slate-300">
                    Uses server-side <span className="font-mono text-sky-300">gemini-3.5-transcribe</span> with live browser interim captions beside Clicky. Managed via environment Secrets.
                  </p>
                ) : (
                  <>
                    <label className="block">
                      <span className="text-xs text-slate-400">STT Base URL</span>
                      <input
                        type="text"
                        value={audioConfig.sttBaseUrl}
                        onChange={(e) => onSaveAudio({ ...audioConfig, sttBaseUrl: e.target.value })}
                        placeholder="https://api.groq.com/openai/v1"
                        className="mt-1 w-full rounded-lg border border-slate-800 bg-slate-900 px-3 py-2 font-mono text-xs text-white"
                      />
                    </label>
                    <label className="block">
                      <span className="text-xs text-slate-400">STT Model</span>
                      <input
                        type="text"
                        value={audioConfig.sttModel}
                        onChange={(e) => onSaveAudio({ ...audioConfig, sttModel: e.target.value })}
                        placeholder="whisper-large-v3-turbo"
                        className="mt-1 w-full rounded-lg border border-slate-800 bg-slate-900 px-3 py-2 font-mono text-xs text-white"
                      />
                    </label>
                    <label className="block">
                      <span className="text-xs text-slate-400">STT API Key (optional)</span>
                      <input
                        type="password"
                        value={audioConfig.sttApiKey ?? ''}
                        onChange={(e) => onSaveAudio({ ...audioConfig, sttApiKey: e.target.value })}
                        className="mt-1 w-full rounded-lg border border-slate-800 bg-slate-900 px-3 py-2 font-mono text-xs text-white"
                      />
                    </label>
                  </>
                )}
              </div>

              <div className="space-y-4 rounded-xl border border-slate-800 bg-slate-950/60 p-5">
                <h3 className="font-display text-sm font-semibold text-white">
                  Text-to-Speech (TTS)
                </h3>
                <div className="grid grid-cols-3 gap-2">
                  <button
                    type="button"
                    onClick={() => onSaveAudio({ ...audioConfig, ttsMode: 'native' })}
                    className={`rounded-lg px-2.5 py-2 text-xs font-medium ${
                      audioConfig.ttsMode === 'native'
                        ? 'bg-blue-600 text-white'
                        : 'bg-slate-900 text-slate-300'
                    }`}
                  >
                    Native / SAPI
                  </button>
                  <button
                    type="button"
                    onClick={() => onSaveAudio({ ...audioConfig, ttsMode: 'gemini' })}
                    className={`rounded-lg px-2.5 py-2 text-xs font-medium ${
                      audioConfig.ttsMode === 'gemini'
                        ? 'bg-blue-600 text-white'
                        : 'bg-slate-900 text-slate-300'
                    }`}
                  >
                    Built-in Gemini
                  </button>
                  <button
                    type="button"
                    onClick={() => onSaveAudio({ ...audioConfig, ttsMode: 'openai_compat' })}
                    className={`rounded-lg px-2.5 py-2 text-xs font-medium ${
                      audioConfig.ttsMode === 'openai_compat'
                        ? 'bg-blue-600 text-white'
                        : 'bg-slate-900 text-slate-300'
                    }`}
                  >
                    OpenAI / Kokoro
                  </button>
                </div>

                {audioConfig.ttsMode === 'gemini' ? (
                  <label className="block">
                    <span className="text-xs text-slate-400">Gemini Spoken Voice</span>
                    <select
                      value={audioConfig.geminiVoice ?? 'Kore'}
                      onChange={(e) =>
                        onSaveAudio({
                          ...audioConfig,
                          geminiVoice: e.target.value as AudioConfig['geminiVoice'],
                        })
                      }
                      className="mt-1.5 w-full rounded-lg border border-slate-800 bg-slate-900 px-3 py-2 text-xs text-white"
                    >
                      {(['Kore', 'Puck', 'Charon', 'Fenrir', 'Zephyr'] as const).map((v) => (
                        <option key={v} value={v}>
                          {v}
                        </option>
                      ))}
                    </select>
                  </label>
                ) : (
                  <>
                    <label className="block">
                      <span className="text-xs text-slate-400">TTS Base URL</span>
                      <input
                        type="text"
                        value={audioConfig.ttsBaseUrl}
                        onChange={(e) => onSaveAudio({ ...audioConfig, ttsBaseUrl: e.target.value })}
                        placeholder="http://localhost:8880/v1"
                        className="mt-1 w-full rounded-lg border border-slate-800 bg-slate-900 px-3 py-2 font-mono text-xs text-white"
                      />
                    </label>
                    <div className="grid grid-cols-2 gap-3">
                      <label className="block">
                        <span className="text-xs text-slate-400">TTS Model</span>
                        <input
                          type="text"
                          value={audioConfig.ttsModel}
                          onChange={(e) => onSaveAudio({ ...audioConfig, ttsModel: e.target.value })}
                          placeholder="kokoro"
                          className="mt-1 w-full rounded-lg border border-slate-800 bg-slate-900 px-3 py-2 font-mono text-xs text-white"
                        />
                      </label>
                      <label className="block">
                        <span className="text-xs text-slate-400">Voice</span>
                        <input
                          type="text"
                          value={audioConfig.ttsVoice}
                          onChange={(e) => onSaveAudio({ ...audioConfig, ttsVoice: e.target.value })}
                          placeholder="alloy"
                          className="mt-1 w-full rounded-lg border border-slate-800 bg-slate-900 px-3 py-2 font-mono text-xs text-white"
                        />
                      </label>
                    </div>
                    <label className="block">
                      <span className="text-xs text-slate-400">TTS API Key (optional)</span>
                      <input
                        type="password"
                        value={audioConfig.ttsApiKey ?? ''}
                        onChange={(e) => onSaveAudio({ ...audioConfig, ttsApiKey: e.target.value })}
                        className="mt-1 w-full rounded-lg border border-slate-800 bg-slate-900 px-3 py-2 font-mono text-xs text-white"
                      />
                    </label>
                  </>
                )}
              </div>
            </div>
          )}

          {tab === 'safety' && (
            <div className="grid grid-cols-1 gap-6 md:grid-cols-2">
              <div className="space-y-3 rounded-xl border border-slate-800 bg-slate-950/60 p-5">
                <h3 className="font-display text-sm font-semibold text-white">
                  Execution Safety Mode
                </h3>
                {(
                  [
                    {
                      id: 'voice_auto',
                      title: 'Voice-Authorized Auto (Default)',
                      desc: 'Executes requested actions immediately with visual pointer feedback; prompts before overwriting existing files.',
                    },
                    {
                      id: 'confirm_every',
                      title: 'Confirm Every Action',
                      desc: 'Displays a 1-click Approve [Enter] / Cancel [Esc] toast with target preview before every click or launch.',
                    },
                    {
                      id: 'tutor_only',
                      title: 'Tutor-Only',
                      desc: 'Screen sharing, voice talk-back, drawing, and notepads active; OS mutation actions disabled.',
                    },
                  ] as const
                ).map((mode) => (
                  <button
                    key={mode.id}
                    type="button"
                    onClick={() => onSaveSafety(mode.id)}
                    className={`w-full rounded-xl border p-3.5 text-left transition-colors ${
                      safetyMode === mode.id
                        ? 'border-blue-500/70 bg-blue-600/15'
                        : 'border-slate-800 bg-slate-900/50 hover:border-slate-700'
                    }`}
                  >
                    <div className="text-xs font-semibold text-white">{mode.title}</div>
                    <div className="mt-1 text-xs leading-relaxed text-slate-400">{mode.desc}</div>
                  </button>
                ))}
              </div>

              <div className="space-y-4 rounded-xl border border-slate-800 bg-slate-950/60 p-5">
                <h3 className="font-display text-sm font-semibold text-white">
                  Global Hotkeys
                </h3>
                <label className="block">
                  <span className="text-xs text-slate-400">Wake Agent Shortcut</span>
                  <select
                    value={wakeShortcut}
                    onChange={(e) => onSaveWakeShortcut(e.target.value)}
                    className="mt-1.5 w-full rounded-lg border border-slate-700 bg-slate-900 px-3 py-2 text-xs text-white"
                  >
                    <option value="Alt+Space">Alt + Space (Default)</option>
                    <option value="Ctrl+Space">Ctrl + Space</option>
                    <option value="Alt+Shift+A">Alt + Shift + A</option>
                  </select>
                </label>
                <div className="space-y-2 border-t border-slate-800 pt-3 text-xs text-slate-400">
                  <div className="flex justify-between">
                    <span>Hold to Talk &amp; Instant Screen Capture</span>
                    <span className="font-mono text-slate-200">Hold {wakeShortcut}</span>
                  </div>
                  <div className="flex justify-between">
                    <span>One-Key Dictation into Focused Input</span>
                    <span className="font-mono text-slate-200">Alt + D</span>
                  </div>
                  <div className="flex justify-between">
                    <span>Toggle 3D Visual Explainer</span>
                    <span className="font-mono text-slate-200">Alt + 3</span>
                  </div>
                  <div className="flex justify-between">
                    <span>Pin Cursor to Element</span>
                    <span className="font-mono text-slate-200">Alt + P</span>
                  </div>
                  <div className="flex justify-between">
                    <span>Toggle Live Screen Share</span>
                    <span className="font-mono text-slate-200">Alt + S</span>
                  </div>
                  <div className="flex justify-between">
                    <span>Interrupt TTS &amp; Clear Drawings</span>
                    <span className="font-mono text-slate-200">Esc</span>
                  </div>
                </div>
              </div>
            </div>
          )}
        </div>

        {/* Footer */}
        <div className="flex items-center justify-end gap-3 border-t border-slate-800 px-6 py-3.5">
          <button
            type="button"
            onClick={() => {
              onSaveProfiles(draftProfiles, selectedId);
              onClose();
            }}
            className="rounded-lg bg-blue-600 px-4 py-2 text-xs font-medium text-white transition-colors hover:bg-blue-500"
          >
            Save & Apply
          </button>
        </div>
      </div>
    </div>
  );
}
