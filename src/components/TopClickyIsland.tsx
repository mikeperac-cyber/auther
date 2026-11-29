import React, { useEffect, useRef, useState } from 'react';
import { motion } from 'motion/react';
import {
  BookOpen,
  Bot,
  Box,
  CheckCircle2,
  ChevronDown,
  ChevronUp,
  CircleDot,
  Compass,
  Download,
  Eye,
  EyeOff,
  GraduationCap,
  ImagePlus,
  Keyboard,
  LogOut,
  Mail,
  Mic,
  MicOff,
  MonitorOff,
  MonitorUp,
  MousePointerClick,
  Pin,
  PinOff,
  Play,
  RefreshCw,
  RotateCcw,
  Send,
  Settings,
  SlidersHorizontal,
  Square,
  StickyNote,
  Trash2,
  Wifi,
  X,
} from 'lucide-react';
import type {
  AgentConnectorKind,
  DiscoveredServer,
  GeminiStatusInfo,
  PinColorKey,
  PinnedCursorTarget,
  PixelRect,
  ProviderProfile,
  SafetyMode,
  SpawnedAgent,
  TeachingLesson,
  TeachingLevel,
  TeachingMode,
} from '../types';
import { PIN_COLOR_LIST, PIN_COLOR_PRESETS } from '../lib/pinPresets';
import {
  fetchModelsForProfile,
  probeLocalServers,
} from '../lib/runtimeBridge';
import { signInWithGmail, signOutGmail } from '../lib/gmailAuth';
import { BUILT_IN_LESSONS } from '../lib/teachingLessons';

type IslandTab = 'ask' | 'teach' | 'agents' | 'settings';

interface TopClickyIslandProps {
  isTauri: boolean;
  listening: boolean;
  dictating?: boolean;
  thinking: boolean;
  screenShareEnabled: boolean;
  followCursor: boolean;
  pinnedTargets: PinnedCursorTarget[];
  activePinId: string | null;
  selectedPinColor: PinColorKey;
  pinPicking: boolean;
  hasLiveStream: boolean;
  hasSnapshot: boolean;
  recording: boolean;
  recordingSeconds: number;
  recordedWebmUrl: string | null;
  micLevel: number;
  transcript: string;
  assistantReply: string;
  profiles: ProviderProfile[];
  activeProfileId: string;
  geminiStatus?: GeminiStatusInfo;
  safetyMode: SafetyMode;
  wakeShortcut: string;
  gmailUserEmail: string | null;
  agents: SpawnedAgent[];
  activeLesson: TeachingLesson | null;
  teachingMode: TeachingMode;
  explainerOpen?: boolean;
  onChangeTeachingMode: (mode: TeachingMode) => void;
  onToggleDictation?: () => void;
  onToggle3DExplainer?: () => void;
  onStartBuiltInLesson: (lessonId: string) => void;
  onStartTopicLesson: (topic: string, level: TeachingLevel) => void;
  onExplainCurrentScreen: () => void;
  onSubmitPrompt: (text: string) => void;
  onWalkNextStep: () => void;
  onToggleListening: () => void;
  onToggleFollowCursor: () => void;
  onStartPinPick: () => void;
  onCancelPinPick: () => void;
  onSelectPinColor: (color: PinColorKey) => void;
  onActivatePin: (pinId: string) => void;
  onUpdatePinTarget: (
    pinId: string,
    patch: Partial<Pick<PinnedCursorTarget, 'label' | 'color'>>
  ) => void;
  onRemovePin: (pinId: string) => void;
  onClearAllPins: () => void;
  onToggleScreenShare: () => void;
  onShareRealScreen: () => void;
  onToggleRecording: () => void;
  onUploadScreenImage: (file: File) => void;
  onClearSnapshot: () => void;
  onNewNotepad: () => void;
  onInterrupt: () => void;
  onSelectProfile: (profileId: string) => void;
  onUpdateProfiles: (profiles: ProviderProfile[], activeId: string) => void;
  onSaveSafety: (mode: SafetyMode) => void;
  onSaveWakeShortcut: (shortcut: string) => void;
  onOpenFullSettings: () => void;
  onOpenFullAgents: () => void;
  onGmailChanged: (email: string | null) => void;
  onSpawnQuickAgent: (goal: string, connector: SpawnedAgent['connector']) => void;
  onRerunAgent?: (agentId: string) => void;
  onFocusAgentNotepad?: (notepadId: string) => void;
  onBoundsChange: (rect: PixelRect) => void;
}

function formatDuration(sec: number): string {
  const m = Math.floor(sec / 60);
  const s = sec % 60;
  return `${String(m).padStart(2, '0')}:${String(s).padStart(2, '0')}`;
}

export function TopClickyIsland({
  isTauri,
  listening,
  dictating = false,
  thinking,
  screenShareEnabled,
  followCursor,
  pinnedTargets,
  activePinId,
  selectedPinColor,
  pinPicking,
  hasLiveStream,
  hasSnapshot,
  recording,
  recordingSeconds,
  recordedWebmUrl,
  micLevel,
  transcript,
  assistantReply,
  profiles,
  activeProfileId,
  geminiStatus,
  safetyMode,
  wakeShortcut,
  gmailUserEmail,
  agents,
  activeLesson,
  teachingMode,
  explainerOpen = false,
  onChangeTeachingMode,
  onToggleDictation,
  onToggle3DExplainer,
  onStartBuiltInLesson,
  onStartTopicLesson,
  onExplainCurrentScreen,
  onSubmitPrompt,
  onWalkNextStep,
  onToggleListening,
  onToggleFollowCursor,
  onStartPinPick,
  onCancelPinPick,
  onSelectPinColor,
  onActivatePin,
  onUpdatePinTarget,
  onRemovePin,
  onClearAllPins,
  onToggleScreenShare,
  onShareRealScreen,
  onToggleRecording,
  onUploadScreenImage,
  onClearSnapshot,
  onNewNotepad,
  onInterrupt,
  onSelectProfile,
  onUpdateProfiles,
  onSaveSafety,
  onSaveWakeShortcut,
  onOpenFullSettings,
  onOpenFullAgents,
  onGmailChanged,
  onSpawnQuickAgent,
  onRerunAgent,
  onFocusAgentNotepad,
  onBoundsChange,
}: TopClickyIslandProps) {
  const containerRef = useRef<HTMLDivElement>(null);
  const fileInputRef = useRef<HTMLInputElement>(null);
  const [expanded, setExpanded] = useState(false);
  const [tab, setTab] = useState<IslandTab>('ask');
  const [input, setInput] = useState('');

  // Teaching quick controls
  const [teachTopicInput, setTeachTopicInput] = useState('');
  const [teachLevelInput, setTeachLevelInput] = useState<TeachingLevel>('guided');

  // Inline Agent quick controls
  const [agentGoal, setAgentGoal] = useState('');
  const [agentConnector, setAgentConnector] = useState<AgentConnectorKind>('general');
  const [connectorBusy, setConnectorBusy] = useState(false);
  const [connectorError, setConnectorError] = useState<string | null>(null);

  // Auto-hide when sharing a live screen; remain cleanly reachable on first-run sandbox or active lessons
  const [hovered, setHovered] = useState(false);
  const leaveTimerRef = useRef<number | null>(null);

  // Inline Settings quick controls
  const [scanningLocal, setScanningLocal] = useState(false);
  const [localServers, setLocalServers] = useState<DiscoveredServer[]>([]);
  const [refreshingModels, setRefreshingModels] = useState(false);

  const activeProfile = profiles.find((p) => p.id === activeProfileId) ?? profiles[0];
  const isActivated = listening || dictating || thinking;
  const isRevealed =
    hovered ||
    expanded ||
    isActivated ||
    pinPicking ||
    recording ||
    explainerOpen ||
    Boolean(activeLesson?.active);

  useEffect(() => {
    if (transcript && listening) setInput(transcript);
  }, [transcript, listening]);

  useEffect(() => {
    const clearLeaveTimer = () => {
      if (leaveTimerRef.current) {
        window.clearTimeout(leaveTimerRef.current);
        leaveTimerRef.current = null;
      }
    };

    const onWindowMouseMove = (e: MouseEvent) => {
      const centerX = window.innerWidth / 2;
      const inTopZone = e.clientY <= 44 && Math.abs(e.clientX - centerX) <= 190;
      if (inTopZone) {
        clearLeaveTimer();
        setHovered(true);
      } else if (!containerRef.current?.matches(':hover')) {
        if (!leaveTimerRef.current) {
          leaveTimerRef.current = window.setTimeout(() => {
            setHovered(false);
            leaveTimerRef.current = null;
          }, 160);
        }
      }
    };

    window.addEventListener('mousemove', onWindowMouseMove, { passive: true });
    return () => {
      clearLeaveTimer();
      window.removeEventListener('mousemove', onWindowMouseMove);
    };
  }, []);

  const onBoundsChangeRef = useRef(onBoundsChange);
  onBoundsChangeRef.current = onBoundsChange;

  useEffect(() => {
    const el = containerRef.current;
    if (!el) return;
    const report = () => {
      if (!isRevealed) {
        const w = 280;
        onBoundsChangeRef.current({
          x: Math.max(0, Math.round(window.innerWidth / 2 - w / 2)),
          y: 0,
          w,
          h: 18, // easy-to-hit hot strip while collapsed
        });
        return;
      }
      const r = el.getBoundingClientRect();
      onBoundsChangeRef.current({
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
    // Re-measure once open/close animations settle; ResizeObserver misses transform changes.
    el.addEventListener('transitionend', report);
    const settle = window.setTimeout(report, 350);
    return () => {
      window.clearTimeout(settle);
      el.removeEventListener('transitionend', report);
      obs.disconnect();
      window.removeEventListener('resize', report);
    };
  }, [expanded, tab, assistantReply, agents.length, pinnedTargets, pinPicking, isRevealed, explainerOpen]);

  const handlePromptSubmit = (e: React.FormEvent) => {
    e.preventDefault();
    const text = input.trim();
    if (!text) return;
    setInput('');
    onSubmitPrompt(text);
  };

  const handleScanLocal = async () => {
    setScanningLocal(true);
    try {
      const servers = await probeLocalServers();
      setLocalServers(servers.filter((s) => s.reachable));
    } finally {
      setScanningLocal(false);
    }
  };

  const handleRefreshModels = async () => {
    if (!activeProfile) return;
    setRefreshingModels(true);
    try {
      const models = await fetchModelsForProfile(activeProfile);
      const nextModel =
        models.length > 0 && !models.includes(activeProfile.selectedModel)
          ? models[0]
          : activeProfile.selectedModel;
      const updated = profiles.map((p) =>
        p.id === activeProfile.id
          ? { ...p, availableModels: models, selectedModel: nextModel }
          : p
      );
      onUpdateProfiles(updated, activeProfile.id);
    } catch {
      // handled in full modal if needed
    } finally {
      setRefreshingModels(false);
    }
  };

  const statusText = thinking
    ? 'Thinking'
    : dictating
    ? 'Dictating'
    : listening
    ? 'Listening'
    : pinPicking
    ? 'Pick Pin'
    : recording
    ? formatDuration(recordingSeconds)
    : pinnedTargets.length > 1
    ? `Pinned (${pinnedTargets.length})`
    : pinnedTargets.length === 1
    ? 'Pinned'
    : 'Clicky';

  return (
    <div
      ref={containerRef}
      onMouseEnter={() => {
        if (leaveTimerRef.current) {
          window.clearTimeout(leaveTimerRef.current);
          leaveTimerRef.current = null;
        }
        setHovered(true);
      }}
      onMouseLeave={() => {
        if (leaveTimerRef.current) window.clearTimeout(leaveTimerRef.current);
        leaveTimerRef.current = window.setTimeout(() => {
          setHovered(false);
          leaveTimerRef.current = null;
        }, 180);
      }}
      className="fixed top-0 left-1/2 z-50 flex min-h-[14px] min-w-[240px] -translate-x-1/2 flex-col items-center px-6 pt-2 pb-2"
    >
      {/* Subtle Top-Edge Notch Indicator when auto-hidden */}
      {!isRevealed && (
        <div
          aria-hidden="true"
          className="pointer-events-none h-1 w-14 rounded-full bg-white/25 transition-opacity"
        />
      )}

      {/* Top Tiny Box / Dynamic Island Pill */}
      <div
        className={`flex h-8 items-center gap-2 rounded-full border border-white/15 bg-neutral-950/95 px-2.5 text-xs text-slate-100 shadow-[0_8px_28px_rgba(0,0,0,0.55)] backdrop-blur-xl transition-all duration-200 ${
          isRevealed
            ? 'translate-y-0 opacity-100 pointer-events-auto'
            : '-translate-y-3 opacity-0 pointer-events-none'
        }`}
      >
        <button
          type="button"
          onClick={() => setExpanded((v) => !v)}
          className="flex items-center gap-2 rounded-full px-1 py-0.5 text-left transition-colors hover:bg-white/5 whitespace-nowrap shrink-0"
          title="Open Clicky Dropdown (Ask, Screen, Agents, Settings)"
        >
          <svg width="14" height="14" viewBox="0 0 24 24" fill="none" aria-hidden="true">
            <path
              d="M4.6 2.8L17.6 14.1C18.4 14.8 17.9 16 16.8 16L11 15.8L6.4 19.8C5.6 20.5 4.4 19.9 4.4 18.8L4.6 2.8Z"
              fill="#FF3B30"
            />
          </svg>
          <span className="font-display text-xs font-semibold tracking-tight text-white tabular-nums">
            {statusText}
          </span>

          {/* Crisp vertical equalizer bars when voice/thinking is active */}
          {isActivated && (
            <span className="ml-0.5 flex h-3.5 items-center gap-[2px]" aria-hidden="true">
              {[0.45, 0.9, 0.6, 1].map((peak, i) => (
                <motion.span
                  key={i}
                  animate={{ scaleY: [0.35, peak, 0.35] }}
                  transition={{
                    duration: 0.65,
                    repeat: Infinity,
                    delay: i * 0.1,
                    ease: 'easeInOut',
                  }}
                  className={`h-3 w-[2px] rounded-sm ${
                    dictating ? 'bg-emerald-400' : 'bg-rose-500'
                  }`}
                />
              ))}
            </span>
          )}
        </button>

        <span className="h-3.5 w-px bg-white/12" aria-hidden="true" />

        <button
          type="button"
          onClick={onToggleListening}
          title={`Hold or tap to talk (${wakeShortcut})`}
          className={`flex h-6 w-6 items-center justify-center rounded-full transition-colors ${
            listening && !dictating
              ? 'bg-rose-600 text-white'
              : 'text-slate-300 hover:bg-white/10 hover:text-white'
          }`}
        >
          {listening && !dictating ? <Mic className="h-3 w-3" /> : <MicOff className="h-3 w-3" />}
        </button>

        {onToggleDictation && (
          <button
            type="button"
            onClick={onToggleDictation}
            title="One-Key Voice Dictation into Focused Input (Alt+D)"
            className={`flex h-6 w-6 items-center justify-center rounded-full transition-colors ${
              dictating
                ? 'bg-emerald-600 text-white'
                : 'text-slate-300 hover:bg-white/10 hover:text-white'
            }`}
          >
            <Keyboard className="h-3 w-3" />
          </button>
        )}

        {onToggle3DExplainer && (
          <button
            type="button"
            onClick={onToggle3DExplainer}
            title="Interactive 3D Visual Explainer (Alt+3)"
            className={`flex h-6 w-6 items-center justify-center rounded-full transition-colors ${
              explainerOpen
                ? 'bg-sky-500/25 text-sky-300'
                : 'text-slate-300 hover:bg-white/10 hover:text-white'
            }`}
          >
            <Box className="h-3 w-3" />
          </button>
        )}

        <button
          type="button"
          onClick={() => {
            if (pinPicking) onCancelPinPick();
            else {
              setExpanded(false);
              onStartPinPick();
            }
          }}
          title={
            pinPicking
              ? 'Cancel pin selection (Esc)'
              : pinnedTargets.length > 0
              ? 'Pin another screen element (Alt+P)'
              : 'Pin Clicky to a screen element (Alt+P)'
          }
          className={`flex h-6 w-6 items-center justify-center rounded-full transition-colors ${
            pinPicking
              ? 'bg-rose-600 text-white'
              : pinnedTargets.length > 0
              ? 'bg-rose-500/20 text-rose-300 hover:bg-rose-500/35'
              : 'text-slate-300 hover:bg-white/10 hover:text-white'
          }`}
        >
          {pinPicking ? <X className="h-3 w-3" /> : <Pin className="h-3 w-3" />}
        </button>

        {pinnedTargets.length > 0 && !pinPicking && (
          <button
            type="button"
            onClick={onClearAllPins}
            title="Unpin all pinned elements"
            className="flex h-6 w-6 items-center justify-center rounded-full text-slate-300 transition-colors hover:bg-white/10 hover:text-white"
          >
            <PinOff className="h-3 w-3" />
          </button>
        )}

        {!isTauri && (
          <button
            type="button"
            onClick={onShareRealScreen}
            title={hasLiveStream ? 'Stop Device Screen Share' : 'Share Device Screen'}
            className={`flex h-6 w-6 items-center justify-center rounded-full transition-colors ${
              hasLiveStream
                ? 'bg-emerald-600/25 text-emerald-300'
                : 'text-slate-300 hover:bg-white/10 hover:text-white'
            }`}
          >
            {hasLiveStream ? <MonitorOff className="h-3 w-3" /> : <MonitorUp className="h-3 w-3" />}
          </button>
        )}

        <button
          type="button"
          onClick={() => {
            setTab('teach');
            setExpanded((prev) => (prev && tab === 'teach' ? false : true));
          }}
          title="Screen Assistance & Teaching"
          className={`flex h-6 w-6 items-center justify-center rounded-full transition-colors ${
            expanded && tab === 'teach'
              ? 'bg-blue-500/25 text-blue-300'
              : activeLesson?.active
              ? 'bg-blue-500/15 text-blue-300 hover:bg-blue-500/25'
              : 'text-slate-300 hover:bg-white/10 hover:text-white'
          }`}
        >
          <GraduationCap className="h-3 w-3" />
        </button>

        <button
          type="button"
          onClick={() => {
            setTab('agents');
            setExpanded((prev) => (prev && tab === 'agents' ? false : true));
          }}
          title="Agents & Connected Apps"
          className={`flex h-6 w-6 items-center justify-center rounded-full transition-colors ${
            expanded && tab === 'agents'
              ? 'bg-white/15 text-white'
              : 'text-slate-300 hover:bg-white/10 hover:text-white'
          }`}
        >
          <Bot className="h-3 w-3" />
        </button>

        <button
          type="button"
          onClick={() => {
            setTab('settings');
            setExpanded((prev) => (prev && tab === 'settings' ? false : true));
          }}
          title="Clicky Settings & Providers"
          className={`flex h-6 w-6 items-center justify-center rounded-full transition-colors ${
            expanded && tab === 'settings'
              ? 'bg-white/15 text-white'
              : 'text-slate-300 hover:bg-white/10 hover:text-white'
          }`}
        >
          <Settings className="h-3 w-3" />
        </button>

        <button
          type="button"
          onClick={() => setExpanded((v) => !v)}
          aria-label={expanded ? 'Collapse Clicky box' : 'Expand Clicky box'}
          className="flex h-6 w-6 items-center justify-center rounded-full text-slate-400 hover:bg-white/10 hover:text-white"
        >
          {expanded ? <ChevronUp className="h-3.5 w-3.5" /> : <ChevronDown className="h-3.5 w-3.5" />}
        </button>
      </div>

      {/* Expandable Compact Dropdown Box Directly Under Top Pill */}
      {expanded && (
        <div className="mt-2 w-[min(460px,94vw)] overflow-hidden rounded-2xl border border-white/12 bg-neutral-950/96 text-slate-100 shadow-2xl backdrop-blur-xl">
          <div className="flex items-center justify-between border-b border-white/10 px-3 py-2">
            <div className="flex items-center gap-1 rounded-lg bg-white/5 p-0.5 text-xs">
              {(
                [
                  { id: 'ask', label: 'Ask & Screen' },
                  { id: 'teach', label: 'Teach' },
                  { id: 'agents', label: `Agents (${agents.length})` },
                  { id: 'settings', label: 'Settings' },
                ] as const
              ).map((item) => (
                <button
                  key={item.id}
                  type="button"
                  onClick={() => setTab(item.id)}
                  className={`rounded-md px-2.5 py-1 font-medium transition-colors whitespace-nowrap shrink-0 ${
                    tab === item.id
                      ? 'bg-white/15 text-white'
                      : 'text-slate-400 hover:text-white'
                  }`}
                >
                  {item.label}
                </button>
              ))}
            </div>

            {isActivated && (
              <button
                type="button"
                onClick={onInterrupt}
                className="inline-flex items-center gap-1 rounded-md border border-rose-500/40 bg-rose-500/15 px-2 py-1 text-[11px] font-medium text-rose-300 hover:bg-rose-500/25 whitespace-nowrap shrink-0"
              >
                <Square className="h-2.5 w-2.5 fill-current" />
                <span>Esc</span>
              </button>
            )}
          </div>

          {/* TAB 1: ASK & SCREEN */}
          {tab === 'ask' && (
            <div className="space-y-3 p-3.5">
              <form onSubmit={handlePromptSubmit} className="flex items-center gap-2">
                <input
                  type="text"
                  value={input}
                  onChange={(e) => setInput(e.target.value)}
                  placeholder={
                    listening
                      ? 'Listening... tell Clicky what to do on screen'
                      : 'Ask Clicky to explain, point, click, or spawn an agent...'
                  }
                  className="min-w-0 flex-1 rounded-lg border border-white/10 bg-white/5 px-3 py-2 text-xs text-white placeholder-slate-400 focus:border-rose-500/60 focus:outline-none"
                />
                <button
                  type="submit"
                  disabled={!input.trim() || thinking}
                  className="inline-flex h-8 items-center gap-1.5 rounded-lg bg-rose-600 px-3 text-xs font-medium text-white transition-colors hover:bg-rose-500 disabled:opacity-40 whitespace-nowrap shrink-0"
                >
                  <Send className="h-3 w-3" />
                  <span>Send</span>
                </button>
              </form>

              {listening && (
                <div className="flex items-center justify-between rounded-lg border border-rose-500/25 bg-rose-500/10 px-3 py-1.5 text-[11px] text-rose-200">
                  <span>Voice active ({wakeShortcut})</span>
                  <div className="flex h-4 items-center gap-0.5" aria-hidden="true">
                    {[0.4, 0.8, 1, 0.7, 0.45].map((m, idx) => (
                      <span
                        key={idx}
                        style={{ height: `${Math.max(3, Math.round((0.2 + micLevel * m) * 14))}px` }}
                        className="w-1 rounded-full bg-rose-400 transition-[height] duration-75"
                      />
                    ))}
                  </div>
                </div>
              )}

              <div className="flex flex-wrap items-center gap-1.5">
                <button
                  type="button"
                  onClick={onWalkNextStep}
                  disabled={thinking}
                  className="inline-flex items-center gap-1.5 rounded-lg border border-white/10 bg-white/6 px-2.5 py-1.5 text-[11px] font-medium text-slate-100 hover:bg-white/12 disabled:opacity-40 whitespace-nowrap"
                >
                  <Compass className="h-3 w-3 text-rose-400" />
                  <span>Walk Next Step</span>
                </button>

                <button
                  type="button"
                  onClick={onToggleFollowCursor}
                  className={`inline-flex items-center gap-1.5 rounded-lg border px-2.5 py-1.5 text-[11px] font-medium transition-colors whitespace-nowrap ${
                    followCursor
                      ? 'border-rose-500/40 bg-rose-500/15 text-rose-200'
                      : 'border-white/10 bg-white/5 text-slate-300 hover:text-white'
                  }`}
                >
                  <MousePointerClick className="h-3 w-3" />
                  <span>{followCursor ? 'Cursor Coexisting' : 'Cursor Hidden'}</span>
                </button>

                <button
                  type="button"
                  onClick={() => {
                    if (pinPicking) {
                      onCancelPinPick();
                    } else {
                      setExpanded(false);
                      onStartPinPick();
                    }
                  }}
                  title="Click any search bar or button on screen to anchor Clicky (Alt+P)"
                  className={`inline-flex items-center gap-1.5 rounded-lg border px-2.5 py-1.5 text-[11px] font-medium transition-colors whitespace-nowrap ${
                    pinPicking
                      ? 'border-rose-500 bg-rose-600 text-white'
                      : pinnedTargets.length > 0
                      ? 'border-rose-500/40 bg-rose-500/15 text-rose-200 hover:bg-rose-500/25'
                      : 'border-white/10 bg-white/5 text-slate-300 hover:text-white'
                  }`}
                >
                  <Pin className="h-3 w-3" />
                  <span>
                    {pinPicking
                      ? 'Cancel Pin'
                      : pinnedTargets.length > 0
                      ? 'Add Pin'
                      : 'Pin Element'}
                  </span>
                </button>

                {!isTauri && (
                  <>
                    <button
                      type="button"
                      onClick={onShareRealScreen}
                      className={`inline-flex items-center gap-1.5 rounded-lg border px-2.5 py-1.5 text-[11px] font-medium transition-colors whitespace-nowrap ${
                        hasLiveStream
                          ? 'border-emerald-500/40 bg-emerald-500/15 text-emerald-200'
                          : 'border-white/10 bg-white/5 text-slate-300 hover:text-white'
                      }`}
                    >
                      {hasLiveStream ? (
                        <MonitorOff className="h-3 w-3" />
                      ) : (
                        <MonitorUp className="h-3 w-3" />
                      )}
                      <span>{hasLiveStream ? 'Stop Share' : 'Share Screen'}</span>
                    </button>

                    {hasLiveStream && (
                      <button
                        type="button"
                        onClick={onToggleRecording}
                        className={`inline-flex items-center gap-1.5 rounded-lg border px-2.5 py-1.5 text-[11px] font-medium transition-colors whitespace-nowrap ${
                          recording
                            ? 'border-rose-500 bg-rose-600 text-white'
                            : 'border-white/10 bg-white/5 text-slate-300 hover:text-white'
                        }`}
                      >
                        {recording ? (
                          <>
                            <Square className="h-2.5 w-2.5 fill-current" />
                            <span className="font-mono tabular-nums">
                              Stop ({formatDuration(recordingSeconds)})
                            </span>
                          </>
                        ) : (
                          <>
                            <CircleDot className="h-3 w-3 text-rose-400" />
                            <span>Record .webm</span>
                          </>
                        )}
                      </button>
                    )}

                    {recordedWebmUrl && !recording && (
                      <a
                        href={recordedWebmUrl}
                        download={`heyclicky-screen-${Date.now()}.webm`}
                        className="inline-flex items-center gap-1.5 rounded-lg border border-blue-500/40 bg-blue-600/20 px-2.5 py-1.5 text-[11px] font-medium text-blue-200 hover:bg-blue-600/30 whitespace-nowrap"
                      >
                        <Download className="h-3 w-3" />
                        <span>Save Video</span>
                      </a>
                    )}

                    <input
                      ref={fileInputRef}
                      type="file"
                      accept="image/*"
                      className="hidden"
                      onChange={(e) => {
                        const f = e.target.files?.[0];
                        if (f) onUploadScreenImage(f);
                        e.target.value = '';
                      }}
                    />
                    <button
                      type="button"
                      onClick={() => fileInputRef.current?.click()}
                      className="inline-flex items-center gap-1.5 rounded-lg border border-white/10 bg-white/5 px-2.5 py-1.5 text-[11px] font-medium text-slate-300 hover:text-white whitespace-nowrap"
                    >
                      <ImagePlus className="h-3 w-3" />
                      <span>Upload Frame</span>
                    </button>

                    {hasSnapshot && (
                      <button
                        type="button"
                        onClick={onClearSnapshot}
                        className="inline-flex items-center gap-1 rounded-lg border border-white/10 bg-white/5 px-2 py-1.5 text-[11px] text-slate-300 hover:text-white whitespace-nowrap"
                      >
                        <Trash2 className="h-3 w-3" />
                        <span>Clear Frame</span>
                      </button>
                    )}
                  </>
                )}

                <button
                  type="button"
                  onClick={onToggleScreenShare}
                  className={`inline-flex items-center gap-1.5 rounded-lg border px-2.5 py-1.5 text-[11px] font-medium transition-colors whitespace-nowrap ${
                    screenShareEnabled
                      ? 'border-emerald-500/30 bg-emerald-500/10 text-emerald-200'
                      : 'border-white/10 bg-white/5 text-slate-400'
                  }`}
                >
                  {screenShareEnabled ? <Eye className="h-3 w-3" /> : <EyeOff className="h-3 w-3" />}
                  <span>{screenShareEnabled ? 'Vision On' : 'Vision Off'}</span>
                </button>

                <button
                  type="button"
                  onClick={onNewNotepad}
                  className="inline-flex items-center gap-1.5 rounded-lg border border-white/10 bg-white/5 px-2.5 py-1.5 text-[11px] font-medium text-slate-200 hover:bg-white/10 whitespace-nowrap"
                >
                  <StickyNote className="h-3 w-3" />
                  <span>Notepad</span>
                </button>
              </div>

              {/* Pin Category & Color Selector */}
              <div className="rounded-xl border border-white/10 bg-white/4 px-2.5 py-2">
                <div className="mb-1.5 flex items-center justify-between text-[11px] text-slate-400">
                  <span>Pin Category &amp; Color</span>
                  {pinnedTargets.length > 0 && (
                    <button
                      type="button"
                      onClick={onClearAllPins}
                      className="text-[11px] text-slate-400 hover:text-white whitespace-nowrap shrink-0"
                    >
                      Unpin All ({pinnedTargets.length})
                    </button>
                  )}
                </div>
                <div className="flex flex-wrap items-center gap-1.5">
                  {PIN_COLOR_LIST.map((preset) => {
                    const selected = selectedPinColor === preset.key;
                    return (
                      <button
                        key={preset.key}
                        type="button"
                        onClick={() => onSelectPinColor(preset.key)}
                        className={`inline-flex items-center gap-1.5 rounded-lg border px-2 py-1 text-[11px] font-medium transition-colors whitespace-nowrap ${
                          selected
                            ? preset.badgeClass
                            : 'border-white/10 bg-white/4 text-slate-300 hover:bg-white/10 hover:text-white'
                        }`}
                      >
                        <span className={`h-2 w-2 rounded-full ${preset.dotClass}`} aria-hidden="true" />
                        <span>{preset.shortLabel}</span>
                      </button>
                    );
                  })}
                </div>
              </div>

              {pinnedTargets.length > 0 && (
                <div className="max-h-40 space-y-1.5 overflow-y-auto scrollbar-hud">
                  {pinnedTargets.map((pin) => {
                    const preset = PIN_COLOR_PRESETS[pin.color] ?? PIN_COLOR_PRESETS.rose;
                    const isAnchored = activePinId === pin.id;
                    return (
                      <div
                        key={pin.id}
                        className={`space-y-1.5 rounded-xl border px-2.5 py-2 ${
                          isAnchored
                            ? `${preset.borderClass} ${preset.bgClass}`
                            : 'border-white/10 bg-white/4'
                        }`}
                      >
                        <div className="flex items-center gap-1.5">
                          <Pin className={`h-3 w-3 shrink-0 ${preset.iconClass}`} />
                          <input
                            type="text"
                            value={pin.label}
                            onChange={(e) => onUpdatePinTarget(pin.id, { label: e.target.value })}
                            placeholder="Pinned element label"
                            className="min-w-0 flex-1 rounded-md border border-white/10 bg-black/40 px-2 py-1 text-[11px] font-medium text-white focus:border-white/30 focus:outline-none"
                          />
                          <span className="font-mono text-[10px] text-slate-300 tabular-nums shrink-0">
                            ({Math.round(pin.point.x)}, {Math.round(pin.point.y)})
                          </span>
                        </div>

                        <div className="flex items-center justify-between gap-2">
                          <div className="flex items-center gap-1">
                            {PIN_COLOR_LIST.map((opt) => (
                              <button
                                key={opt.key}
                                type="button"
                                onClick={() => onUpdatePinTarget(pin.id, { color: opt.key })}
                                title={opt.name}
                                aria-label={`Set pin color to ${opt.name}`}
                                className={`flex h-4 w-4 items-center justify-center rounded-full border transition-transform ${
                                  pin.color === opt.key
                                    ? 'scale-110 border-white'
                                    : 'border-white/20 opacity-75 hover:opacity-100'
                                }`}
                              >
                                <span className={`h-2.5 w-2.5 rounded-full ${opt.dotClass}`} />
                              </button>
                            ))}
                          </div>

                          <div className="flex items-center gap-1.5">
                            {!isAnchored ? (
                              <button
                                type="button"
                                onClick={() => onActivatePin(pin.id)}
                                className="rounded-md border border-white/12 bg-white/8 px-2 py-0.5 text-[10px] font-medium text-slate-200 hover:bg-white/15 whitespace-nowrap shrink-0"
                              >
                                Anchor
                              </button>
                            ) : (
                              <span className="text-[10px] font-medium text-slate-200 whitespace-nowrap shrink-0">
                                Anchored
                              </span>
                            )}
                            <button
                              type="button"
                              onClick={() => onRemovePin(pin.id)}
                              title="Remove pin"
                              className="inline-flex h-5 w-5 items-center justify-center rounded-md border border-white/10 bg-white/5 text-slate-300 hover:bg-white/15 hover:text-white"
                            >
                              <X className="h-3 w-3" />
                            </button>
                          </div>
                        </div>
                      </div>
                    );
                  })}
                </div>
              )}

              {assistantReply && (
                <div className="max-h-28 overflow-y-auto scrollbar-hud rounded-xl border border-white/8 bg-black/45 px-3 py-2 text-xs leading-relaxed text-slate-200">
                  {assistantReply}
                </div>
              )}
            </div>
          )}

          {/* TAB 2: SCREEN ASSISTANCE & TEACHING */}
          {tab === 'teach' && (
            <div className="max-h-[420px] space-y-3 overflow-y-auto scrollbar-hud p-3.5 text-xs">
              <div className="flex items-center justify-between gap-2 rounded-xl border border-white/10 bg-white/5 p-2.5">
                <div>
                  <div className="font-medium text-white">Coaching Mode</div>
                  <div className="text-[11px] text-slate-400">
                    {teachingMode === 'tutor'
                      ? 'Highlights & explains without clicking for you'
                      : 'Demonstrates actions & fills steps with you'}
                  </div>
                </div>
                <div className="flex items-center gap-1 rounded-lg bg-black/50 p-0.5 shrink-0">
                  <button
                    type="button"
                    onClick={() => onChangeTeachingMode('tutor')}
                    className={`rounded-md px-2 py-1 text-[11px] font-medium whitespace-nowrap ${
                      teachingMode === 'tutor'
                        ? 'bg-emerald-600/30 text-emerald-200'
                        : 'text-slate-400 hover:text-white'
                    }`}
                  >
                    Tutor Only
                  </button>
                  <button
                    type="button"
                    onClick={() => onChangeTeachingMode('copilot')}
                    className={`rounded-md px-2 py-1 text-[11px] font-medium whitespace-nowrap ${
                      teachingMode === 'copilot'
                        ? 'bg-blue-600/30 text-blue-200'
                        : 'text-slate-400 hover:text-white'
                    }`}
                  >
                    Co-Pilot
                  </button>
                </div>
              </div>

              <div className="flex flex-wrap items-center gap-1.5">
                <button
                  type="button"
                  onClick={() => {
                    setExpanded(false);
                    onExplainCurrentScreen();
                  }}
                  disabled={thinking}
                  className="inline-flex items-center gap-1.5 rounded-lg border border-white/10 bg-white/6 px-2.5 py-1.5 text-[11px] font-medium text-slate-100 hover:bg-white/12 disabled:opacity-40 whitespace-nowrap"
                >
                  <Eye className="h-3 w-3 text-blue-400" />
                  <span>Explain Screen</span>
                </button>
                <button
                  type="button"
                  onClick={() => {
                    setExpanded(false);
                    onWalkNextStep();
                  }}
                  disabled={thinking}
                  className="inline-flex items-center gap-1.5 rounded-lg border border-white/10 bg-white/6 px-2.5 py-1.5 text-[11px] font-medium text-slate-100 hover:bg-white/12 disabled:opacity-40 whitespace-nowrap"
                >
                  <Compass className="h-3 w-3 text-rose-400" />
                  <span>Walk Next Step</span>
                </button>
                <button
                  type="button"
                  onClick={() => {
                    setExpanded(false);
                    onNewNotepad();
                  }}
                  className="inline-flex items-center gap-1.5 rounded-lg border border-white/10 bg-white/6 px-2.5 py-1.5 text-[11px] font-medium text-slate-100 hover:bg-white/12 whitespace-nowrap"
                >
                  <StickyNote className="h-3 w-3 text-amber-300" />
                  <span>Study Notepad</span>
                </button>
                {onToggle3DExplainer && (
                  <button
                    type="button"
                    onClick={() => {
                      setExpanded(false);
                      onToggle3DExplainer();
                    }}
                    className="inline-flex items-center gap-1.5 rounded-lg border border-white/10 bg-white/6 px-2.5 py-1.5 text-[11px] font-medium text-slate-100 hover:bg-white/12 whitespace-nowrap"
                  >
                    <Box className="h-3 w-3 text-sky-400" />
                    <span>3D Explainer</span>
                  </button>
                )}
              </div>

              <form
                onSubmit={(e) => {
                  e.preventDefault();
                  if (!teachTopicInput.trim()) return;
                  const topic = teachTopicInput.trim();
                  setTeachTopicInput('');
                  setExpanded(false);
                  onStartTopicLesson(topic, teachLevelInput);
                }}
                className="space-y-2 rounded-xl border border-white/10 bg-white/4 p-2.5"
              >
                <div className="font-medium text-white">Teach Me a Topic or Workflow</div>
                <input
                  type="text"
                  value={teachTopicInput}
                  onChange={(e) => setTeachTopicInput(e.target.value)}
                  placeholder="e.g. Teach me what's on this screen, or Git rebase..."
                  className="w-full rounded-lg border border-white/10 bg-black/40 px-2.5 py-1.5 text-xs text-white placeholder-slate-400 focus:border-blue-500/60 focus:outline-none"
                />
                <div className="flex items-center justify-between gap-2">
                  <select
                    value={teachLevelInput}
                    onChange={(e) => setTeachLevelInput(e.target.value as TeachingLevel)}
                    className="rounded-lg border border-white/10 bg-black/40 px-2 py-1 text-[11px] text-slate-200"
                  >
                    <option value="beginner" className="bg-slate-900">Beginner</option>
                    <option value="guided" className="bg-slate-900">Guided</option>
                    <option value="concise" className="bg-slate-900">Concise</option>
                  </select>
                  <button
                    type="submit"
                    disabled={!teachTopicInput.trim() || thinking}
                    className="inline-flex items-center gap-1.5 rounded-lg bg-blue-600 px-3 py-1.5 text-[11px] font-medium text-white hover:bg-blue-500 disabled:opacity-40 whitespace-nowrap"
                  >
                    <BookOpen className="h-3 w-3" />
                    <span>Start Lesson</span>
                  </button>
                </div>
              </form>

              <div className="space-y-1.5">
                <div className="text-[11px] font-medium text-slate-400">
                  Interactive Screen Lessons
                </div>
                {BUILT_IN_LESSONS.map((item) => (
                  <button
                    key={item.id}
                    type="button"
                    onClick={() => {
                      setExpanded(false);
                      onStartBuiltInLesson(item.id);
                    }}
                    className={`flex w-full items-center justify-between gap-2 rounded-lg border px-2.5 py-2 text-left transition-colors ${
                      activeLesson?.id === item.id
                        ? 'border-blue-500/50 bg-blue-600/15'
                        : 'border-white/10 bg-white/4 hover:bg-white/10'
                    }`}
                  >
                    <div className="min-w-0">
                      <div className="truncate font-medium text-white">{item.title}</div>
                      <div className="text-[11px] text-slate-400 tabular-nums">
                        {item.steps.length} steps · {item.level}
                      </div>
                    </div>
                    <Play className="h-3 w-3 shrink-0 text-blue-400" />
                  </button>
                ))}
              </div>
            </div>
          )}

          {/* TAB 2: AGENTS & INTEGRATIONS */}
          {tab === 'agents' && (
            <div className="max-h-[420px] space-y-3 overflow-y-auto scrollbar-hud p-3.5 text-xs">
              <div className="rounded-xl border border-white/10 bg-white/5 p-2.5">
                <div className="flex items-center justify-between">
                  <span className="inline-flex items-center gap-1.5 font-medium text-white">
                    <Mail className="h-3.5 w-3.5 text-blue-400" />
                    Gmail
                  </span>
                  {gmailUserEmail && <CheckCircle2 className="h-3.5 w-3.5 text-emerald-400" />}
                </div>
                {gmailUserEmail ? (
                  <div className="mt-2 flex items-center justify-between gap-1">
                    <span className="truncate text-[11px] text-slate-300">{gmailUserEmail}</span>
                    <button
                      type="button"
                      onClick={async () => {
                        await signOutGmail();
                        onGmailChanged(null);
                      }}
                      className="text-[11px] text-slate-400 hover:text-white"
                    >
                      <LogOut className="h-3 w-3" />
                    </button>
                  </div>
                ) : (
                  <button
                    type="button"
                    disabled={connectorBusy}
                    onClick={async () => {
                      setConnectorBusy(true);
                      setConnectorError(null);
                      try {
                        const { user } = await signInWithGmail();
                        onGmailChanged(user.email || 'Connected');
                      } catch (err) {
                        setConnectorError(
                          err instanceof Error ? err.message : 'Google Sign-In failed'
                        );
                      } finally {
                        setConnectorBusy(false);
                      }
                    }}
                    className="mt-2 inline-flex w-full items-center justify-center gap-1.5 rounded-lg bg-white px-2.5 py-1 text-[11px] font-medium text-slate-950 hover:bg-slate-200"
                  >
                    <svg width="12" height="12" viewBox="0 0 48 48" aria-hidden="true">
                      <path fill="#EA4335" d="M24 9.5c3.54 0 6.71 1.22 9.21 3.6l6.85-6.85C35.9 2.38 30.47 0 24 0 14.62 0 6.51 5.38 2.56 13.22l7.98 6.19C12.43 13.72 17.74 9.5 24 9.5z" />
                      <path fill="#4285F4" d="M46.98 24.55c0-1.57-.15-3.09-.38-4.55H24v9.02h12.94c-.58 2.96-2.26 5.48-4.78 7.18l7.73 6c4.51-4.18 7.09-10.36 7.09-17.65z" />
                      <path fill="#FBBC05" d="M10.53 28.59c-.48-1.45-.76-2.99-.76-4.59s.27-3.14.76-4.59l-7.98-6.19C.92 16.46 0 20.12 0 24c0 3.88.92 7.54 2.56 10.78l7.97-6.19z" />
                      <path fill="#34A853" d="M24 48c6.48 0 11.93-2.13 15.89-5.81l-7.73-6c-2.15 1.45-4.92 2.3-8.16 2.3-6.26 0-11.57-4.22-13.47-9.91l-7.98 6.19C6.51 42.62 14.62 48 24 48z" />
                    </svg>
                    <span>Sign in with Google</span>
                  </button>
                )}
              </div>

              {connectorError && (
                <p className="rounded-lg border border-rose-500/30 bg-rose-500/10 px-2.5 py-1.5 text-[11px] text-rose-300">
                  {connectorError}
                </p>
              )}

              <div className="flex items-center justify-between gap-2 rounded-xl border border-white/10 bg-white/5 px-2.5 py-2">
                <div className="min-w-0">
                  <div className="font-medium text-white">Voice Agent Spawner</div>
                  <div className="truncate text-[11px] text-slate-400">
                    {listening
                      ? transcript || 'Say e.g. "Spawn an agent..."'
                      : 'Speak a General, Gmail, Workspace, or Web task'}
                  </div>
                </div>
                <button
                  type="button"
                  onClick={onToggleListening}
                  className={`inline-flex items-center gap-1 rounded-lg px-2.5 py-1 text-[11px] font-medium shrink-0 ${
                    listening
                      ? 'bg-rose-600 text-white'
                      : 'bg-white/12 text-slate-100 hover:bg-white/20'
                  }`}
                >
                  {listening ? <Mic className="h-3 w-3" /> : <MicOff className="h-3 w-3" />}
                  <span>{listening ? 'Stop' : 'Speak'}</span>
                </button>
              </div>

              <form
                onSubmit={(e) => {
                  e.preventDefault();
                  if (!agentGoal.trim()) return;
                  onSpawnQuickAgent(agentGoal.trim(), agentConnector);
                  setAgentGoal('');
                }}
                className="flex gap-1.5"
              >
                <select
                  value={agentConnector}
                  onChange={(e) =>
                    setAgentConnector(e.target.value as AgentConnectorKind)
                  }
                  className="rounded-lg border border-white/10 bg-white/5 px-2 py-1.5 text-xs text-slate-200"
                >
                  <option value="general" className="bg-slate-900 text-white">General AI</option>
                  <option value="gmail" className="bg-slate-900 text-white">Gmail</option>
                  <option value="workspace" className="bg-slate-900 text-white">Workspace</option>
                  <option value="web" className="bg-slate-900 text-white">Web</option>
                </select>
                <input
                  type="text"
                  value={agentGoal}
                  onChange={(e) => setAgentGoal(e.target.value)}
                  placeholder="Any task, email, research, or code..."
                  className="min-w-0 flex-1 rounded-lg border border-white/10 bg-white/5 px-2.5 py-1.5 text-xs text-white focus:outline-none"
                />
                <button
                  type="submit"
                  className="inline-flex items-center gap-1 rounded-lg bg-rose-600 px-2.5 py-1.5 text-xs font-medium text-white hover:bg-rose-500 shrink-0"
                >
                  <Play className="h-3 w-3" />
                  <span>Spawn</span>
                </button>
              </form>

              {agents.length > 0 && (
                <div className="space-y-1.5">
                  {agents.slice(0, 4).map((ag) => (
                    <div
                      key={ag.id}
                      className="flex items-center justify-between gap-2 rounded-lg border border-white/8 bg-white/4 px-2.5 py-1.5"
                    >
                      <div className="min-w-0">
                        <div className="truncate font-medium text-slate-100">{ag.name}</div>
                        <div className="truncate text-[11px] text-slate-400">{ag.goal}</div>
                      </div>
                      <div className="flex items-center gap-1.5 shrink-0">
                        {ag.notepadId && onFocusAgentNotepad && (
                          <button
                            type="button"
                            onClick={() => onFocusAgentNotepad(ag.notepadId!)}
                            title="Open agent notepad"
                            className="rounded p-1 text-amber-300 hover:bg-white/10"
                          >
                            <StickyNote className="h-3 w-3" />
                          </button>
                        )}
                        {onRerunAgent && (
                          <button
                            type="button"
                            onClick={() => onRerunAgent(ag.id)}
                            title="Re-run agent"
                            className="rounded p-1 text-slate-300 hover:bg-white/10 hover:text-white"
                          >
                            <RotateCcw className="h-3 w-3" />
                          </button>
                        )}
                        <span className="font-mono text-[11px] text-slate-300">
                          {ag.status === 'awaiting_approval' ? 'auth' : ag.status}
                        </span>
                      </div>
                    </div>
                  ))}
                </div>
              )}

              <button
                type="button"
                onClick={() => {
                  setExpanded(false);
                  onOpenFullAgents();
                }}
                className="w-full rounded-lg border border-white/10 bg-white/5 py-1.5 text-center text-[11px] font-medium text-slate-300 hover:bg-white/10 hover:text-white"
              >
                Open Full Agents & Inbox Drawer
              </button>
            </div>
          )}

          {/* TAB 3: SETTINGS VIEW */}
          {tab === 'settings' && (
            <div className="space-y-3 p-3.5 text-xs">
              <div>
                <div className="mb-1.5 flex items-center justify-between text-[11px] text-slate-400">
                  <span>Active Model Profile</span>
                  <div className="flex items-center gap-2">
                    <button
                      type="button"
                      onClick={() => void handleScanLocal()}
                      className="inline-flex items-center gap-1 text-slate-300 hover:text-white"
                    >
                      <Wifi className={`h-3 w-3 ${scanningLocal ? 'animate-pulse' : ''}`} />
                      <span>Scan Local</span>
                    </button>
                    <button
                      type="button"
                      onClick={() => void handleRefreshModels()}
                      className="inline-flex items-center gap-1 text-slate-300 hover:text-white"
                    >
                      <RefreshCw className={`h-3 w-3 ${refreshingModels ? 'animate-spin' : ''}`} />
                      <span>Models</span>
                    </button>
                  </div>
                </div>
                <div className="grid grid-cols-2 gap-2">
                  <select
                    value={activeProfileId}
                    onChange={(e) => onSelectProfile(e.target.value)}
                    className="rounded-lg border border-white/10 bg-white/5 px-2.5 py-1.5 text-xs text-white"
                  >
                    {profiles.map((p) => (
                      <option key={p.id} value={p.id} className="bg-slate-900 text-white">
                        {p.name}
                      </option>
                    ))}
                  </select>
                  {activeProfile?.availableModels.length ? (
                    <select
                      value={activeProfile.selectedModel}
                      onChange={(e) => {
                        const updated = profiles.map((p) =>
                          p.id === activeProfile.id ? { ...p, selectedModel: e.target.value } : p
                        );
                        onUpdateProfiles(updated, activeProfile.id);
                      }}
                      className="rounded-lg border border-white/10 bg-white/5 px-2.5 py-1.5 font-mono text-xs text-white"
                    >
                      {activeProfile.availableModels.map((m) => (
                        <option key={m} value={m} className="bg-slate-900 text-white">
                          {m}
                        </option>
                      ))}
                    </select>
                  ) : (
                    <input
                      type="text"
                      value={activeProfile?.selectedModel ?? ''}
                      onChange={(e) => {
                        if (!activeProfile) return;
                        const updated = profiles.map((p) =>
                          p.id === activeProfile.id ? { ...p, selectedModel: e.target.value } : p
                        );
                        onUpdateProfiles(updated, activeProfile.id);
                      }}
                      className="rounded-lg border border-white/10 bg-white/5 px-2.5 py-1.5 font-mono text-xs text-white"
                    />
                  )}
                </div>
                {activeProfile?.kind === 'gemini' && geminiStatus && (
                  <p
                    className={`mt-1.5 text-[11px] ${
                      geminiStatus.configured ? 'text-emerald-400' : 'text-amber-300'
                    }`}
                  >
                    {geminiStatus.configured
                      ? `Server Gemini ready (${activeProfile.selectedModel})`
                      : 'Set GEMINI_API_KEY in Settings > Secrets for Built-in Gemini'}
                  </p>
                )}
                {localServers.length > 0 && (
                  <div className="mt-1.5 flex flex-wrap gap-1.5">
                    {localServers.map((srv) => (
                      <span key={srv.baseUrl} className="text-[11px] text-emerald-400">
                        {srv.name} ({srv.models.length})
                      </span>
                    ))}
                  </div>
                )}
              </div>

              <div className="grid grid-cols-2 gap-2">
                <div>
                  <span className="mb-1 block text-[11px] text-slate-400">Safety Policy</span>
                  <select
                    value={safetyMode}
                    onChange={(e) => onSaveSafety(e.target.value as SafetyMode)}
                    className="w-full rounded-lg border border-white/10 bg-white/5 px-2.5 py-1.5 text-xs text-white"
                  >
                    <option value="voice_auto" className="bg-slate-900">Voice Auto</option>
                    <option value="confirm_every" className="bg-slate-900">Confirm Every</option>
                    <option value="tutor_only" className="bg-slate-900">Tutor Only</option>
                  </select>
                </div>
                <div>
                  <span className="mb-1 block text-[11px] text-slate-400">Wake Hotkey</span>
                  <select
                    value={wakeShortcut}
                    onChange={(e) => onSaveWakeShortcut(e.target.value)}
                    className="w-full rounded-lg border border-white/10 bg-white/5 px-2.5 py-1.5 font-mono text-xs text-white"
                  >
                    <option value="Alt+Space" className="bg-slate-900">Alt+Space</option>
                    <option value="Ctrl+Space" className="bg-slate-900">Ctrl+Space</option>
                    <option value="Alt+Shift+A" className="bg-slate-900">Alt+Shift+A</option>
                  </select>
                </div>
              </div>

              <button
                type="button"
                onClick={() => {
                  setExpanded(false);
                  onOpenFullSettings();
                }}
                className="inline-flex w-full items-center justify-center gap-1.5 rounded-lg border border-white/10 bg-white/5 py-1.5 text-[11px] font-medium text-slate-200 hover:bg-white/10"
              >
                <SlidersHorizontal className="h-3.5 w-3.5" />
                <span>Open Full Providers, Keys & Audio Hub</span>
              </button>
            </div>
          )}
        </div>
      )}
    </div>
  );
}
