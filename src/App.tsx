import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { AICursor } from './components/AICursor';
import { AnnotationLayer } from './components/AnnotationLayer';
import { FloatingNotepad } from './components/FloatingNotepad';
import { TopClickyIsland } from './components/TopClickyIsland';
import { ActionApprovalToast } from './components/ActionApprovalToast';
import { SettingsModal } from './components/SettingsModal';
import { AgentsIntegrationsDrawer } from './components/AgentsIntegrationsDrawer';
import {
  LiveDeviceScreenStage,
  type SandboxInteractionEvent,
} from './components/LiveDeviceScreenStage';
import { TeachingDeck } from './components/TeachingDeck';
import { Explainer3DCard } from './components/Explainer3DCard';
import {
  DEFAULT_GEMINI_PROFILE,
  DEFAULT_PROFILES,
  captureScreenContext,
  fetchGeminiStatus,
  invokeTauri,
  isTauriRuntime,
  streamAssistantChat,
  syncInteractiveRects,
} from './lib/runtimeBridge';
import { syncProfilesToNative } from './lib/nativeChat';
import { shouldCaptureEscape } from './lib/escapeScope';
import { useGuidedTask } from './lib/useGuidedTask';
import { isGuideAdvanceUtterance } from './lib/guidedTask';
import {
  OPENAI_TOOLS_SCHEMA,
  buildSystemPrompt,
  dispatchToolCall,
} from './lib/toolDispatcher';
import {
  playActivationChime,
  playCaptureShutterChime,
  playDictationChime,
  speakText,
  createSpeechStream,
  startVoiceCapture,
  stopAllSpeech,
  type VadCaptureHandle,
} from './lib/audioEngine';
import {
  cleanDictationTranscript,
  describeEditableTarget,
  injectTextIntoEditableElement,
  isEditableElement,
} from './lib/dictationInjector';
import { EXPLAINER_PRESETS, inferPresetForTopic } from './lib/explainerPresets';
import {
  findSmartNotepadPosition,
  normToPixel,
  pixelToNorm,
  type ViewportBounds,
} from './lib/coordinates';
import {
  createOrSendGmail,
  getGmailAccessToken,
  initGmailAuth,
  listRecentGmailMessages,
} from './lib/gmailAuth';
import {
  PIN_COLOR_LIST,
  PIN_COLOR_PRESETS,
  inferPinColorFromUia,
} from './lib/pinPresets';
import {
  findPinToAutoUnpin,
  type CompletedCursorTargetAction,
} from './lib/pinAutoUnpin';
import { appendLinkedStepToNotepad, rectCenterNorm } from './lib/notepadSteps';
import { parseVoiceAgentCommand } from './lib/voiceAgentParser';
import {
  advanceScheduleAfterRun,
  clearAgentHistory,
  createAgentSchedule,
  findDueSchedules,
  loadAgentHistory,
  loadAgentSchedules,
  saveAgentHistory,
  saveAgentSchedules,
} from './lib/agentStorage';
import {
  buildNotepadReviewContent,
  extractEditableApprovalDraft,
  extractFieldsFromReviewNotepad,
  serializeEditedApprovalArgs,
} from './lib/approvalDrafts';
import type { ContextualUiaAction } from './lib/uiaActions';
import {
  createFallbackLessonForTopic,
  instantiateBuiltInLesson,
  resolveDynamicStepAnnotations,
  teachingLessonToMarkdown,
} from './lib/teachingLessons';
import type {
  AgentConnectorKind,
  AgentSchedule,
  ApprovalDecision,
  ApprovalRequest,
  AudioConfig,
  CursorActivityState,
  DragGhostState,
  DrawElement,
  ExplainerPartInfo,
  ExplainerPresetId,
  ExplainerState,
  GeminiStatusInfo,
  NormalizedPoint,
  NormalizedRect,
  NotepadDocument,
  PinColorKey,
  PinnedCursorTarget,
  PixelRect,
  ProviderProfile,
  SafetyMode,
  ScheduleCadence,
  SearchResultItem,
  SpawnedAgent,
  TeachingLesson,
  TeachingLevel,
  TeachingMode,
  TeachingStep,
  UiaElementSummary,
  VoiceCaptionState,
} from './types';

const STORAGE_PROFILES_KEY = 'aethercursor_profiles_v1';
const STORAGE_ACTIVE_PROFILE_KEY = 'aethercursor_active_profile_v1';
const STORAGE_AUDIO_KEY = 'aethercursor_audio_v1';
const STORAGE_SAFETY_KEY = 'aethercursor_safety_v1';
const STORAGE_GEMINI_FALLBACK_KEY = 'aethercursor_gemini_fallback_v1';

const DEFAULT_AUDIO_CONFIG: AudioConfig = {
  sttMode: 'native',
  sttBaseUrl: 'https://api.openai.com/v1',
  sttModel: 'whisper-1',
  ttsMode: 'native',
  ttsBaseUrl: 'https://api.openai.com/v1',
  ttsModel: 'tts-1',
  ttsVoice: 'alloy',
  geminiVoice: 'Kore',
  realtimeWsEnabled: false,
};

export default function App() {
  const isTauri = isTauriRuntime();

  const [profiles, setProfiles] = useState<ProviderProfile[]>(() => {
    try {
      const raw = localStorage.getItem(STORAGE_PROFILES_KEY);
      if (raw) {
        const parsed = JSON.parse(raw) as ProviderProfile[];
        if (Array.isArray(parsed) && parsed.length > 0) {
          const hasGemini = parsed.some((p) => p.kind === 'gemini' || p.id === DEFAULT_GEMINI_PROFILE.id);
          return hasGemini ? parsed : [DEFAULT_GEMINI_PROFILE, ...parsed];
        }
      }
    } catch {
      // ignore
    }
    return DEFAULT_PROFILES;
  });

  const [activeProfileId, setActiveProfileId] = useState<string>(() => {
    const saved = localStorage.getItem(STORAGE_ACTIVE_PROFILE_KEY);
    return saved || DEFAULT_PROFILES[0].id;
  });

  const [geminiStatus, setGeminiStatus] = useState<GeminiStatusInfo>({
    configured: false,
    defaultModel: 'gemini-4-hydrogen',
    models: ['gemini-4-hydrogen', 'gemini-3.1-flash-lite'],
  });

  const [autoFallbackToGemini, setAutoFallbackToGemini] = useState<boolean>(() => {
    return localStorage.getItem(STORAGE_GEMINI_FALLBACK_KEY) !== 'false';
  });

  const [audioConfig, setAudioConfig] = useState<AudioConfig>(() => {
    try {
      const raw = localStorage.getItem(STORAGE_AUDIO_KEY);
      if (raw) return { ...DEFAULT_AUDIO_CONFIG, ...(JSON.parse(raw) as Partial<AudioConfig>) };
    } catch {
      // ignore
    }
    return DEFAULT_AUDIO_CONFIG;
  });

  const [safetyMode, setSafetyMode] = useState<SafetyMode>(() => {
    const raw = localStorage.getItem(STORAGE_SAFETY_KEY);
    if (raw === 'confirm_every' || raw === 'tutor_only' || raw === 'voice_auto') return raw;
    return 'voice_auto';
  });

  const [wakeShortcut, setWakeShortcut] = useState('Alt+Space');
  const [settingsOpen, setSettingsOpen] = useState(false);
  const [agentsDrawerOpen, setAgentsDrawerOpen] = useState(false);

  // Screen & Overlay Geometry (Native Full Screen or Letterboxed Live Video Rect)
  const [viewport, setViewport] = useState<ViewportBounds>({
    originX: 0,
    originY: 0,
    widthPx: typeof window !== 'undefined' ? window.innerWidth : 1280,
    heightPx: typeof window !== 'undefined' ? window.innerHeight : 720,
  });

  // Companion Cursor State
  const [cursorPos, setCursorPos] = useState<NormalizedPoint>({ x: 500, y: 420 });
  const [osCursorNorm, setOsCursorNorm] = useState<NormalizedPoint | null>(null);
  const [cursorLabel, setCursorLabel] = useState<string | undefined>(undefined);
  const [cursorVisible, setCursorVisible] = useState(false);
  const [followCursor, setFollowCursor] = useState(true);
  const [pinnedTargets, setPinnedTargets] = useState<PinnedCursorTarget[]>([]);
  const [activePinId, setActivePinId] = useState<string | null>(null);
  const [selectedPinColor, setSelectedPinColor] = useState<PinColorKey>('emerald');
  const [pinPicking, setPinPicking] = useState(false);
  const [cursorContextMenu, setCursorContextMenu] = useState<{
    x: number;
    y: number;
    key: number;
  } | null>(null);
  const [cursorResetSignal, setCursorResetSignal] = useState(0);
  const [cursorActivity, setCursorActivity] = useState<CursorActivityState>('following');
  const activityTimerRef = useRef<number | null>(null);
  const [targetFlash, setTargetFlash] = useState<{
    point: NormalizedPoint;
    button: string;
    key: number;
  } | null>(null);
  const [dragGhost, setDragGhost] = useState<DragGhostState | null>(null);
  const [annotations, setAnnotations] = useState<DrawElement[]>([]);
  const [hoverRegion, setHoverRegion] = useState<NormalizedRect | null>(null);

  // Floating Notepads & Hit-Test Bounds
  const [notepads, setNotepads] = useState<NotepadDocument[]>([]);
  const [notepadPickId, setNotepadPickId] = useState<string | null>(null);
  const interactiveBoundsRef = useRef<Map<string, PixelRect>>(new Map());

  // Live Device Screen Stream & WebM Recorder State
  const [liveStream, setLiveStream] = useState<MediaStream | null>(null);
  const [snapshotDataUrl, setSnapshotDataUrl] = useState<string | null>(null);
  const [recording, setRecording] = useState(false);
  const [recordingSeconds, setRecordingSeconds] = useState(0);
  const [recordedWebmUrl, setRecordedWebmUrl] = useState<string | null>(null);
  const liveVideoElRef = useRef<HTMLVideoElement | null>(null);
  const mediaRecorderRef = useRef<MediaRecorder | null>(null);
  const recChunksRef = useRef<Blob[]>([]);

  // Voice, Hold-to-Talk, Dictation & Live Cursor Caption State
  const [listening, setListening] = useState(false);
  const [dictating, setDictating] = useState(false);
  const [thinking, setThinking] = useState(false);
  const [screenShareEnabled, setScreenShareEnabled] = useState(true);
  const [micLevel, setMicLevel] = useState(0);
  const [transcript, setTranscript] = useState('');
  const [assistantReply, setAssistantReply] = useState('');
  const [voiceCaption, setVoiceCaption] = useState<VoiceCaptionState | null>(null);
  const captionFadeTimerRef = useRef<number | null>(null);
  const lastEditableElRef = useRef<HTMLElement | null>(null);
  const holdTalkRef = useRef<{
    active: boolean;
    startedAt: number;
    capturedBase64: string | null;
    latestTranscript: string;
  }>({ active: false, startedAt: 0, capturedBase64: null, latestTranscript: '' });
  const [approvalRequest, setApprovalRequest] = useState<ApprovalRequest | null>(null);

  // Interactive 3D Visual Explainer State
  const [explainerState, setExplainerState] = useState<ExplainerState>({
    id: 'explainer_primary',
    preset: 'css_box_stack',
    title: EXPLAINER_PRESETS.css_box_stack.title,
    subtitle: EXPLAINER_PRESETS.css_box_stack.subtitle,
    workflowTag: EXPLAINER_PRESETS.css_box_stack.workflowTag,
    exploded: 0,
    selectedPartId: null,
    highlightedPartId: null,
    open: false,
  });

  // Screen Assistance & Teaching State
  const [activeLesson, setActiveLesson] = useState<TeachingLesson | null>(null);
  const activeLessonRef = useRef<TeachingLesson | null>(activeLesson);
  activeLessonRef.current = activeLesson;
  const [teachingMode, setTeachingMode] = useState<TeachingMode>(() =>
    safetyMode === 'tutor_only' ? 'tutor' : 'copilot'
  );
  const [sandboxRunCount, setSandboxRunCount] = useState(0);
  const [sandboxDropped, setSandboxDropped] = useState(false);
  const lessonStartedInTurnRef = useRef(false);

  // Gmail, Persisted Agents & Recurring Schedules
  const [gmailUserEmail, setGmailUserEmail] = useState<string | null>(null);
  const [spawnedAgents, setSpawnedAgents] = useState<SpawnedAgent[]>(() => loadAgentHistory());
  const spawnedAgentsRef = useRef<SpawnedAgent[]>(spawnedAgents);
  spawnedAgentsRef.current = spawnedAgents;

  const [agentSchedules, setAgentSchedules] = useState<AgentSchedule[]>(() =>
    loadAgentSchedules()
  );
  const agentSchedulesRef = useRef<AgentSchedule[]>(agentSchedules);
  agentSchedulesRef.current = agentSchedules;

  const pendingNotepadApprovalsRef = useRef<
    Map<
      string,
      {
        toolName: string;
        originalArgsJson: string;
        notepadId: string;
        resolve: (decision: ApprovalDecision) => void;
      }
    >
  >(new Map());

  const vadRef = useRef<VadCaptureHandle | null>(null);
  const abortRef = useRef<AbortController | null>(null);
  const uiaRef = useRef<UiaElementSummary[]>([]);
  const [uiaElements, setUiaElements] = useState<UiaElementSummary[]>([]);
  const latestCursorNormRef = useRef<NormalizedPoint>(cursorPos);

  useEffect(() => {
    latestCursorNormRef.current = osCursorNorm ?? cursorPos;
  }, [cursorPos, osCursorNorm]);

  useEffect(() => {
    saveAgentHistory(spawnedAgents);
  }, [spawnedAgents]);

  useEffect(() => {
    saveAgentSchedules(agentSchedules);
  }, [agentSchedules]);

  useEffect(() => {
    void fetchGeminiStatus().then((st) => {
      setGeminiStatus(st);
    });
  }, []);

  // Track last focused editable field so Alt+D dictation targets it reliably
  useEffect(() => {
    const onFocusIn = (e: FocusEvent) => {
      const target = e.target as HTMLElement | null;
      if (isEditableElement(target)) {
        lastEditableElRef.current = target;
      }
    };
    window.addEventListener('focusin', onFocusIn, true);
    return () => window.removeEventListener('focusin', onFocusIn, true);
  }, []);

  const scheduleCaptionFade = useCallback((delayMs = 5500) => {
    if (captionFadeTimerRef.current) window.clearTimeout(captionFadeTimerRef.current);
    captionFadeTimerRef.current = window.setTimeout(() => {
      setVoiceCaption(null);
      captionFadeTimerRef.current = null;
    }, delayMs);
  }, []);

  const showLiveCaption = useCallback((patch: Partial<VoiceCaptionState> & { mode: VoiceCaptionState['mode'] }) => {
    if (captionFadeTimerRef.current) {
      window.clearTimeout(captionFadeTimerRef.current);
      captionFadeTimerRef.current = null;
    }
    setVoiceCaption((prev) => ({
      mode: patch.mode,
      userText: patch.userText ?? prev?.userText ?? '',
      assistantText: patch.assistantText ?? prev?.assistantText ?? '',
      snapshotCaptured: patch.snapshotCaptured ?? prev?.snapshotCaptured,
      dictationTargetLabel: patch.dictationTargetLabel ?? prev?.dictationTargetLabel,
      updatedAt: Date.now(),
    }));
  }, []);

  const open3DExplainer = useCallback((preset?: ExplainerPresetId, opts?: { exploded?: number; title?: string; highlightPartId?: string | null }) => {
    setExplainerState((prev) => {
      const nextPreset = preset ?? prev.preset;
      const def = EXPLAINER_PRESETS[nextPreset];
      return {
        ...prev,
        preset: nextPreset,
        title: opts?.title?.trim() || def.title,
        subtitle: def.subtitle,
        workflowTag: def.workflowTag,
        exploded: opts?.exploded ?? prev.exploded,
        highlightedPartId: opts?.highlightPartId !== undefined ? opts.highlightPartId : prev.highlightedPartId,
        open: true,
      };
    });
  }, []);

  const handleShow3DExplainerTool = useCallback(
    (args: {
      action: 'open' | 'update' | 'close';
      preset?: ExplainerPresetId;
      title?: string;
      exploded?: number;
      highlight_part?: string;
      workflow_tag?: 'coding' | 'creative' | 'productivity';
    }): string => {
      if (args.action === 'close') {
        setExplainerState((prev) => ({ ...prev, open: false }));
        return 'Closed 3D visual explainer';
      }
      const nextPreset =
        args.preset ??
        (args.workflow_tag === 'creative'
          ? 'blender_lighting_rig'
          : args.workflow_tag === 'productivity'
          ? 'email_workflow_pipeline'
          : 'css_box_stack');
      open3DExplainer(nextPreset, {
        title: args.title,
        exploded: args.exploded,
        highlightPartId: args.highlight_part ?? null,
      });
      return `Opened 3D visual explainer (${EXPLAINER_PRESETS[nextPreset].title})`;
    },
    [open3DExplainer]
  );

  const activeProfile = useMemo(
    () => profiles.find((p) => p.id === activeProfileId) ?? profiles[0],
    [profiles, activeProfileId]
  );

  const geminiFallbackProfile = useMemo(
    () => profiles.find((p) => p.kind === 'gemini') ?? DEFAULT_GEMINI_PROFILE,
    [profiles]
  );

  useEffect(() => {
    if (isTauri) {
      document.documentElement.dataset.tauri = 'true';
    } else {
      delete document.documentElement.dataset.tauri;
    }
  }, [isTauri]);

  // Native: keys go to Credential Manager, never localStorage.
  const persistProfiles = (next: ProviderProfile[], previous: ProviderProfile[]) => {
    if (!isTauri) return localStorage.setItem(STORAGE_PROFILES_KEY, JSON.stringify(next));
    syncProfilesToNative(next, previous)
      .then((saved) => localStorage.setItem(STORAGE_PROFILES_KEY, JSON.stringify(saved)))
      .catch((err) => setAssistantReply(`Saving provider failed: ${String(err)}`));
  };

  const registerInteractiveBounds = useCallback((id: string, rect: PixelRect | null) => {
    if (rect) {
      // Physical px: devicePixelRatio covers display scale and webview zoom.
      const k = window.devicePixelRatio || 1;
      interactiveBoundsRef.current.set(id, { x: Math.floor(rect.x * k), y: Math.floor(rect.y * k), w: Math.ceil(rect.w * k), h: Math.ceil(rect.h * k) });
    } else {
      interactiveBoundsRef.current.delete(id);
    }
    void syncInteractiveRects(Array.from(interactiveBoundsRef.current.values()));
  }, []);

  const handleStageUiaChange = useCallback(
    (stageElements: UiaElementSummary[]) => {
      if (isTauri) return;
      uiaRef.current = stageElements;
      setUiaElements((prev) => {
        if (prev.length === 0 && stageElements.length === 0) return prev;
        if (prev.length === stageElements.length && JSON.stringify(prev) === JSON.stringify(stageElements)) {
          return prev;
        }
        return stageElements;
      });
    },
    [isTauri]
  );

  const handleStageBoundsChange = useCallback((next: ViewportBounds) => {
    setViewport((prev) => {
      if (
        prev.originX === next.originX &&
        prev.originY === next.originY &&
        prev.widthPx === next.widthPx &&
        prev.heightPx === next.heightPx
      ) {
        return prev;
      }
      return next;
    });
  }, []);

  const handleVideoElementReady = useCallback((el: HTMLVideoElement | null) => {
    liveVideoElRef.current = el;
  }, []);

  useEffect(() => {
    if (!isTauri) return;
    if (settingsOpen || agentsDrawerOpen || approvalRequest) {
      registerInteractiveBounds('modal_fullscreen', {
        x: 0,
        y: 0,
        w: window.innerWidth,
        h: window.innerHeight,
      });
    } else {
      registerInteractiveBounds('modal_fullscreen', null);
    }
  }, [agentsDrawerOpen, approvalRequest, isTauri, registerInteractiveBounds, settingsOpen]);

  useEffect(() => {
    if (!isTauri) return;
    if (pinPicking) {
      registerInteractiveBounds('pin_picker_fullscreen', {
        x: 0,
        y: 0,
        w: window.innerWidth,
        h: window.innerHeight,
      });
    } else {
      registerInteractiveBounds('pin_picker_fullscreen', null);
    }
  }, [isTauri, pinPicking, registerInteractiveBounds]);

  useEffect(() => {
    if (!isTauri) return;
    if (notepadPickId) {
      registerInteractiveBounds('notepad_picker_fullscreen', {
        x: 0,
        y: 0,
        w: window.innerWidth,
        h: window.innerHeight,
      });
    } else {
      registerInteractiveBounds('notepad_picker_fullscreen', null);
    }
  }, [isTauri, notepadPickId, registerInteractiveBounds]);

  useEffect(() => {
    if (!isTauri) return;
    const activePin = activePinId ? pinnedTargets.find((p) => p.id === activePinId) : null;
    if (activePin) {
      const ptPx = normToPixel(activePin.point, viewport);
      registerInteractiveBounds('active_cursor_pin', {
        x: Math.max(0, Math.round(ptPx.x - 16)),
        y: Math.max(0, Math.round(ptPx.y - 16)),
        w: 140,
        h: 48,
      });
    } else {
      registerInteractiveBounds('active_cursor_pin', null);
    }
  }, [activePinId, isTauri, pinnedTargets, registerInteractiveBounds, viewport]);

  const hasPins = pinnedTargets.length > 0;
  const pinnedTargetsRef = useRef<PinnedCursorTarget[]>(pinnedTargets);
  pinnedTargetsRef.current = pinnedTargets;
  const activePinIdRef = useRef<string | null>(activePinId);
  activePinIdRef.current = activePinId;
  const cursorPosRef = useRef<NormalizedPoint>(cursorPos);
  cursorPosRef.current = cursorPos;

  const flashCursorActivity = useCallback(
    (state: CursorActivityState, durationMs = 1500) => {
      if (activityTimerRef.current) window.clearTimeout(activityTimerRef.current);
      setCursorActivity(state);
      activityTimerRef.current = window.setTimeout(() => {
        const pinsStillPresent = pinnedTargetsRef.current.length > 0;
        setCursorActivity(pinsStillPresent ? 'pinned' : followCursor ? 'following' : 'idle');
        if (!followCursor && !pinsStillPresent) setCursorLabel(undefined);
      }, durationMs);
    },
    [followCursor]
  );

  const pinCursorAtNorm = useCallback(
    (
      point: NormalizedPoint,
      label?: string,
      rect?: NormalizedRect,
      uiaElementId?: string,
      color?: PinColorKey
    ) => {
      const clamped: NormalizedPoint = {
        x: Math.max(0, Math.min(1000, point.x)),
        y: Math.max(0, Math.min(1000, point.y)),
      };

      const matchedUia = uiaRef.current.find(
        (el) =>
          clamped.x >= el.rect.x &&
          clamped.x <= el.rect.x + el.rect.w &&
          clamped.y >= el.rect.y &&
          clamped.y <= el.rect.y + el.rect.h
      );

      const resolvedColor: PinColorKey =
        color ??
        (matchedUia
          ? inferPinColorFromUia(matchedUia.controlType, label ?? matchedUia.name)
          : selectedPinColor);

      const preset = PIN_COLOR_PRESETS[resolvedColor];
      const resolvedLabel =
        (label && label.trim()) ||
        (matchedUia?.name && matchedUia.name.trim()) ||
        preset.defaultLabel;

      const target: PinnedCursorTarget = {
        id: `pin_${Date.now()}_${Math.random().toString(36).slice(2, 6)}`,
        point: clamped,
        label: resolvedLabel,
        color: resolvedColor,
        category: preset.shortLabel,
        rect: rect ?? matchedUia?.rect,
        uiaElementId: uiaElementId ?? matchedUia?.id,
        pinnedAt: Date.now(),
      };

      const nextPins = [...pinnedTargetsRef.current, target];
      pinnedTargetsRef.current = nextPins;
      activePinIdRef.current = target.id;
      cursorPosRef.current = clamped;
      setPinnedTargets(nextPins);
      setActivePinId(target.id);
      setCursorPos(clamped);
      setCursorVisible(true);
      setCursorActivity('pinned');
    },
    [selectedPinColor]
  );

  const handleRemovePin = useCallback(
    (pinId: string) => {
      const next = pinnedTargetsRef.current.filter((p) => p.id !== pinId);
      pinnedTargetsRef.current = next;
      setPinnedTargets(next);
      if (activePinIdRef.current === pinId) {
        const fallbackId = next[0]?.id ?? null;
        activePinIdRef.current = fallbackId;
        setActivePinId(fallbackId);
      }
      if (next.length === 0) {
        setCursorActivity(followCursor ? 'following' : 'idle');
      }
    },
    [followCursor]
  );

  const handleClearAllPins = useCallback(() => {
    pinnedTargetsRef.current = [];
    activePinIdRef.current = null;
    setPinnedTargets([]);
    setActivePinId(null);
    setCursorActivity(followCursor ? 'following' : 'idle');
  }, [followCursor]);

  const handleAutoUnpinForAction = useCallback(
    (action: CompletedCursorTargetAction) => {
      const matchedPin = findPinToAutoUnpin({
        pinnedTargets: pinnedTargetsRef.current,
        activePinId: activePinIdRef.current,
        cursorPos: cursorPosRef.current,
        action,
      });
      if (!matchedPin) return;

      const nextPins = pinnedTargetsRef.current.filter((p) => p.id !== matchedPin.id);
      pinnedTargetsRef.current = nextPins;
      setPinnedTargets(nextPins);

      if (activePinIdRef.current === matchedPin.id) {
        activePinIdRef.current = null;
        setActivePinId(null);
      }

      if (nextPins.length === 0) {
        setCursorActivity(followCursor ? 'following' : 'idle');
      }
    },
    [followCursor]
  );

  const handleJumpToSearch = useCallback(() => {
    const searchPin = pinnedTargets.find(
      (p) => p.color === 'blue' || /search/i.test(p.label)
    );
    if (searchPin) {
      setActivePinId(searchPin.id);
      setCursorPos(searchPin.point);
      setCursorVisible(true);
      setCursorLabel(searchPin.label);
      setTargetFlash({ point: searchPin.point, button: 'left', key: Date.now() });
      flashCursorActivity('pointing', 1400);
      return;
    }

    const uiaSearch = uiaRef.current.find(
      (el) => /search|edit|combo/i.test(el.controlType) || /search/i.test(el.name)
    );
    const pt: NormalizedPoint = uiaSearch
      ? {
          x: uiaSearch.rect.x + uiaSearch.rect.w / 2,
          y: uiaSearch.rect.y + uiaSearch.rect.h / 2,
        }
      : { x: 500, y: 80 };

    setActivePinId(null);
    setCursorPos(pt);
    setCursorVisible(true);
    setCursorLabel(uiaSearch?.name || 'Search Bar');
    setTargetFlash({ point: pt, button: 'left', key: Date.now() });
    flashCursorActivity('pointing', 1600);
  }, [flashCursorActivity, pinnedTargets]);

  const handleResetPosition = useCallback(() => {
    const centerPt: NormalizedPoint = { x: 500, y: 420 };
    setActivePinId(null);
    setDragGhost(null);
    setAnnotations([]);
    setCursorLabel(undefined);
    setTargetFlash(null);
    setCursorPos(centerPt);
    setCursorResetSignal((s) => s + 1);
    setFollowCursor(true);
    setCursorVisible(true);
    setCursorActivity('following');
  }, []);

  const handleHideCursor = useCallback(() => {
    setActivePinId(null);
    setDragGhost(null);
    setFollowCursor(false);
    setCursorVisible(false);
    setCursorLabel(undefined);
    setCursorActivity('idle');
  }, []);

  const handleStartInteractiveDrag = useCallback(
    (source: { point: NormalizedPoint; label?: string; rect?: NormalizedRect }) => {
      if (activityTimerRef.current) window.clearTimeout(activityTimerRef.current);
      setCursorVisible(true);
      setCursorPos(source.point);
      setCursorLabel(source.label || 'Grabbed Element');
      setCursorActivity('dragging');
      setTargetFlash({ point: source.point, button: 'left', key: Date.now() });
      setDragGhost({
        sourcePoint: source.point,
        elementLabel: source.label || 'Grabbed Element',
        sourceRect: source.rect,
        interactive: true,
      });
    },
    []
  );

  const handleReleaseDrag = useCallback(
    (dropPoint: NormalizedPoint) => {
      setDragGhost(null);
      setCursorPos(dropPoint);
      cursorPosRef.current = dropPoint;
      setCursorLabel(undefined);
      setTargetFlash({ point: dropPoint, button: 'left', key: Date.now() });
      const pinsStillPresent = pinnedTargetsRef.current.length > 0;
      setCursorActivity(pinsStillPresent ? 'pinned' : followCursor ? 'following' : 'idle');
    },
    [followCursor]
  );

  useEffect(() => {
    const unsubGmail = initGmailAuth(
      (user) => setGmailUserEmail(user.email || 'Connected'),
      () => setGmailUserEmail(null)
    );
    return () => {
      unsubGmail();
    };
  }, []);

  useEffect(() => {
    if (!isTauri) return;
    const onResize = () => {
      setViewport({
        originX: 0,
        originY: 0,
        widthPx: window.innerWidth,
        heightPx: window.innerHeight,
      });
    };
    window.addEventListener('resize', onResize);
    return () => window.removeEventListener('resize', onResize);
  }, [isTauri]);

  // Support pasting a screenshot (Ctrl+V) straight into live screen context
  useEffect(() => {
    const onPaste = (e: ClipboardEvent) => {
      const item = Array.from(e.clipboardData?.items ?? []).find((it) =>
        it.type.startsWith('image/')
      );
      if (!item) return;
      const file = item.getAsFile();
      if (!file) return;
      const reader = new FileReader();
      reader.onload = () => {
        if (typeof reader.result === 'string') {
          setSnapshotDataUrl(reader.result);
          setScreenShareEnabled(true);
        }
      };
      reader.readAsDataURL(file);
    };
    window.addEventListener('paste', onPaste);
    return () => window.removeEventListener('paste', onPaste);
  }, []);

  // Recording duration ticker
  useEffect(() => {
    if (!recording) {
      setRecordingSeconds(0);
      return;
    }
    const id = window.setInterval(() => setRecordingSeconds((s) => s + 1), 1000);
    return () => window.clearInterval(id);
  }, [recording]);

  // Clean up recorded object URLs & active stream on unmount
  useEffect(() => {
    return () => {
      if (recordedWebmUrl) URL.revokeObjectURL(recordedWebmUrl);
    };
  }, [recordedWebmUrl]);

  const stopScreenShare = useCallback(() => {
    if (mediaRecorderRef.current && mediaRecorderRef.current.state !== 'inactive') {
      mediaRecorderRef.current.stop();
    }
    setRecording(false);
    setLiveStream((prev) => {
      prev?.getTracks().forEach((t) => t.stop());
      return null;
    });
  }, []);

  const startScreenShare = useCallback(async () => {
    try {
      const stream = await navigator.mediaDevices.getDisplayMedia({
        video: { frameRate: 15 },
        audio: false,
      });
      const [videoTrack] = stream.getVideoTracks();
      if (videoTrack) {
        videoTrack.onended = () => {
          if (mediaRecorderRef.current && mediaRecorderRef.current.state !== 'inactive') {
            mediaRecorderRef.current.stop();
          }
          setRecording(false);
          setLiveStream(null);
        };
      }
      setSnapshotDataUrl(null);
      setLiveStream((prev) => {
        prev?.getTracks().forEach((t) => t.stop());
        return stream;
      });
      setScreenShareEnabled(true);
    } catch (err) {
      setAssistantReply(
        err instanceof Error
          ? `Screen share unavailable: ${err.message}. You can upload an image or paste with Ctrl+V.`
          : 'Screen share cancelled.'
      );
    }
  }, []);

  const toggleRecording = useCallback(() => {
    if (!liveStream) return;
    if (recording && mediaRecorderRef.current) {
      mediaRecorderRef.current.stop();
      setRecording(false);
      return;
    }

    try {
      const mimeType = MediaRecorder.isTypeSupported('video/webm;codecs=vp9')
        ? 'video/webm;codecs=vp9'
        : 'video/webm';
      const recorder = new MediaRecorder(liveStream, { mimeType });
      recChunksRef.current = [];
      recorder.ondataavailable = (ev) => {
        if (ev.data.size > 0) recChunksRef.current.push(ev.data);
      };
      recorder.onstop = () => {
        const blob = new Blob(recChunksRef.current, { type: 'video/webm' });
        const url = URL.createObjectURL(blob);
        setRecordedWebmUrl((prev) => {
          if (prev) URL.revokeObjectURL(prev);
          return url;
        });
      };
      recorder.start(500);
      mediaRecorderRef.current = recorder;
      setRecording(true);
    } catch (err) {
      setAssistantReply(
        err instanceof Error ? `Recording error: ${err.message}` : 'Unable to start WebM recorder.'
      );
    }
  }, [liveStream, recording]);

  const handleUploadScreenImage = (file: File) => {
    const reader = new FileReader();
    reader.onload = () => {
      if (typeof reader.result === 'string') {
        stopScreenShare();
        setSnapshotDataUrl(reader.result);
        setScreenShareEnabled(true);
      }
    };
    reader.readAsDataURL(file);
  };

  const requestApproval = useCallback(
    (req: Omit<ApprovalRequest, 'id' | 'resolve'>): Promise<ApprovalDecision> => {
      const approvalId = `appr_${Date.now()}_${Math.random().toString(36).slice(2, 6)}`;
      const extracted =
        req.editableKind && req.draftFields
          ? { editableKind: req.editableKind, draftFields: req.draftFields }
          : extractEditableApprovalDraft(req.toolName, req.argsJson);

      return new Promise((resolve) => {
        const resolveToast = (decision: ApprovalDecision) => {
          setApprovalRequest(null);
          resolve(decision);
        };

        const handleSendToNotepad = (currentFields: Record<string, string>) => {
          const review = buildNotepadReviewContent({
            approvalId,
            toolName: req.toolName,
            reason: req.reason,
            editableKind: extracted.editableKind,
            draftFields: currentFields,
          });
          const notepadId = `review_${approvalId}`;
          pendingNotepadApprovalsRef.current.set(approvalId, {
            toolName: req.toolName,
            originalArgsJson: req.argsJson,
            notepadId,
            resolve,
          });
          setApprovalRequest(null);

          setNotepads((prev) => {
            const size = { w: 460, h: 400 };
            const avoidRects: NormalizedRect[] = annotations
              .filter((a): a is Extract<DrawElement, { type: 'box' }> => a.type === 'box')
              .map((b) => ({ x: b.x, y: b.y, w: b.w, h: b.h }));
            const position = findSmartNotepadPosition(viewport, size, avoidRects);
            return [
              ...prev,
              {
                id: notepadId,
                title: review.title,
                activeTabId: 'tab_review',
                position,
                size,
                reviewDraft: review.reviewDraft,
                tabs: [
                  {
                    id: 'tab_review',
                    title: review.tabTitle,
                    markdownContent: review.markdownContent,
                  },
                ],
              },
            ];
          });
          setCursorVisible(true);
          flashCursorActivity('writing', 1400);
        };

        setApprovalRequest({
          ...req,
          id: approvalId,
          editableKind: extracted.editableKind,
          draftFields: extracted.draftFields,
          onSendToNotepad: handleSendToNotepad,
          resolve: resolveToast,
        });
      });
    },
    [annotations, flashCursorActivity, viewport]
  );

  const handleConfirmReviewDraft = useCallback(
    (np: NotepadDocument) => {
      const draft = np.reviewDraft;
      if (!draft) return;
      const pending = pendingNotepadApprovalsRef.current.get(draft.approvalId);
      const fields = extractFieldsFromReviewNotepad(np);
      const editedArgsJson = serializeEditedApprovalArgs(
        draft.toolName,
        pending?.originalArgsJson ?? '{}',
        draft.kind,
        fields
      );
      if (pending) {
        pendingNotepadApprovalsRef.current.delete(draft.approvalId);
        pending.resolve({ approved: true, editedArgsJson });
      }
      setNotepads((prev) =>
        prev.map((n) => (n.id === np.id ? { ...n, reviewDraft: undefined } : n))
      );
    },
    []
  );

  const handleDiscardReviewDraft = useCallback(
    (np: NotepadDocument) => {
      const draft = np.reviewDraft;
      if (draft) {
        const pending = pendingNotepadApprovalsRef.current.get(draft.approvalId);
        if (pending) {
          pendingNotepadApprovalsRef.current.delete(draft.approvalId);
          pending.resolve({ approved: false });
        }
      }
      setNotepads((prev) => prev.filter((n) => n.id !== np.id));
      registerInteractiveBounds(`notepad_${np.id}`, null);
    },
    [registerInteractiveBounds]
  );

  const handleDrawElements = useCallback(
    (elements: DrawElement[]) => {
      if (elements.some((e) => e.type === 'clear')) {
        setAnnotations([]);
        setCursorVisible(false);
        setCursorLabel(undefined);
        setCursorActivity(followCursor ? 'following' : 'idle');
        return;
      }

      const pointerEl = [...elements]
        .reverse()
        .find((e): e is Extract<DrawElement, { type: 'pointer' }> => e.type === 'pointer');

      if (pointerEl) {
        setCursorPos({ x: pointerEl.x, y: pointerEl.y });
        setCursorLabel(pointerEl.label);
        setCursorVisible(true);
        flashCursorActivity('drawing', 2200);
      } else {
        const firstAnchor = elements.find((e) => e.type !== 'clear');
        if (firstAnchor && 'x' in firstAnchor && 'y' in firstAnchor) {
          setCursorPos({ x: firstAnchor.x, y: firstAnchor.y });
          setCursorVisible(true);
          flashCursorActivity('drawing', 2200);
        }
      }

      const nonPointers = elements.filter((e) => e.type !== 'pointer');
      if (nonPointers.length > 0) {
        setAnnotations((prev) => [...prev, ...nonPointers]);
      }
    },
    [flashCursorActivity, followCursor]
  );

  useEffect(() => {
    if (!isTauri || !screenShareEnabled || !followCursor || thinking) return;
    let cancelled = false;
    let inFlight = false;

    const refreshUia = async () => {
      if (cancelled || inFlight) return;
      inFlight = true;
      try {
        const ctx = await captureScreenContext(768, {
          activeWindowTitle: 'Native Desktop Overlay',
          cursorNorm: latestCursorNormRef.current,
          uiaElements: uiaRef.current,
        });
        if (!cancelled) {
          uiaRef.current = ctx.uiaElements;
          setUiaElements(ctx.uiaElements);
        }
      } catch {
        // Non-fatal background UIA poll
      } finally {
        inFlight = false;
      }
    };

    void refreshUia();
    const id = window.setInterval(() => void refreshUia(), 2500);
    return () => {
      cancelled = true;
      window.clearInterval(id);
    };
  }, [followCursor, isTauri, screenShareEnabled, thinking]);

  const handleManageNotepad = useCallback(
    (args: {
      action: 'open' | 'update' | 'append' | 'close';
      notepad_id?: string;
      title?: string;
      markdown_content?: string;
      append?: boolean;
      linked_regions?: Array<{ item_index: number; rect: NormalizedRect }>;
    }): string => {
      const targetId = args.notepad_id || 'note_primary';
      if (args.action === 'close') {
        setNotepads((prev) => prev.filter((n) => n.id !== targetId));
        registerInteractiveBounds(`notepad_${targetId}`, null);
        return targetId;
      }

      flashCursorActivity('writing', 1800);
      setCursorVisible(true);

      setNotepads((prev) => {
        const existing = prev.find((n) => n.id === targetId);
        const content = args.markdown_content ?? '';
        const title = args.title || existing?.title || 'Clicky Guide';
        const linkedRegions = args.linked_regions?.map((r) => ({
          itemIndex: r.item_index,
          rect: r.rect,
        }));

        if (existing) {
          return prev.map((n) => {
            if (n.id !== targetId) return n;
            const active = n.tabs.find((t) => t.id === n.activeTabId) ?? n.tabs[0];
            const shouldAppend = args.action === 'append' || args.append;
            const nextContent = shouldAppend
              ? `${active.markdownContent.trimEnd()}\n\n${content}`
              : content || active.markdownContent;

            return {
              ...n,
              title,
              tabs: n.tabs.map((t) =>
                t.id === active.id
                  ? {
                      ...t,
                      title: args.title || t.title,
                      markdownContent: nextContent,
                      linkedRegions: linkedRegions ?? t.linkedRegions,
                    }
                  : t
              ),
            };
          });
        }

        const size = { w: 400, h: 360 };
        const avoidRects: NormalizedRect[] = annotations
          .filter((a): a is Extract<DrawElement, { type: 'box' }> => a.type === 'box')
          .map((b) => ({ x: b.x, y: b.y, w: b.w, h: b.h }));

        const position = findSmartNotepadPosition(viewport, size, avoidRects);
        return [
          ...prev,
          {
            id: targetId,
            title,
            activeTabId: 'tab_1',
            position,
            size,
            tabs: [
              {
                id: 'tab_1',
                title,
                markdownContent: content || '# Notes\n\nReady for editing.',
                linkedRegions,
              },
            ],
          },
        ];
      });
      return targetId;
    },
    [annotations, flashCursorActivity, registerInteractiveBounds, viewport]
  );

  const handlePin3DToNotepad = useCallback(
    (preset: ExplainerPresetId, selectedPart: ExplainerPartInfo | null) => {
      const def = EXPLAINER_PRESETS[preset];
      const lines = [
        `# 3D Explainer: ${def.title}`,
        `## ${def.workflowLabel}`,
        '',
        ...def.parts.map(
          (part, idx) =>
            `${idx + 1}. **${part.label}** (${part.role}) — ${part.summary}${
              part.shortcutOrTip ? `\n   - Tip: \`${part.shortcutOrTip}\`` : ''
            }`
        ),
      ];
      if (selectedPart) {
        lines.push('', `> Focused part: **${selectedPart.label}** — ${selectedPart.summary}`);
      }
      handleManageNotepad({
        action: 'open',
        notepad_id: `note_3d_${preset}`,
        title: `3D Notes: ${def.title.slice(0, 26)}`,
        markdown_content: lines.join('\n'),
      });
    },
    [handleManageNotepad]
  );

  const handlePinCaptionToNotepad = useCallback(
    (caption: VoiceCaptionState) => {
      const mdLines = ['# HeyClicky Voice Note', '## Captured live cursor caption', ''];
      if (caption.userText) mdLines.push(`- **You:** ${caption.userText}`);
      if (caption.assistantText) mdLines.push(`- **Clicky:** ${caption.assistantText}`);
      handleManageNotepad({
        action: 'append',
        notepad_id: 'note_voice_captions',
        title: 'Voice Captions',
        markdown_content: mdLines.join('\n'),
        append: true,
      });
    },
    [handleManageNotepad]
  );

  const executeSpawnedAgent = useCallback(
    async (
      agentInput: Omit<SpawnedAgent, 'id' | 'createdAt'>,
      existingAgentId?: string
    ) => {
      const id = existingAgentId ?? `agent_${Date.now()}`;
      const inferred = parseVoiceAgentCommand(agentInput.goal);
      const effectiveConnector = agentInput.connector ?? inferred?.connector ?? 'general';
      const actionHint = agentInput.actionHint ?? inferred?.actionHint;
      const params = {
        ...(inferred?.params ?? {}),
        ...(agentInput.params ?? {}),
      };

      if (existingAgentId) {
        setSpawnedAgents((prev) =>
          prev.map((a) =>
            a.id === id
              ? {
                  ...a,
                  status: 'running',
                  needsAuth: undefined,
                  completedAt: undefined,
                  steps: [...a.steps, 'Re-running agent workflow...'],
                }
              : a
          )
        );
      } else {
        const newAgent: SpawnedAgent = {
          ...agentInput,
          id,
          connector: effectiveConnector,
          actionHint,
          params,
          createdAt: Date.now(),
        };
        setSpawnedAgents((prev) => [newAgent, ...prev]);
      }
      setAgentsDrawerOpen(true);

      const updateAgent = (
        patch: Partial<SpawnedAgent>,
        appendStep?: string
      ) => {
        setSpawnedAgents((prev) =>
          prev.map((a) =>
            a.id === id
              ? {
                  ...a,
                  ...patch,
                  steps: appendStep ? [...a.steps, appendStep] : a.steps,
                }
              : a
          )
        );
      };

      const pushStep = (
        step: string,
        status?: SpawnedAgent['status'],
        output?: string
      ) => {
        updateAgent(
          {
            ...(status ? { status } : {}),
            ...(output !== undefined ? { output } : {}),
            ...(status === 'completed' || status === 'error'
              ? { completedAt: Date.now() }
              : {}),
          },
          step
        );
      };

      try {
        if (effectiveConnector === 'gmail') {
          if (!getGmailAccessToken()) {
            const msg = 'Google sign-in required — connect Gmail to run this agent.';
            updateAgent(
              { status: 'awaiting_approval', needsAuth: 'gmail', output: msg },
              msg
            );
            setAssistantReply(msg);
            void speakText('Sign in with Google in the Agents panel to connect Gmail.', audioConfig);
            return;
          }

          if (actionHint === 'send_email' || actionHint === 'draft_email') {
            let to = params.to?.trim() || '';
            let subject = params.subject?.trim() || 'Message from HeyClicky';
            let body = params.body?.trim() || agentInput.goal;

            if (!to && actionHint !== 'send_email') {
              const missingMsg =
                'Include a recipient email address (for example: "send an email to alex@example.com about release notes").';
              updateAgent({ status: 'error', completedAt: Date.now(), output: missingMsg }, missingMsg);
              setAssistantReply(missingMsg);
              return;
            }

            if (actionHint === 'send_email') {
              pushStep(`Awaiting editable review before emailing ${to || 'recipient'}...`, 'awaiting_approval');
              const rawArgs = JSON.stringify({ action: 'send_email', to, subject, body });
              const decision = await requestApproval({
                toolName: 'gmail_action',
                argsJson: rawArgs,
                reason: `Review & edit email before sending${to ? ` to "${to}"` : ''}:`,
                editableKind: 'email',
                draftFields: { to, subject, body },
              });
              if (!decision.approved) {
                pushStep('Email send cancelled by user.', 'error');
                return;
              }
              if (decision.editedArgsJson) {
                try {
                  const edited = JSON.parse(decision.editedArgsJson) as {
                    to?: string;
                    subject?: string;
                    body?: string;
                  };
                  if (typeof edited.to === 'string') to = edited.to.trim();
                  if (typeof edited.subject === 'string') subject = edited.subject.trim() || subject;
                  if (typeof edited.body === 'string') body = edited.body;
                } catch {
                  // ignore malformed JSON
                }
              }
              if (!to) {
                const missingMsg = 'Recipient email address is required before sending.';
                updateAgent({ status: 'error', completedAt: Date.now(), output: missingMsg }, missingMsg);
                setAssistantReply(missingMsg);
                return;
              }
            }

            const mode = actionHint === 'send_email' ? 'send' : 'draft';
            pushStep(mode === 'send' ? `Sending email to ${to}...` : `Creating Gmail draft for ${to}...`);
            const res = await createOrSendGmail({ mode, to, subject, body });
            const notepadId = `agent_${id}`;
            handleManageNotepad({
              action: 'open',
              notepad_id: notepadId,
              title: agentInput.name,
              markdown_content: `# ${agentInput.name}\n## Gmail ${mode === 'send' ? 'Sent' : 'Draft Created'}\n\n1. **To:** ${to}\n2. **Subject:** ${subject}\n3. **Message ID:** \`${res.id}\`\n\n${body}\n`,
            });
            const summary = `${mode === 'send' ? 'Sent email' : 'Saved Gmail draft'} to ${to}.`;
            updateAgent(
              { status: 'completed', completedAt: Date.now(), needsAuth: undefined, notepadId, output: summary },
              summary
            );
            setAssistantReply(summary);
            void speakText(summary, audioConfig);
            return;
          }

          const query = params.query?.trim() || '';
          pushStep(
            query ? `Searching Gmail for "${query}"...` : 'Reading recent Gmail threads...'
          );
          const msgs = await listRecentGmailMessages(6, query);

          const summaryMd =
            msgs.length === 0
              ? 'No messages matched.'
              : msgs
                  .map(
                    (m, i) =>
                      `${i + 1}. **${m.subject}** — *${m.from}*\n   ${m.snippet}`
                  )
                  .join('\n\n');
          const notepadId = `agent_${id}`;
          handleManageNotepad({
            action: 'open',
            notepad_id: notepadId,
            title: agentInput.name,
            markdown_content: `# ${agentInput.name}\n## ${agentInput.goal}\n\n${summaryMd}`,
          });
          const doneMsg = `Summarized ${msgs.length} Gmail message(s) into notepad.`;
          updateAgent(
            { status: 'completed', completedAt: Date.now(), needsAuth: undefined, notepadId, output: doneMsg },
            doneMsg
          );
          setAssistantReply(doneMsg);
          void speakText(doneMsg, audioConfig);
          return;
        }

        if (effectiveConnector === 'web') {
          const q = params.query?.trim() || agentInput.goal;
          pushStep(`Searching web for "${q}"...`);
          let results: SearchResultItem[];
          if (isTauri) {
            const res = await invokeTauri<{ ok: boolean; summary: string; data?: { results?: SearchResultItem[] } }>(
              'execute_tool_call',
              { toolName: 'google_search', argsJson: JSON.stringify({ query: q, open_in_chrome: false }), safetyMode }
            );
            if (!res.ok) throw new Error(res.summary);
            results = res.data?.results ?? [];
          } else {
            const resp = await fetch('/api/web/search', {
              method: 'POST',
              headers: { 'Content-Type': 'application/json' },
              body: JSON.stringify({ query: q }),
            });
            if (!resp.ok) {
              throw new Error(`Web search returned HTTP ${resp.status}`);
            }
            const json = (await resp.json()) as { results?: SearchResultItem[] };
            results = json.results ?? [];
          }
          const md =
            results.length === 0
              ? `No cached web results returned for "${q}".`
              : results
                  .map((r, i) => `${i + 1}. [${r.title}](${r.url})\n   ${r.snippet}`)
                  .join('\n\n');
          const notepadId = `agent_${id}`;
          handleManageNotepad({
            action: 'open',
            notepad_id: notepadId,
            title: agentInput.name,
            markdown_content: `# ${agentInput.name}\n## Query: ${q}\n\n${md}`,
          });
          const doneMsg = `Collected ${results.length} web result(s) for "${q}".`;
          updateAgent({ status: 'completed', completedAt: Date.now(), notepadId, output: doneMsg }, doneMsg);
          setAssistantReply(doneMsg);
          void speakText(doneMsg, audioConfig);
          return;
        }

        if (effectiveConnector === 'workspace') {
          pushStep('Inspecting AetherWorkspace files...');
          if (isTauri) throw new Error('Workspace listing is only available in the browser preview.');
          const wsResp = await fetch('/api/workspace/files');
          const wsJson = (await wsResp.json()) as {
            files?: Array<{ path: string; size: number }>;
          };
          const files = wsJson.files ?? [];
          const md =
            files.length === 0
              ? 'Workspace folder is currently empty.'
              : files.map((f, i) => `${i + 1}. \`${f.path}\` (${f.size} bytes)`).join('\n');
          const notepadId = `agent_${id}`;
          handleManageNotepad({
            action: 'open',
            notepad_id: notepadId,
            title: agentInput.name,
            markdown_content: `# ${agentInput.name}\n## ${agentInput.goal}\n\n${md}`,
          });
          const doneMsg = `Scanned ${files.length} file(s) in AetherWorkspace.`;
          updateAgent({ status: 'completed', completedAt: Date.now(), notepadId, output: doneMsg }, doneMsg);
          setAssistantReply(doneMsg);
          void speakText(doneMsg, audioConfig);
          return;
        }

        // General-purpose AI task agent (Built-in Gemini or active local/custom provider)
        const chosenProfile = activeProfile ?? geminiFallbackProfile;
        pushStep(`Reasoning with ${chosenProfile.name}...`);
        const controller = new AbortController();
        let resolvedProvider = chosenProfile.selectedModel;
        let streamedText = '';
        let openedNotepadId: string | undefined;
        const toolJobs: Promise<void>[] = [];

        const systemPrompt = `You are HeyClicky's General AI Agent. Complete any user task cleanly — writing plans, research summaries, coding, drafting emails or notes, or guiding on screen. Use tools when helpful (for multi-step output call manage_notepad; for code files call create_files_or_code; for emails call gmail_action). Keep final summary crisp.`;

        await new Promise<void>((resolveRun, rejectRun) => {
          void streamAssistantChat({
            profile: chosenProfile,
            fallbackGeminiProfile: geminiFallbackProfile,
            allowGeminiFallback: autoFallbackToGemini,
            geminiConfigured: geminiStatus.configured,
            messages: [
              { role: 'system', content: systemPrompt },
              { role: 'user', content: agentInput.goal },
            ],
            tools: OPENAI_TOOLS_SCHEMA,
            signal: controller.signal,
            onProviderResolved: (label, usedFallback) => {
              resolvedProvider = usedFallback ? `${label} (fallback)` : label;
            },
            handlers: {
              onDeltaText: (chunk) => {
                streamedText += chunk;
              },
              onToolCall: (tc) => {
                const job = dispatchToolCall(tc.name, tc.argumentsJson, {
                  safetyMode,
                  requestApproval,
                  onDrawElements: handleDrawElements,
                  uiaElements: uiaRef.current,
                  onGuideStart: guide.start,
                  onManageNotepad: (npArgs) => {
                    const nid = handleManageNotepad(npArgs);
                    openedNotepadId = nid;
                    return nid;
                  },
                  onTargetFlash: (pt, button) => {
                    setTargetFlash({ point: pt, button, key: Date.now() });
                  },
                  onSpawnAgent: () => {},
                  simDispatch: {
                    openOrFocusApp: (appName) => `${appName}`,
                    clickElement: (targetName) => targetName || 'Clicked',
                    typeOrHotkey: (text) => text || 'Typed',
                    switchWindowOrDesktop: (mode) => mode,
                    showSearchResults: (q, _open, results) => {
                      const md = results
                        .map((r, i) => `${i + 1}. [${r.title}](${r.url})\n   ${r.snippet}`)
                        .join('\n\n');
                      openedNotepadId = handleManageNotepad({
                        action: 'open',
                        notepad_id: `agent_${id}`,
                        title: `Search: ${q}`,
                        markdown_content: md || `No cached results for "${q}".`,
                      });
                    },
                    addShortcut: () => {},
                    refreshWorkspaceFiles: async () => {},
                  },
                }).then((res) => {
                  pushStep(`${tc.name}: ${res.summary}`);
                });
                toolJobs.push(job);
              },
              onDone: async () => {
                await Promise.all(toolJobs);
                resolveRun();
              },
              onError: (errMsg) => {
                rejectRun(new Error(errMsg));
              },
            },
          });
        });

        const finalMd = streamedText.trim();
        if (!openedNotepadId && finalMd) {
          openedNotepadId = `agent_${id}`;
          handleManageNotepad({
            action: 'open',
            notepad_id: openedNotepadId,
            title: agentInput.name,
            markdown_content: `# ${agentInput.name}\n## ${agentInput.goal}\n\n${finalMd}`,
          });
        }
        const summary =
          finalMd.slice(0, 140) ||
          (openedNotepadId ? 'Completed task and opened Floating Notepad.' : 'Completed general AI task.');
        updateAgent(
          {
            status: 'completed',
            completedAt: Date.now(),
            providerUsed: resolvedProvider,
            notepadId: openedNotepadId,
            output: summary,
          },
          `Completed via ${resolvedProvider}`
        );
        setAssistantReply(summary);
        void speakText(summary, audioConfig);
      } catch (err) {
        const errMsg = err instanceof Error ? err.message : 'Agent execution error';
        updateAgent({ status: 'error', completedAt: Date.now(), output: errMsg }, errMsg);
        setAssistantReply(errMsg);
      }
    },
    [
      activeProfile,
      audioConfig,
      autoFallbackToGemini,
      geminiFallbackProfile,
      geminiStatus.configured,
      handleDrawElements,
      handleManageNotepad,
      requestApproval,
      safetyMode,
    ]
  );

  const handleRerunAgent = useCallback(
    (agentId: string) => {
      const found = spawnedAgentsRef.current.find((a) => a.id === agentId);
      if (!found) return;
      void executeSpawnedAgent(
        {
          name: found.name,
          goal: found.goal,
          connector: found.connector,
          status: 'running',
          steps: found.steps,
          actionHint: found.actionHint,
          params: found.params,
        },
        found.id
      );
    },
    [executeSpawnedAgent]
  );

  const handleCreateSchedule = useCallback(
    (params: {
      label: string;
      goalPrompt: string;
      connector: AgentConnectorKind;
      cadence: ScheduleCadence;
      intervalMinutes?: number;
      timeOfDay?: string;
    }) => {
      const sched = createAgentSchedule(params);
      setAgentSchedules((prev) => [sched, ...prev]);
      setAssistantReply(`Scheduled "${sched.label}" (${sched.cadence.replace('_', ' ')}).`);
    },
    []
  );

  const handleToggleSchedule = useCallback((scheduleId: string) => {
    setAgentSchedules((prev) =>
      prev.map((s) => (s.id === scheduleId ? { ...s, enabled: !s.enabled } : s))
    );
  }, []);

  const handleRunScheduleNow = useCallback(
    (scheduleId: string) => {
      const sched = agentSchedulesRef.current.find((s) => s.id === scheduleId);
      if (!sched) return;
      const now = Date.now();
      setAgentSchedules((prev) =>
        prev.map((s) => (s.id === scheduleId ? advanceScheduleAfterRun(s, now) : s))
      );
      void executeSpawnedAgent({
        name: `Scheduled: ${sched.label}`,
        goal: sched.goalPrompt,
        connector: sched.connector,
        scheduleId: sched.id,
        status: 'running',
        steps: [`Manual trigger from schedule "${sched.label}"`],
      });
    },
    [executeSpawnedAgent]
  );

  const handleDeleteSchedule = useCallback((scheduleId: string) => {
    setAgentSchedules((prev) => prev.filter((s) => s.id !== scheduleId));
  }, []);

  const handleClearHistory = useCallback(() => {
    clearAgentHistory();
    setSpawnedAgents([]);
  }, []);

  // Live 15-second schedule runner checking due schedules
  useEffect(() => {
    const id = window.setInterval(() => {
      const now = Date.now();
      const due = findDueSchedules(agentSchedulesRef.current, now);
      if (due.length === 0) return;

      const dueIds = new Set(due.map((d) => d.id));
      setAgentSchedules((prev) =>
        prev.map((s) => (dueIds.has(s.id) ? advanceScheduleAfterRun(s, now) : s))
      );
      due.forEach((sched) => {
        void executeSpawnedAgent({
          name: `Scheduled: ${sched.label}`,
          goal: sched.goalPrompt,
          connector: sched.connector,
          scheduleId: sched.id,
          status: 'running',
          steps: [`Auto-triggered (${sched.cadence})`],
        });
      });
    }, 15_000);
    return () => window.clearInterval(id);
  }, [executeSpawnedAgent]);

  const handleFocusAgentNotepad = useCallback(
    (notepadId: string) => {
      setNotepads((prev) => {
        const existing = prev.find((n) => n.id === notepadId);
        if (!existing) return prev;
        return [...prev.filter((n) => n.id !== notepadId), existing];
      });
    },
    []
  );

  const highlightTeachingStep = useCallback(
    (step: TeachingStep) => {
      const resolved = resolveDynamicStepAnnotations(step, uiaRef.current);
      setAnnotations([]);
      if (resolved.length > 0) {
        handleDrawElements(resolved);
      }
      setAssistantReply(step.instruction);
    },
    [handleDrawElements]
  );

  const handleChangeTeachingMode = useCallback((nextMode: TeachingMode) => {
    setTeachingMode(nextMode);
    const nextSafety: SafetyMode = nextMode === 'tutor' ? 'tutor_only' : 'voice_auto';
    setSafetyMode(nextSafety);
    localStorage.setItem(STORAGE_SAFETY_KEY, nextSafety);
  }, []);

  const handleStartBuiltInLesson = useCallback(
    (lessonId: string, levelOverride?: TeachingLevel) => {
      const lesson = instantiateBuiltInLesson(lessonId, levelOverride);
      setActiveLesson(lesson);
      if (lesson.explainerPreset) {
        const def = EXPLAINER_PRESETS[lesson.explainerPreset];
        setExplainerState((prev) => ({
          ...prev,
          preset: lesson.explainerPreset!,
          title: def.title,
          subtitle: def.subtitle,
          workflowTag: def.workflowTag,
        }));
      }
      if (lesson.steps[0]) {
        highlightTeachingStep(lesson.steps[0]);
      }
    },
    [highlightTeachingStep]
  );

  const handleOpenLessonInNotepad = useCallback(
    (lesson: TeachingLesson) => {
      const { markdownContent, linkedRegions } = teachingLessonToMarkdown(
        lesson,
        uiaRef.current
      );
      handleManageNotepad({
        action: 'open',
        notepad_id: 'note_lesson',
        title: `Lesson: ${lesson.title.slice(0, 28)}`,
        markdown_content: markdownContent,
        linked_regions: linkedRegions.map((r) => ({
          item_index: r.itemIndex,
          rect: r.rect,
        })),
      });
      setActiveLesson((prev) =>
        prev && prev.id === lesson.id
          ? {
              ...prev,
              steps: prev.steps.map((s) =>
                s.expectedAction === 'open_notepad' ? { ...s, completed: true } : s
              ),
            }
          : prev
      );
    },
    [handleManageNotepad]
  );

  const handleSelectTeachingStep = useCallback(
    (index: number) => {
      const curr = activeLessonRef.current;
      if (!curr) return;
      const clamped = Math.max(0, Math.min(curr.steps.length - 1, index));
      const targetStep = curr.steps[clamped];
      setActiveLesson((prev) => (prev ? { ...prev, currentStepIndex: clamped } : prev));
      if (targetStep) {
        highlightTeachingStep(targetStep);
      }
    },
    [highlightTeachingStep]
  );

  const handleToggleTeachingStepComplete = useCallback(
    (stepId: string) => {
      const prev = activeLessonRef.current;
      if (!prev) return;
      const nextSteps = prev.steps.map((s) =>
        s.id === stepId ? { ...s, completed: !s.completed } : s
      );
      const curr = prev.steps[prev.currentStepIndex];
      const justCompleted = curr?.id === stepId && !curr.completed;
      const nextIdx =
        justCompleted && prev.currentStepIndex < nextSteps.length - 1
          ? prev.currentStepIndex + 1
          : prev.currentStepIndex;

      setActiveLesson((latest) =>
        latest ? { ...latest, steps: nextSteps, currentStepIndex: nextIdx } : latest
      );

      if (nextIdx !== prev.currentStepIndex && nextSteps[nextIdx]) {
        const resolved = resolveDynamicStepAnnotations(nextSteps[nextIdx], uiaRef.current);
        setAnnotations([]);
        if (resolved.length > 0) handleDrawElements(resolved);
      }
    },
    [handleDrawElements]
  );

  const handleSandboxInteraction = useCallback((ev: SandboxInteractionEvent) => {
    if (ev.kind === 'run_button') {
      setSandboxRunCount(ev.count);
      setActiveLesson((prev) =>
        prev
          ? {
              ...prev,
              steps: prev.steps.map((s) =>
                s.targetElementId === 'demo-run-btn' ? { ...s, completed: true } : s
              ),
            }
          : prev
      );
    } else if (ev.kind === 'search_input' && ev.value.trim().length > 1) {
      setActiveLesson((prev) =>
        prev
          ? {
              ...prev,
              steps: prev.steps.map((s) =>
                s.targetElementId === 'demo-search' ? { ...s, completed: true } : s
              ),
            }
          : prev
      );
    } else if (ev.kind === 'drag_completed') {
      setSandboxDropped(true);
      setActiveLesson((prev) =>
        prev
          ? {
              ...prev,
              steps: prev.steps.map((s) =>
                s.expectedAction === 'drag_target' ? { ...s, completed: true } : s
              ),
            }
          : prev
      );
    } else if (ev.kind === 'formula_to_notepad') {
      handleManageNotepad({
        action: 'open',
        notepad_id: 'note_formula',
        title: 'Coordinate Mapping Notes',
        markdown_content:
          '# Normalized 0-1000 Coordinates\n## Screen-independent mapping formula\n\n1. Horizontal mapping: $$x_{norm} = \\frac{x_{px} - origin_x}{width_{px}} \\times 1000$$\n2. Vertical mapping: $$y_{norm} = \\frac{y_{px} - origin_y}{height_{px}} \\times 1000$$\n3. Every annotation box, arrow, and pin stays aligned across monitor DPIs.\n',
      });
      setActiveLesson((prev) =>
        prev
          ? {
              ...prev,
              steps: prev.steps.map((s) =>
                s.targetElementId === 'demo-formula-card' || s.expectedAction === 'open_notepad'
                  ? { ...s, completed: true }
                  : s
              ),
            }
          : prev
      );
    }
  }, [handleManageNotepad]);

  const handleTryStepWithClicky = useCallback(
    async (step: TeachingStep) => {
      highlightTeachingStep(step);
      if (teachingMode === 'tutor') {
        void speakText(step.instruction, audioConfig);
        return;
      }

      if (step.expectedAction === 'open_notepad' && activeLesson) {
        handleOpenLessonInNotepad(activeLesson);
        return;
      }

      if (step.expectedAction === 'drag_target') {
        const src = uiaRef.current.find((el) => el.id === 'demo-drag-card');
        const dst = uiaRef.current.find((el) => el.id === 'demo-drop-zone');
        if (src && dst) {
          const fromPt = rectCenterNorm(src.rect);
          const toPt = rectCenterNorm(dst.rect);
          await dispatchToolCall(
            'drag_and_drop',
            JSON.stringify({
              from_x: fromPt.x,
              from_y: fromPt.y,
              to_x: toPt.x,
              to_y: toPt.y,
              target_name: src.name,
            }),
            {
              safetyMode,
              requestApproval,
              onDrawElements: handleDrawElements,
              uiaElements: uiaRef.current,
              onGuideStart: guide.start,
              onManageNotepad: handleManageNotepad,
              onTargetFlash: (pt, btn) => {
                cursorPosRef.current = pt;
                setCursorPos(pt);
                setCursorVisible(true);
                setTargetFlash({ point: pt, button: btn, key: Date.now() });
              },
              onDragGhostStart: (ghost) => {
                if (activityTimerRef.current) window.clearTimeout(activityTimerRef.current);
                setCursorPos(ghost.sourcePoint);
                setCursorVisible(true);
                setCursorLabel(ghost.elementLabel);
                setCursorActivity('dragging');
                setDragGhost(ghost);
              },
              onDragGhostMove: (pt) => {
                setCursorPos(pt);
                setDragGhost((prev) => (prev ? { ...prev, targetPoint: pt } : prev));
              },
              onDragGhostEnd: (dropPt) => {
                setCursorPos(dropPt);
                setDragGhost(null);
                setCursorLabel(undefined);
                setCursorActivity(followCursor ? 'following' : 'idle');
              },
              simDispatch: {
                openOrFocusApp: () => null,
                clickElement: () => 'Clicked',
                typeOrHotkey: () => '',
                switchWindowOrDesktop: () => '',
                showSearchResults: () => {},
                addShortcut: () => {},
                refreshWorkspaceFiles: async () => {},
              },
            }
          );
          setSandboxDropped(true);
          handleSandboxInteraction({ kind: 'drag_completed' });
          return;
        }
      }

      if (step.targetElementId) {
        const target = uiaRef.current.find((el) => el.id === step.targetElementId);
        if (target) {
          const center = rectCenterNorm(target.rect);
          setCursorPos(center);
          setCursorVisible(true);
          setCursorLabel(target.name);
          setTargetFlash({ point: center, button: 'left', key: Date.now() });
          flashCursorActivity('clicking', 1200);
          if (target.id === 'demo-run-btn') {
            setSandboxRunCount((c) => {
              const next = c + 1;
              handleSandboxInteraction({ kind: 'run_button', count: next });
              return next;
            });
          } else if (target.id === 'demo-formula-card') {
            handleSandboxInteraction({ kind: 'formula_to_notepad' });
          } else {
            setActiveLesson((prev) =>
              prev
                ? {
                    ...prev,
                    steps: prev.steps.map((s) =>
                      s.id === step.id ? { ...s, completed: true } : s
                    ),
                  }
                : prev
            );
          }
        }
      }
    },
    [
      activeLesson,
      audioConfig,
      flashCursorActivity,
      followCursor,
      handleDrawElements,
      handleManageNotepad,
      handleOpenLessonInNotepad,
      handleSandboxInteraction,
      highlightTeachingStep,
      requestApproval,
      safetyMode,
      teachingMode,
    ]
  );

  const guide = useGuidedTask({
    profile: activeProfile,
    getUia: () => uiaRef.current,
    draw: handleDrawElements,
    speak: (text) => void speakText(text, audioConfig),
  });
  const escapeWanted = shouldCaptureEscape({
    captionMode: voiceCaption?.mode ?? null,
    listening,
    thinking,
    guideActive: guide.active,
    drawingCount: annotations.length,
  });
  useEffect(() => {
    if (isTauri) void invokeTauri('set_escape_hotkey', { enabled: escapeWanted }).catch((e) => console.warn('Esc hotkey unavailable:', e));
  }, [isTauri, escapeWanted]);

  const runAgentTurn = useCallback(
    async (
      userPrompt: string,
      options?: { overrideScreenshotBase64?: string | null }
    ) => {
      if (guide.isActive()) {
        if (/^\s*(stop|cancel|quit|never ?mind)\b/i.test(userPrompt)) return guide.abandon();
        if (isGuideAdvanceUtterance(userPrompt)) return guide.userDone();
      }
      const trimmed = userPrompt.trim();
      if (!trimmed) return;

      // Direct voice-command routing for General AI / Gmail / Workspace / Web agents & schedules
      const parsedVoiceAgent = parseVoiceAgentCommand(trimmed);
      if (parsedVoiceAgent) {
        if (parsedVoiceAgent.scheduleSuggestion) {
          const sched = createAgentSchedule({
            label: parsedVoiceAgent.name,
            goalPrompt: parsedVoiceAgent.goal,
            connector: parsedVoiceAgent.connector,
            cadence: parsedVoiceAgent.scheduleSuggestion.cadence,
            intervalMinutes: parsedVoiceAgent.scheduleSuggestion.intervalMinutes,
            timeOfDay: parsedVoiceAgent.scheduleSuggestion.timeOfDay,
          });
          setAgentSchedules((prev) => [sched, ...prev]);
        }
        setAssistantReply(`Spawning ${parsedVoiceAgent.name}...`);
        showLiveCaption({
          mode: 'thinking',
          userText: trimmed,
          assistantText: `Spawning ${parsedVoiceAgent.name}...`,
        });
        await executeSpawnedAgent({
          name: parsedVoiceAgent.name,
          goal: parsedVoiceAgent.goal,
          connector: parsedVoiceAgent.connector,
          actionHint: parsedVoiceAgent.actionHint,
          params: parsedVoiceAgent.params,
          status: 'running',
          steps: [`Voice command: "${trimmed}"`],
        });
        scheduleCaptionFade(5000);
        return;
      }

      if (!activeProfile) return;
      abortRef.current?.abort();
      const controller = new AbortController();
      abortRef.current = controller;

      setThinking(true);
      setAssistantReply('');
      showLiveCaption({
        mode: 'thinking',
        userText: trimmed,
        assistantText: '',
        snapshotCaptured: Boolean(options?.overrideScreenshotBase64),
      });

      const overrideBase64 =
        options?.overrideScreenshotBase64 ??
        (snapshotDataUrl?.includes(',') ? snapshotDataUrl.split(',')[1] : null);

      const context = screenShareEnabled
        ? await captureScreenContext(activeProfile.maxImageEdge, {
            activeWindowTitle: isTauri
              ? 'Native Desktop Overlay'
              : liveStream
              ? 'Live Shared Device Screen'
              : snapshotDataUrl
              ? 'Shared Screen Frame'
              : 'Device Screen (Share inactive)',
            cursorNorm: osCursorNorm ?? cursorPos,
            uiaElements: uiaRef.current,
            liveVideoElement: liveVideoElRef.current,
            overrideScreenshotBase64: overrideBase64,
          })
        : null;

      if (context) {
        uiaRef.current = context.uiaElements;
        setUiaElements(context.uiaElements);
      }

      const useXmlTools =
        activeProfile.kind !== 'gemini' &&
        (!activeProfile.capabilities.nativeTools || activeProfile.capabilities.compactPrompt);

      const systemMsg = {
        role: 'system',
        content: buildSystemPrompt(activeProfile.capabilities.compactPrompt, useXmlTools, context),
      };

      const userMsg =
        activeProfile.capabilities.vision && context?.screenshotBase64
          ? {
              role: 'user',
              content: [
                { type: 'text', text: userPrompt },
                {
                  type: 'image_url',
                  image_url: { url: `data:image/jpeg;base64,${context.screenshotBase64}` },
                },
              ],
            }
          : { role: 'user', content: userPrompt };

      let fullReply = '';
      const pendingTools: Promise<void>[] = [];
      // Native: start speaking while the model is still writing, instead of after the whole reply.
      const speech =
        isTauri && audioConfig.ttsMode !== 'openai_compat'
          ? createSpeechStream(audioConfig, {
              onStart: () => showLiveCaption({ mode: 'speaking', assistantText: fullReply }),
              onEnd: () => scheduleCaptionFade(5500),
            })
          : null;

      try {
        await streamAssistantChat({
          profile: activeProfile,
          fallbackGeminiProfile: geminiFallbackProfile,
          allowGeminiFallback: autoFallbackToGemini,
          geminiConfigured: geminiStatus.configured,
          messages: [systemMsg, userMsg],
          tools: OPENAI_TOOLS_SCHEMA,
          signal: controller.signal,
          handlers: {
            onDeltaText: (chunk) => {
              fullReply += chunk;
              speech?.push(chunk);
              setAssistantReply(fullReply);
              showLiveCaption({
                mode: 'thinking',
                assistantText: fullReply,
              });
            },
            onToolCall: (tc) => {
              const job = dispatchToolCall(tc.name, tc.argumentsJson, {
                safetyMode,
                requestApproval,
                onDrawElements: handleDrawElements,
                uiaElements: uiaRef.current,
                onGuideStart: guide.start,
                onManageNotepad: handleManageNotepad,
                onPinCursor: (target, options) => {
                  if (!target) {
                    if (options?.unpinAll) {
                      handleClearAllPins();
                    } else if (options?.matchLabel) {
                      const q = options.matchLabel.toLowerCase();
                      const match = pinnedTargetsRef.current.find((p) =>
                        p.label.toLowerCase().includes(q)
                      );
                      if (match) handleRemovePin(match.id);
                    } else if (activePinIdRef.current) {
                      handleRemovePin(activePinIdRef.current);
                    } else {
                      handleClearAllPins();
                    }
                    return;
                  }
                  pinCursorAtNorm(
                    target.point,
                    target.label,
                    target.rect,
                    undefined,
                    target.color
                  );
                },
                onTargetActionCompleted: handleAutoUnpinForAction,
                onDragGhostStart: (ghost) => {
                  if (activityTimerRef.current) window.clearTimeout(activityTimerRef.current);
                  cursorPosRef.current = ghost.sourcePoint;
                  setCursorPos(ghost.sourcePoint);
                  setCursorVisible(true);
                  setCursorLabel(ghost.elementLabel);
                  setCursorActivity('dragging');
                  setDragGhost(ghost);
                },
                onDragGhostMove: (pt) => {
                  cursorPosRef.current = pt;
                  setCursorPos(pt);
                  setDragGhost((prev) => (prev ? { ...prev, targetPoint: pt } : prev));
                },
                onDragGhostEnd: (dropPt) => {
                  cursorPosRef.current = dropPt;
                  setCursorPos(dropPt);
                  setDragGhost(null);
                  setCursorLabel(undefined);
                  const pinsStillPresent = pinnedTargetsRef.current.length > 0;
                  setCursorActivity(pinsStillPresent ? 'pinned' : followCursor ? 'following' : 'idle');
                },
                onSpawnAgent: (ag) => void executeSpawnedAgent(ag),
                onStartTeachingLesson: (lessonData) => {
                  lessonStartedInTurnRef.current = true;
                  const newLesson: TeachingLesson = {
                    id: `lesson_ai_${Date.now()}`,
                    title: lessonData.title,
                    subtitle: lessonData.subtitle,
                    topic: lessonData.topic,
                    source: 'ai_screen',
                    level: lessonData.level,
                    steps: lessonData.steps,
                    currentStepIndex: 0,
                    active: true,
                  };
                  setActiveLesson(newLesson);
                  if (newLesson.steps[0]) {
                    highlightTeachingStep(newLesson.steps[0]);
                  }
                },
                onShow3DExplainer: handleShow3DExplainerTool,
                onTargetFlash: (pt, button) => {
                  cursorPosRef.current = pt;
                  setCursorPos(pt);
                  setCursorVisible(true);
                  flashCursorActivity('clicking', 1100);
                  setTargetFlash({ point: pt, button, key: Date.now() });
                },
                simDispatch: {
                  openOrFocusApp: (appName, args) => {
                    return `${appName}${args?.length ? ` ${args.join(' ')}` : ''} (requires native desktop overlay)`;
                  },
                  clickElement: (targetName, x, y, button) => {
                    const label = `Target highlighted (${button || 'left'}) at (${Math.round(x ?? 500)}, ${Math.round(y ?? 500)})${targetName ? ` "${targetName}"` : ''} — native OS click requires Tauri desktop mode`;
                    setCursorLabel(targetName || `Click (${button || 'left'})`);
                    return label;
                  },
                  typeOrHotkey: (text, keys) => {
                    flashCursorActivity('writing', 1200);
                    return keys?.length
                      ? `Hotkey [${keys.join('+')}] requires native desktop mode`
                      : `Typing "${text ?? ''}" requires native desktop mode`;
                  },
                  switchWindowOrDesktop: (mode, target) => {
                    return `Window switch (${mode}${target ? `: ${target}` : ''}) requires native desktop mode`;
                  },
                  showSearchResults: (query, _openInChrome, results: SearchResultItem[]) => {
                    const md =
                      results.length === 0
                        ? `No cached results for "${query}".`
                        : results
                            .map((r, idx) => `${idx + 1}. [${r.title}](${r.url})\n   ${r.snippet}`)
                            .join('\n\n');
                    handleManageNotepad({
                      action: 'open',
                      notepad_id: 'note_search',
                      title: `Search: ${query}`,
                      markdown_content: `# Search Results: ${query}\n\n${md}`,
                    });
                  },
                  addShortcut: () => {},
                  refreshWorkspaceFiles: async () => {},
                },
              }).then((res) => {
                if (!fullReply && res.summary) {
                  setAssistantReply(res.summary);
                }
              });
              pendingTools.push(job);
            },
            onDone: async () => {
              setThinking(false);
              const spoken = speech ? await speech.end() : false;
              await Promise.all(pendingTools);
              if (fullReply.trim() && !spoken) {
                void speakText(fullReply, audioConfig, {
                  onStart: () => {
                    showLiveCaption({ mode: 'speaking', assistantText: fullReply });
                  },
                  onEnd: () => {
                    scheduleCaptionFade(5500);
                  },
                });
              } else {
                scheduleCaptionFade(4500);
              }
            },
            onError: (err) => {
              setThinking(false);
              const hint = `${activeProfile.name} failed: ${err}. Open Settings → Providers, paste a key and press Connect & test.`;
              setAssistantReply(hint);
              showLiveCaption({ mode: 'speaking', assistantText: hint });
              scheduleCaptionFade(5000);
            },
          },
        });
      } catch (err) {
        if ((err as Error).name !== 'AbortError') {
          setThinking(false);
          const msg = err instanceof Error ? err.message : 'Request failed';
          setAssistantReply(msg);
          showLiveCaption({ mode: 'speaking', assistantText: msg });
          scheduleCaptionFade(5000);
        }
      }
    },
    [
      activeProfile,
      audioConfig,
      autoFallbackToGemini,
      cursorPos,
      executeSpawnedAgent,
      flashCursorActivity,
      followCursor,
      geminiFallbackProfile,
      geminiStatus.configured,
      handleAutoUnpinForAction,
      handleClearAllPins,
      handleDrawElements,
      handleManageNotepad,
      handleRemovePin,
      handleShow3DExplainerTool,
      highlightTeachingStep,
      isTauri,
      liveStream,
      osCursorNorm,
      pinCursorAtNorm,
      requestApproval,
      safetyMode,
      scheduleCaptionFade,
      screenShareEnabled,
      showLiveCaption,
      snapshotDataUrl,
    ]
  );

  const handleStartTopicLesson = useCallback(
    async (topic: string, level: TeachingLevel) => {
      const cleanTopic = topic.trim();
      if (!cleanTopic) return;

      const hasCloudOrLocalProvider = Boolean(
        activeProfile &&
          (activeProfile.kind !== 'gemini' ||
            geminiStatus.configured ||
            (autoFallbackToGemini && geminiStatus.configured))
      );

      if (!hasCloudOrLocalProvider) {
        const fallback = createFallbackLessonForTopic(cleanTopic, level, uiaRef.current);
        setActiveLesson(fallback);
        if (fallback.steps[0]) highlightTeachingStep(fallback.steps[0]);
        return;
      }

      lessonStartedInTurnRef.current = false;
      await runAgentTurn(
        `Teach me "${cleanTopic}" at a ${level} level using the current screen context. Call start_teaching_lesson with 3-4 clear steps, including 0-1000 annotations pointing at relevant UI regions.`
      );
      if (!lessonStartedInTurnRef.current) {
        const fallback = createFallbackLessonForTopic(cleanTopic, level, uiaRef.current);
        setActiveLesson(fallback);
        if (fallback.steps[0]) highlightTeachingStep(fallback.steps[0]);
      }
    },
    [activeProfile, autoFallbackToGemini, geminiStatus.configured, highlightTeachingStep, runAgentTurn]
  );

  const handleContextualUiaAction = useCallback(
    async (action: ContextualUiaAction) => {
      const { element, kind } = action;
      const cx = Math.max(0, Math.min(1000, element.rect.x + element.rect.w / 2));
      const cy = Math.max(0, Math.min(1000, element.rect.y + element.rect.h / 2));
      const pt: NormalizedPoint = { x: cx, y: cy };

      if (kind === 'copy') {
        const textToCopy = element.name.trim() || element.controlType;
        try {
          await navigator.clipboard?.writeText(textToCopy);
        } catch {
          // Clipboard permission fallback
        }
        setCursorLabel(`Copied "${textToCopy}"`);
        setTargetFlash({ point: pt, button: 'left', key: Date.now() });
        flashCursorActivity('pointing', 1100);
        setAssistantReply(`Copied "${textToCopy}" to clipboard.`);
        return;
      }

      const res = await dispatchToolCall(
        'click_ui_element',
        JSON.stringify({
          target_name: element.name,
          x: cx,
          y: cy,
          button: 'left',
        }),
        {
          safetyMode,
          requestApproval,
          onDrawElements: handleDrawElements,
          uiaElements: uiaRef.current,
          onGuideStart: guide.start,
          onManageNotepad: handleManageNotepad,
          onTargetActionCompleted: handleAutoUnpinForAction,
          onTargetFlash: (flashPt, btn) => {
            cursorPosRef.current = flashPt;
            setCursorPos(flashPt);
            setCursorVisible(true);
            flashCursorActivity('clicking', 1100);
            setTargetFlash({ point: flashPt, button: btn, key: Date.now() });
          },
          simDispatch: {
            openOrFocusApp: () => null,
            clickElement: (targetName, x, y, button) => {
              const labelText = `Highlighted "${targetName || element.controlType}" (${button || 'left'}) at (${Math.round(x ?? cx)}, ${Math.round(y ?? cy)})`;
              setCursorLabel(targetName || action.label);
              return labelText;
            },
            typeOrHotkey: () => '',
            switchWindowOrDesktop: () => '',
            showSearchResults: () => {},
            addShortcut: () => {},
            refreshWorkspaceFiles: async () => {},
          },
        }
      );

      if (res.summary) {
        setAssistantReply(res.summary);
      }
    },
    [
      flashCursorActivity,
      handleAutoUnpinForAction,
      handleDrawElements,
      handleManageNotepad,
      requestApproval,
      safetyMode,
    ]
  );

  const openBuiltInNotepad = useCallback(() => {
    setNotepads((prev) => {
      if (prev.some((n) => n.id === 'note_primary')) {
        return prev;
      }
      const size = { w: 420, h: 360 };
      const avoidRects: NormalizedRect[] = annotations
        .filter((a): a is Extract<DrawElement, { type: 'box' }> => a.type === 'box')
        .map((b) => ({ x: b.x, y: b.y, w: b.w, h: b.h }));
      const position = findSmartNotepadPosition(viewport, size, avoidRects);
      return [
        ...prev,
        {
          id: 'note_primary',
          title: 'heyclicky notepad',
          activeTabId: 'tab_1',
          position,
          size,
          tabs: [
            {
              id: 'tab_1',
              title: 'Screen Guide',
              markdownContent:
                '# HeyClicky Screen Notepad\n## Live workspace guide · Link controls to interact\n\n1. Click Link UI in the bar above to attach any screen control.\n2. Hover a step to highlight it on screen, or run it with Clicky.\n',
            },
          ],
        },
      ];
    });
    setCursorVisible(true);
    flashCursorActivity('writing', 1200);
  }, [annotations, flashCursorActivity, viewport]);

  const handlePointNotepadStep = useCallback(
    (stepText: string, rect?: NormalizedRect) => {
      const cleanLabel = stepText
        .replace(/\*+/g, '')
        .replace(/`/g, '')
        .replace(/^Interact with\s+/i, '')
        .trim()
        .slice(0, 40);
      if (rect) {
        const center = rectCenterNorm(rect);
        cursorPosRef.current = center;
        setCursorPos(center);
        setCursorVisible(true);
        setCursorLabel(cleanLabel || 'Step Target');
        setHoverRegion(rect);
        setTargetFlash({ point: center, button: 'left', key: Date.now() });
        flashCursorActivity('pointing', 1800);
        window.setTimeout(() => {
          setHoverRegion((curr) => (curr === rect ? null : curr));
        }, 1800);
        return;
      }
      void runAgentTurn(
        `Locate and point at this screen step without clicking yet: ${stepText}`
      );
    },
    [flashCursorActivity, runAgentTurn]
  );

  const handleExecuteNotepadStep = useCallback(
    async (stepText: string, rect?: NormalizedRect) => {
      const cleanName = stepText
        .replace(/\*+/g, '')
        .replace(/`/g, '')
        .replace(/^Interact with\s+/i, '')
        .trim()
        .slice(0, 60);

      if (!rect) {
        void runAgentTurn(`Perform this screen UI step: ${stepText}`);
        return;
      }

      const center = rectCenterNorm(rect);
      const res = await dispatchToolCall(
        'click_ui_element',
        JSON.stringify({
          target_name: cleanName || 'Notepad Linked Target',
          x: center.x,
          y: center.y,
          button: 'left',
        }),
        {
          safetyMode,
          requestApproval,
          onDrawElements: handleDrawElements,
          uiaElements: uiaRef.current,
          onGuideStart: guide.start,
          onManageNotepad: handleManageNotepad,
          onTargetActionCompleted: handleAutoUnpinForAction,
          onTargetFlash: (flashPt, btn) => {
            cursorPosRef.current = flashPt;
            setCursorPos(flashPt);
            setCursorVisible(true);
            flashCursorActivity('clicking', 1100);
            setTargetFlash({ point: flashPt, button: btn, key: Date.now() });
          },
          simDispatch: {
            openOrFocusApp: () => null,
            clickElement: (targetName, x, y, button) => {
              setCursorLabel(targetName || cleanName);
              return `Clicked "${targetName || cleanName}" (${button || 'left'}) at (${Math.round(x ?? center.x)}, ${Math.round(y ?? center.y)})`;
            },
            typeOrHotkey: () => '',
            switchWindowOrDesktop: () => '',
            showSearchResults: () => {},
            addShortcut: () => {},
            refreshWorkspaceFiles: async () => {},
          },
        }
      );

      if (res.summary) {
        setAssistantReply(res.summary);
      }
    },
    [
      flashCursorActivity,
      handleAutoUnpinForAction,
      handleDrawElements,
      handleManageNotepad,
      requestApproval,
      runAgentTurn,
      safetyMode,
    ]
  );

  const handlePinNotepadStep = useCallback(
    (stepText: string, rect: NormalizedRect) => {
      const cleanLabel = stepText
        .replace(/\*+/g, '')
        .replace(/`/g, '')
        .replace(/^Interact with\s+/i, '')
        .trim()
        .slice(0, 40);
      pinCursorAtNorm(rectCenterNorm(rect), cleanLabel || 'Notepad Target', rect);
    },
    [pinCursorAtNorm]
  );

  const handleTypeFromNotepad = useCallback(
    async (text: string) => {
      const res = await dispatchToolCall(
        'type_text_or_hotkey',
        JSON.stringify({ text }),
        {
          safetyMode,
          requestApproval,
          onDrawElements: handleDrawElements,
          uiaElements: uiaRef.current,
          onGuideStart: guide.start,
          onManageNotepad: handleManageNotepad,
          onTargetActionCompleted: handleAutoUnpinForAction,
          onTargetFlash: () => {},
          simDispatch: {
            openOrFocusApp: () => null,
            clickElement: () => '',
            typeOrHotkey: (typed) => {
              setCursorVisible(true);
              setCursorLabel(`Typed "${(typed ?? text).slice(0, 24)}"`);
              flashCursorActivity('writing', 1400);
              return `Typed "${typed ?? text}"`;
            },
            switchWindowOrDesktop: () => '',
            showSearchResults: () => {},
            addShortcut: () => {},
            refreshWorkspaceFiles: async () => {},
          },
        }
      );

      if (res.summary) {
        setAssistantReply(res.summary);
      }
    },
    [
      flashCursorActivity,
      handleAutoUnpinForAction,
      handleDrawElements,
      handleManageNotepad,
      requestApproval,
      safetyMode,
    ]
  );

  const handleRunAllNotepadSteps = useCallback(
    (np: NotepadDocument) => {
      const activeTab = np.tabs.find((t) => t.id === np.activeTabId) ?? np.tabs[0];
      const content = activeTab?.markdownContent?.trim();
      if (!content) return;
      void runAgentTurn(
        `Follow this notepad on the live device screen and execute or guide me through the next actionable step:\n\n${content}`
      );
    },
    [runAgentTurn]
  );

  const handleInterrupt = useCallback(() => {
    guide.abandon();
    if (pinPicking) {
      setPinPicking(false);
      return;
    }
    if (notepadPickId) {
      setNotepadPickId(null);
      return;
    }
    if (dragGhost) {
      setDragGhost(null);
    }
    holdTalkRef.current.active = false;
    abortRef.current?.abort();
    vadRef.current?.stop({ discard: true });
    vadRef.current = null;
    stopAllSpeech();
    setListening(false);
    setDictating(false);
    setThinking(false);
    setAnnotations([]);
    setVoiceCaption(null);
    setCursorVisible(hasPins);
    setCursorLabel(undefined);
    setCursorActivity(hasPins ? 'pinned' : followCursor ? 'following' : 'idle');
  }, [dragGhost, followCursor, hasPins, notepadPickId, pinPicking]);

  const grabInstantScreenBase64 = useCallback(async (): Promise<string | null> => {
    if (!screenShareEnabled) return null;
    if (snapshotDataUrl?.includes(',')) {
      return snapshotDataUrl.split(',')[1];
    }
    try {
      const ctx = await captureScreenContext(activeProfile?.maxImageEdge ?? 1280, {
        activeWindowTitle: isTauri
          ? 'Native Desktop Overlay'
          : liveStream
          ? 'Live Shared Device Screen'
          : 'Device Screen',
        cursorNorm: osCursorNorm ?? cursorPos,
        uiaElements: uiaRef.current,
        liveVideoElement: liveVideoElRef.current,
      });
      return ctx.screenshotBase64 || null;
    } catch {
      return null;
    }
  }, [activeProfile?.maxImageEdge, cursorPos, isTauri, liveStream, osCursorNorm, screenShareEnabled, snapshotDataUrl]);

  const handleToggleListening = useCallback(async () => {
    if (listening) {
      vadRef.current?.finish();
      vadRef.current = null;
      setListening(false);
      setDictating(false);
      setCursorActivity(followCursor ? 'following' : 'idle');
      return;
    }

    playActivationChime();
    setListening(true);
    setDictating(false);
    setCursorVisible(true);
    setFollowCursor(true);
    setCursorActivity('following');
    setTranscript('');
    showLiveCaption({ mode: 'listening', userText: '', assistantText: '', snapshotCaptured: false });

    let latestTranscript = '';
    let submitted = false;
    const submitOnce = (raw: string) => {
      const cleaned = raw.trim();
      if (!cleaned || submitted) return;
      submitted = true;
      void runAgentTurn(cleaned);
    };

    const handle = await startVoiceCapture({
      audioConfig,
      onProcessing: () => showLiveCaption({ mode: 'listening', userText: 'Transcribing…' }),
      onLevel: setMicLevel,
      onTranscript: (text, isFinal) => {
        latestTranscript = text;
        setTranscript(text);
        showLiveCaption({ mode: 'listening', userText: text });
        if (isFinal && text.trim()) {
          handle.stop({ discard: true });
          submitOnce(text);
        }
      },
      onError: (msg) => {
        setAssistantReply(msg);
        showLiveCaption({ mode: 'speaking', assistantText: msg });
        scheduleCaptionFade(4500);
      },
      onDone: () => {
        setListening(false);
        if (latestTranscript.trim()) {
          submitOnce(latestTranscript);
        } else {
          scheduleCaptionFade(1500);
        }
      },
    });
    vadRef.current = handle;
  }, [audioConfig, followCursor, listening, runAgentTurn, scheduleCaptionFade, showLiveCaption]);

  const startHoldToTalk = useCallback(async () => {
    if (listening) {
      vadRef.current?.finish();
      return;
    }

    holdTalkRef.current = {
      active: true,
      startedAt: performance.now(),
      capturedBase64: null,
      latestTranscript: '',
    };

    playCaptureShutterChime();
    setListening(true);
    setDictating(false);
    setCursorVisible(true);
    setFollowCursor(true);
    setCursorActivity('pointing');
    setTranscript('');
    showLiveCaption({
      mode: 'hold_to_talk',
      userText: '',
      assistantText: '',
      snapshotCaptured: screenShareEnabled,
    });

    void grabInstantScreenBase64().then((b64) => {
      holdTalkRef.current.capturedBase64 = b64;
      if (holdTalkRef.current.active && b64) {
        showLiveCaption({ mode: 'hold_to_talk', snapshotCaptured: true });
      }
    });

    let submitted = false;
    const submitHoldOnce = (raw: string) => {
      const cleaned = raw.trim();
      if (!cleaned || submitted) return;
      submitted = true;
      const snap = holdTalkRef.current.capturedBase64;
      holdTalkRef.current.capturedBase64 = null;
      void runAgentTurn(cleaned, { overrideScreenshotBase64: snap });
    };

    const handle = await startVoiceCapture({
      audioConfig,
      manualHoldMode: true,
      onProcessing: () => showLiveCaption({ mode: 'listening', userText: 'Transcribing…' }),
      onLevel: setMicLevel,
      onTranscript: (text, isFinal) => {
        holdTalkRef.current.latestTranscript = text;
        setTranscript(text);
        showLiveCaption({
          mode: holdTalkRef.current.active ? 'hold_to_talk' : 'listening',
          userText: text,
        });
        if (isFinal && text.trim()) {
          submitHoldOnce(text);
        }
      },
      onError: (msg) => {
        setAssistantReply(msg);
        showLiveCaption({ mode: 'speaking', assistantText: msg });
        scheduleCaptionFade(4500);
      },
      onDone: () => {
        setListening(false);
        holdTalkRef.current.active = false;
        if (holdTalkRef.current.latestTranscript.trim()) {
          submitHoldOnce(holdTalkRef.current.latestTranscript);
        } else if (!submitted) {
          scheduleCaptionFade(1600);
        }
      },
    });
    vadRef.current = handle;
  }, [
    audioConfig,
    grabInstantScreenBase64,
    listening,
    runAgentTurn,
    scheduleCaptionFade,
    screenShareEnabled,
    showLiveCaption,
  ]);

  const finishHoldToTalk = useCallback(() => {
    if (!holdTalkRef.current.active) return;
    const elapsed = performance.now() - holdTalkRef.current.startedAt;
    holdTalkRef.current.active = false;

    if (elapsed < 280) {
      // Short tap gracefully hands off to standard voice captioning
      showLiveCaption({ mode: 'listening' });
      return;
    }

    // Released after holding: finalize recording & run turn with snapped screen context
    setCursorActivity('following');
    vadRef.current?.finish();
  }, [showLiveCaption]);

  const handleToggleDictation = useCallback(async () => {
    if (dictating || listening) {
      vadRef.current?.finish();
      setDictating(false);
      setListening(false);
      return;
    }

    const activeEl = document.activeElement as HTMLElement | null;
    const targetEl = isEditableElement(activeEl)
      ? activeEl
      : lastEditableElRef.current && lastEditableElRef.current.isConnected
      ? lastEditableElRef.current
      : null;
    const targetLabel = describeEditableTarget(targetEl);

    playActivationChime();
    setDictating(true);
    setListening(true);
    setCursorVisible(true);
    setCursorActivity('writing');
    setTranscript('');
    showLiveCaption({
      mode: 'dictating',
      userText: '',
      assistantText: '',
      dictationTargetLabel: targetLabel,
    });

    let latestDictation = '';
    let injected = false;
    const commitDictation = async (raw: string) => {
      const cleaned = cleanDictationTranscript(raw);
      if (!cleaned || injected) return;
      injected = true;

      if (targetEl && targetEl.isConnected) {
        const res = injectTextIntoEditableElement(targetEl, cleaned);
        if (res.ok) {
          playDictationChime();
          setAssistantReply(`Dictated into ${targetLabel}: "${cleaned}"`);
          showLiveCaption({
            mode: 'dictating',
            userText: cleaned,
            assistantText: `Inserted into ${targetLabel}`,
            dictationTargetLabel: targetLabel,
          });
          scheduleCaptionFade(3800);
          return;
        }
      }

      if (isTauri) {
        try {
          await invokeTauri('execute_tool_call', {
            toolName: 'type_text_or_hotkey',
            argsJson: JSON.stringify({ text: cleaned }),
            safetyMode,
          });
          playDictationChime();
          showLiveCaption({
            mode: 'dictating',
            userText: cleaned,
            assistantText: 'Typed into active OS input',
            dictationTargetLabel: 'Active Window',
          });
          scheduleCaptionFade(3800);
          return;
        } catch {
          // fallback to clipboard
        }
      }

      try {
        await navigator.clipboard?.writeText(cleaned);
        playDictationChime();
        setAssistantReply(`Copied dictation to clipboard: "${cleaned}"`);
        showLiveCaption({
          mode: 'dictating',
          userText: cleaned,
          assistantText: 'No editable input focused — copied to clipboard',
          dictationTargetLabel: 'Clipboard',
        });
      } catch {
        setAssistantReply(`Dictated: "${cleaned}"`);
      }
      scheduleCaptionFade(4200);
    };

    const handle = await startVoiceCapture({
      audioConfig,
      onLevel: setMicLevel,
      onTranscript: (text, isFinal) => {
        latestDictation = text;
        setTranscript(text);
        showLiveCaption({
          mode: 'dictating',
          userText: text,
          dictationTargetLabel: targetLabel,
        });
        if (isFinal && text.trim()) {
          handle.stop({ discard: true });
          void commitDictation(text);
        }
      },
      onError: (msg) => {
        setAssistantReply(msg);
        showLiveCaption({ mode: 'speaking', assistantText: msg });
        scheduleCaptionFade(4200);
      },
      onDone: () => {
        setDictating(false);
        setListening(false);
        setCursorActivity(hasPins ? 'pinned' : followCursor ? 'following' : 'idle');
        if (latestDictation.trim()) {
          void commitDictation(latestDictation);
        } else if (!injected) {
          scheduleCaptionFade(1400);
        }
      },
    });
    vadRef.current = handle;
  }, [
    audioConfig,
    dictating,
    followCursor,
    hasPins,
    isTauri,
    listening,
    safetyMode,
    scheduleCaptionFade,
    showLiveCaption,
  ]);

  useEffect(() => {
    const matchesWakeKeyDown = (e: KeyboardEvent) =>
      (wakeShortcut === 'Alt+Space' && e.altKey && e.code === 'Space') ||
      (wakeShortcut === 'Ctrl+Space' && e.ctrlKey && e.code === 'Space') ||
      (wakeShortcut === 'Alt+Shift+A' && e.altKey && e.shiftKey && e.code === 'KeyA');

    const matchesWakeKeyUp = (e: KeyboardEvent) =>
      ((wakeShortcut === 'Alt+Space' || wakeShortcut === 'Ctrl+Space') && e.code === 'Space') ||
      (wakeShortcut === 'Alt+Shift+A' && e.code === 'KeyA');

    const onKeyDown = (e: KeyboardEvent) => {
      if (matchesWakeKeyDown(e)) {
        if (e.repeat) return;
        e.preventDefault();
        void startHoldToTalk();
      } else if (e.altKey && e.code === 'KeyD') {
        if (e.repeat) return;
        e.preventDefault();
        void handleToggleDictation();
      } else if (e.altKey && e.code === 'Digit3') {
        if (e.repeat) return;
        e.preventDefault();
        setExplainerState((prev) => {
          const fallbackPreset =
            activeLessonRef.current?.explainerPreset ??
            (activeLessonRef.current?.topic ? inferPresetForTopic(activeLessonRef.current.topic) : prev.preset);
          const def = EXPLAINER_PRESETS[fallbackPreset];
          return {
            ...prev,
            preset: fallbackPreset,
            title: def.title,
            subtitle: def.subtitle,
            workflowTag: def.workflowTag,
            open: !prev.open,
          };
        });
      } else if (e.altKey && e.code === 'KeyP') {
        e.preventDefault();
        setPinPicking((v) => !v);
      } else if (e.altKey && e.code === 'KeyN') {
        e.preventDefault();
        openBuiltInNotepad();
      } else if (e.altKey && e.code === 'KeyS') {
        e.preventDefault();
        setScreenShareEnabled((v) => !v);
      } else if (e.code === 'Escape' && !approvalRequest) {
        handleInterrupt();
      }
    };

    const onKeyUp = (e: KeyboardEvent) => {
      if (holdTalkRef.current.active && matchesWakeKeyUp(e)) {
        e.preventDefault();
        finishHoldToTalk();
      }
    };

    window.addEventListener('keydown', onKeyDown);
    window.addEventListener('keyup', onKeyUp);
    return () => {
      window.removeEventListener('keydown', onKeyDown);
      window.removeEventListener('keyup', onKeyUp);
    };
  }, [
    approvalRequest,
    finishHoldToTalk,
    handleInterrupt,
    handleToggleDictation,
    openBuiltInNotepad,
    startHoldToTalk,
    wakeShortcut,
  ]);

  // Native Tauri Global Events (OS cursor 45Hz stream, command pointer moves, hotkeys, tray)
  useEffect(() => {
    if (!isTauri) return;
    let unlistenFns: Array<() => void> = [];
    void (async () => {
      const { listen } = await import('@tauri-apps/api/event');
      unlistenFns = await Promise.all([
        listen<{ x: number; y: number }>('aether://os-cursor-move', (ev) => {
          setOsCursorNorm({ x: ev.payload.x, y: ev.payload.y });
        }),
        listen<{ x: number; y: number; activity?: CursorActivityState; label?: string }>(
          'aether://ai-cursor-move',
          (ev) => {
            setCursorPos({ x: ev.payload.x, y: ev.payload.y });
            setCursorLabel(ev.payload.label);
            setCursorVisible(true);
            flashCursorActivity(ev.payload.activity ?? 'clicking', 1400);
          }
        ),
        listen<{ x: number; y: number; button: string }>('aether://cursor-target-flash', (ev) => {
          setTargetFlash({
            point: { x: ev.payload.x, y: ev.payload.y },
            button: ev.payload.button,
            key: Date.now(),
          });
        }),
        listen('aether://hotkey-wake', () => void handleToggleListening()),
        listen('aether://hotkey-screen-share-toggle', () =>
          setScreenShareEnabled((v) => !v)
        ),
        listen('aether://hotkey-escape', () => handleInterrupt()),
        listen<{ action: string }>('aether://tray-action', (ev) => {
          const act = ev.payload.action;
          if (act === 'activate_voice') void handleToggleListening();
          else if (act === 'toggle_screen_share') setScreenShareEnabled((v) => !v);
          else if (act === 'open_settings') setSettingsOpen(true);
          else if (act === 'new_notepad') {
            openBuiltInNotepad();
          }
        }),
      ]);
    })();
    return () => {
      unlistenFns.forEach((fn) => fn());
    };
  }, [flashCursorActivity, handleInterrupt, handleToggleListening, isTauri, openBuiltInNotepad]);

  return (
    <div
      className={`flex h-screen w-screen flex-col overflow-hidden text-slate-100 ${
        isTauri ? 'bg-transparent' : 'bg-slate-950'
      }`}
    >
      {/* Top-Center Tiny Clicky Hub (Ask, Screen, Agents & Settings views) */}
      <TopClickyIsland
        isTauri={isTauri}
        listening={listening}
        dictating={dictating}
        thinking={thinking}
        screenShareEnabled={screenShareEnabled}
        followCursor={followCursor}
        pinnedTargets={pinnedTargets}
        activePinId={activePinId}
        selectedPinColor={selectedPinColor}
        pinPicking={pinPicking}
        hasLiveStream={Boolean(liveStream)}
        hasSnapshot={Boolean(snapshotDataUrl)}
        recording={recording}
        recordingSeconds={recordingSeconds}
        recordedWebmUrl={recordedWebmUrl}
        micLevel={micLevel}
        transcript={transcript}
        assistantReply={assistantReply}
        profiles={profiles}
        activeProfileId={activeProfileId}
        geminiStatus={geminiStatus}
        safetyMode={safetyMode}
        wakeShortcut={wakeShortcut}
        gmailUserEmail={gmailUserEmail}
        agents={spawnedAgents}
        activeLesson={activeLesson}
        teachingMode={teachingMode}
        explainerOpen={explainerState.open}
        onChangeTeachingMode={handleChangeTeachingMode}
        onToggleDictation={() => void handleToggleDictation()}
        onToggle3DExplainer={() =>
          setExplainerState((prev) => {
            const preset =
              activeLesson?.explainerPreset ??
              (activeLesson?.topic ? inferPresetForTopic(activeLesson.topic) : prev.preset);
            const def = EXPLAINER_PRESETS[preset];
            return {
              ...prev,
              preset,
              title: def.title,
              subtitle: def.subtitle,
              workflowTag: def.workflowTag,
              open: !prev.open,
            };
          })
        }
        onStartBuiltInLesson={(lessonId) => handleStartBuiltInLesson(lessonId)}
        onStartTopicLesson={(topic, level) => void handleStartTopicLesson(topic, level)}
        onExplainCurrentScreen={() =>
          void runAgentTurn(
            'Inspect my current screen or active workspace, highlight the key controls with draw_on_screen, and explain what I am looking at clearly.'
          )
        }
        onSubmitPrompt={(text) => void runAgentTurn(text)}
        onWalkNextStep={() =>
          void runAgentTurn(
            'Look at my current device screen, draw an annotation pointing to the exact control I need next, and walk me through the next step.'
          )
        }
        onToggleListening={() => void handleToggleListening()}
        onToggleFollowCursor={() => {
          setFollowCursor((v) => {
            const next = !v;
            setCursorActivity(hasPins ? 'pinned' : next ? 'following' : 'idle');
            return next;
          });
        }}
        onStartPinPick={() => setPinPicking(true)}
        onCancelPinPick={() => setPinPicking(false)}
        onSelectPinColor={setSelectedPinColor}
        onActivatePin={(pinId) => {
          setActivePinId(pinId);
          const match = pinnedTargets.find((p) => p.id === pinId);
          if (match) {
            setCursorPos(match.point);
            setCursorVisible(true);
            setCursorActivity('pinned');
          }
        }}
        onUpdatePinTarget={(pinId, patch) => {
          setPinnedTargets((prev) =>
            prev.map((p) => (p.id === pinId ? { ...p, ...patch } : p))
          );
        }}
        onRemovePin={handleRemovePin}
        onClearAllPins={handleClearAllPins}
        onToggleScreenShare={() => setScreenShareEnabled((v) => !v)}
        onShareRealScreen={() => {
          if (liveStream) stopScreenShare();
          else void startScreenShare();
        }}
        onToggleRecording={toggleRecording}
        onUploadScreenImage={handleUploadScreenImage}
        onClearSnapshot={() => setSnapshotDataUrl(null)}
        onNewNotepad={openBuiltInNotepad}
        onInterrupt={handleInterrupt}
        onSelectProfile={(id) => {
          setActiveProfileId(id);
          localStorage.setItem(STORAGE_ACTIVE_PROFILE_KEY, id);
        }}
        onUpdateProfiles={(next, activeId) => {
          setProfiles(next);
          setActiveProfileId(activeId);
          persistProfiles(next, profiles);
          localStorage.setItem(STORAGE_ACTIVE_PROFILE_KEY, activeId);
        }}
        onSaveSafety={(nextMode) => {
          setSafetyMode(nextMode);
          localStorage.setItem(STORAGE_SAFETY_KEY, nextMode);
          setTeachingMode(nextMode === 'tutor_only' ? 'tutor' : 'copilot');
        }}
        onSaveWakeShortcut={setWakeShortcut}
        onOpenFullSettings={() => setSettingsOpen(true)}
        onOpenFullAgents={() => setAgentsDrawerOpen(true)}
        onGmailChanged={setGmailUserEmail}
        onSpawnQuickAgent={(goal, connector) =>
          void executeSpawnedAgent({
            name: `${connector.toUpperCase()} Voice Agent`,
            goal,
            connector,
            status: 'running',
            steps: ['Launched from Clicky Agents view'],
          })
        }
        onRerunAgent={handleRerunAgent}
        onFocusAgentNotepad={handleFocusAgentNotepad}
        onBoundsChange={(rect) => registerInteractiveBounds('top_island', rect)}
      />

      {/* Clean Unobstructed Device Screen Surface & First-Run Interactive Teaching Sandbox */}
      <LiveDeviceScreenStage
        isTauri={isTauri}
        liveStream={liveStream}
        snapshotDataUrl={snapshotDataUrl}
        activeLessonId={activeLesson?.active ? activeLesson.id : null}
        sandboxRunCount={sandboxRunCount}
        sandboxDropped={sandboxDropped}
        onSandboxDropChange={setSandboxDropped}
        onSandboxInteraction={handleSandboxInteraction}
        onStartDemoLesson={(lessonId) =>
          handleStartBuiltInLesson(lessonId ?? 'lesson_screen_basics')
        }
        onTeachCustomTopic={(topic, level) => void handleStartTopicLesson(topic, level)}
        onShareRealScreen={() => void startScreenShare()}
        onOpenNotepad={openBuiltInNotepad}
        onToggle3DExplainer={() => open3DExplainer(explainerState.preset)}
        onStageUiaChange={handleStageUiaChange}
        onUploadScreenImage={handleUploadScreenImage}
        onVideoElementReady={handleVideoElementReady}
        onStageBoundsChange={handleStageBoundsChange}
        onContextMenu={(e) => {
          e.preventDefault();
          setCursorContextMenu({ x: e.clientX, y: e.clientY, key: Date.now() });
        }}
      />

      {/* Precision SVG Annotation Layer & Coexisting Crimson Companion Cursor */}
      <AnnotationLayer
        elements={annotations}
        bounds={viewport}
        hoverRegion={hoverRegion}
      />
      <AICursor
        position={cursorPos}
        osCursorNorm={osCursorNorm}
        pinnedTargets={pinnedTargets}
        activePinId={activePinId}
        uiaElements={uiaElements}
        label={cursorLabel}
        visible={cursorVisible}
        followCursor={followCursor}
        activated={listening || thinking}
        activityState={cursorActivity}
        bounds={viewport}
        targetFlash={targetFlash}
        dragGhost={dragGhost}
        voiceCaption={voiceCaption}
        externalContextMenu={cursorContextMenu}
        onJumpToSearch={handleJumpToSearch}
        onResetPosition={handleResetPosition}
        onHideCursor={handleHideCursor}
        onStartPinPick={() => setPinPicking(true)}
        onActivatePin={(pinId) => {
          setActivePinId(pinId);
          const match = pinnedTargets.find((p) => p.id === pinId);
          if (match) {
            setCursorPos(match.point);
            setCursorVisible(true);
            setCursorActivity('pinned');
          }
        }}
        onUnpinAll={handleClearAllPins}
        onStartDrag={handleStartInteractiveDrag}
        onReleaseDrag={handleReleaseDrag}
        onContextualUiaAction={(action) => void handleContextualUiaAction(action)}
        onOpenNotepad={openBuiltInNotepad}
        onPinCaptionToNotepad={handlePinCaptionToNotepad}
        onDismissCaption={() => setVoiceCaption(null)}
        onStartDictation={() => void handleToggleDictation()}
        onToggle3DExplainer={() =>
          setExplainerState((prev) => ({ ...prev, open: !prev.open }))
        }
        onMenuBoundsChange={(rect) => registerInteractiveBounds('cursor_context_menu', rect)}
        resetSignal={cursorResetSignal}
      />

      {/* Screen Pin Target Crosshair Overlay */}
      {pinPicking && (
        <div
          role="button"
          tabIndex={-1}
          aria-label="Click any screen element to pin Clicky"
          onClick={(e) => {
            e.stopPropagation();
            const norm = pixelToNorm(e.clientX, e.clientY, viewport);
            pinCursorAtNorm(norm, undefined, undefined, undefined, selectedPinColor);
            setPinPicking(false);
          }}
          className="fixed inset-0 z-[45] cursor-crosshair bg-black/10"
        >
          <div
            onClick={(e) => e.stopPropagation()}
            className="fixed top-12 left-1/2 -translate-x-1/2 flex flex-wrap items-center justify-center gap-2 rounded-2xl border border-white/15 bg-neutral-950/95 px-3 py-1.5 text-xs text-slate-100 shadow-xl backdrop-blur-md"
          >
            <div className="flex items-center gap-1">
              {PIN_COLOR_LIST.map((preset) => {
                const selected = selectedPinColor === preset.key;
                return (
                  <button
                    key={preset.key}
                    type="button"
                    onClick={() => setSelectedPinColor(preset.key)}
                    className={`inline-flex items-center gap-1.5 rounded-lg border px-2 py-0.5 text-[11px] font-medium transition-colors whitespace-nowrap ${
                      selected
                        ? preset.badgeClass
                        : 'border-white/10 bg-white/5 text-slate-300 hover:bg-white/10 hover:text-white'
                    }`}
                  >
                    <span className={`h-2 w-2 rounded-full ${preset.dotClass}`} aria-hidden="true" />
                    <span>{preset.shortLabel}</span>
                  </button>
                );
              })}
            </div>
            <span className="h-3.5 w-px bg-white/12" aria-hidden="true" />
            <span className="text-[11px] text-slate-300 whitespace-nowrap">
              Click element to pin · Esc to cancel
            </span>
          </div>
        </div>
      )}

      {/* Screen Element Picker Overlay for Built-In Notepad Link UI */}
      {notepadPickId && (
        <div
          role="button"
          tabIndex={-1}
          aria-label="Click any screen element to link it to notepad"
          onClick={(e) => {
            e.stopPropagation();
            const norm = pixelToNorm(e.clientX, e.clientY, viewport);
            const candidates = uiaRef.current.filter(
              (el) =>
                norm.x >= el.rect.x &&
                norm.x <= el.rect.x + el.rect.w &&
                norm.y >= el.rect.y &&
                norm.y <= el.rect.y + el.rect.h
            );
            const matchedUia =
              candidates.length > 0
                ? candidates.reduce((best, cur) =>
                    cur.rect.w * cur.rect.h < best.rect.w * best.rect.h ? cur : best
                  )
                : null;

            const rect: NormalizedRect = matchedUia
              ? matchedUia.rect
              : {
                  x: Math.max(0, Math.min(920, norm.x - 40)),
                  y: Math.max(0, Math.min(960, norm.y - 20)),
                  w: 80,
                  h: 40,
                };
            const label =
              matchedUia?.name?.trim() ||
              `Screen Control (${Math.round(norm.x)}, ${Math.round(norm.y)})`;

            setNotepads((prev) =>
              prev.map((np) =>
                np.id === notepadPickId ? appendLinkedStepToNotepad(np, label, rect) : np
              )
            );
            const center = rectCenterNorm(rect);
            cursorPosRef.current = center;
            setCursorPos(center);
            setCursorVisible(true);
            setCursorLabel(`Linked: ${label.slice(0, 28)}`);
            setHoverRegion(rect);
            setTargetFlash({ point: center, button: 'left', key: Date.now() });
            flashCursorActivity('pointing', 1400);
            window.setTimeout(() => {
              setHoverRegion((curr) => (curr === rect ? null : curr));
            }, 1400);
            setNotepadPickId(null);
          }}
          className="fixed inset-0 z-[45] cursor-crosshair bg-black/10"
        >
          <div
            onClick={(e) => e.stopPropagation()}
            className="fixed top-12 left-1/2 -translate-x-1/2 inline-flex items-center gap-2 rounded-2xl border border-white/15 bg-neutral-950/95 px-3.5 py-1.5 text-xs text-slate-100 shadow-xl backdrop-blur-md"
          >
            <span className="h-2 w-2 rounded-full bg-[#A93A32]" aria-hidden="true" />
            <span className="whitespace-nowrap">
              Click any screen element to link to notepad · Esc to cancel
            </span>
          </div>
        </div>
      )}

      {/* HeyClicky Built-in Graph-Paper Floating Notepads */}
      {notepads.map((np) => (
        <FloatingNotepad
          key={np.id}
          notepad={np}
          pickingUi={notepadPickId === np.id}
          onChange={(updated) =>
            setNotepads((prev) => prev.map((n) => (n.id === updated.id ? updated : n)))
          }
          onClose={(id) => {
            if (notepadPickId === id) setNotepadPickId(null);
            const closing = notepads.find((n) => n.id === id);
            if (closing?.reviewDraft) {
              const pending = pendingNotepadApprovalsRef.current.get(closing.reviewDraft.approvalId);
              if (pending) {
                pendingNotepadApprovalsRef.current.delete(closing.reviewDraft.approvalId);
                pending.resolve({ approved: false });
              }
            }
            setNotepads((prev) => prev.filter((n) => n.id !== id));
            registerInteractiveBounds(`notepad_${id}`, null);
          }}
          onHoverRegion={setHoverRegion}
          onBoundsChange={(id, rect) => registerInteractiveBounds(`notepad_${id}`, rect)}
          onStartLinkUi={(id) =>
            setNotepadPickId((curr) => (curr === id ? null : id))
          }
          onPointStep={handlePointNotepadStep}
          onExecuteStep={(stepText, rect) => void handleExecuteNotepadStep(stepText, rect)}
          onPinStep={handlePinNotepadStep}
          onTypeToScreen={(text) => void handleTypeFromNotepad(text)}
          onRunAllSteps={handleRunAllNotepadSteps}
          onConfirmReviewDraft={handleConfirmReviewDraft}
          onDiscardReviewDraft={handleDiscardReviewDraft}
          onExported={({ locationLabel }) => {
            setAssistantReply(`Exported Markdown note -> ${locationLabel}`);
          }}
        />
      ))}

      {/* Interactive 3D Visual Explainer Floating Card */}
      <Explainer3DCard
        state={explainerState}
        onChangePreset={(preset) => {
          const def = EXPLAINER_PRESETS[preset];
          setExplainerState((prev) => ({
            ...prev,
            preset,
            title: def.title,
            subtitle: def.subtitle,
            workflowTag: def.workflowTag,
            selectedPartId: null,
            highlightedPartId: null,
          }));
        }}
        onChangeExploded={(exploded) =>
          setExplainerState((prev) => ({ ...prev, exploded }))
        }
        onSelectPart={(selectedPartId) =>
          setExplainerState((prev) => ({ ...prev, selectedPartId }))
        }
        onPinToNotepad={handlePin3DToNotepad}
        onClose={() => setExplainerState((prev) => ({ ...prev, open: false }))}
        onBoundsChange={(rect) => registerInteractiveBounds('explainer_3d_card', rect)}
      />

      {/* Step-by-Step Screen Assistance & Teaching Deck */}
      <TeachingDeck
        lesson={activeLesson}
        mode={teachingMode}
        onChangeMode={handleChangeTeachingMode}
        onSelectStep={handleSelectTeachingStep}
        onHighlightStep={highlightTeachingStep}
        onTryStepWithClicky={(step) => void handleTryStepWithClicky(step)}
        onToggleStepComplete={handleToggleTeachingStepComplete}
        onOpenLessonInNotepad={handleOpenLessonInNotepad}
        onOpen3DExplainer={(preset) => open3DExplainer(preset)}
        onClose={() => {
          setActiveLesson(null);
          setAnnotations([]);
          registerInteractiveBounds('teaching_deck', null);
        }}
        onBoundsChange={(rect) => registerInteractiveBounds('teaching_deck', rect)}
      />

      {/* Voice-Spawned Agents, History & Schedules (General AI / Gmail / Workspace / Web) */}
      <AgentsIntegrationsDrawer
        open={agentsDrawerOpen}
        gmailUserEmail={gmailUserEmail}
        agents={spawnedAgents}
        schedules={agentSchedules}
        listening={listening}
        transcript={transcript}
        micLevel={micLevel}
        onClose={() => setAgentsDrawerOpen(false)}
        onGmailChanged={setGmailUserEmail}
        onToggleVoiceSpawn={() => void handleToggleListening()}
        onSpawnQuickAgent={(goal, connector) =>
          void executeSpawnedAgent({
            name: `${connector.toUpperCase()} Voice Agent`,
            goal,
            connector,
            status: 'running',
            steps: ['Launched from Agents & Apps panel'],
          })
        }
        onRerunAgent={handleRerunAgent}
        onFocusAgentNotepad={handleFocusAgentNotepad}
        onCreateSchedule={handleCreateSchedule}
        onToggleSchedule={handleToggleSchedule}
        onRunScheduleNow={handleRunScheduleNow}
        onDeleteSchedule={handleDeleteSchedule}
        onClearHistory={handleClearHistory}
      />

      {/* Action / File Overwrite / Email Approval Toast */}
      <ActionApprovalToast request={approvalRequest} />

      {/* Universal OpenAI-Compatible Provider, Built-in Gemini, Audio & Safety Hub */}
      <SettingsModal
        open={settingsOpen}
        profiles={profiles}
        activeProfileId={activeProfileId}
        geminiStatus={geminiStatus}
        autoFallbackToGemini={autoFallbackToGemini}
        audioConfig={audioConfig}
        safetyMode={safetyMode}
        wakeShortcut={wakeShortcut}
        onClose={() => setSettingsOpen(false)}
        onToggleAutoFallback={(enabled) => {
          setAutoFallbackToGemini(enabled);
          localStorage.setItem(STORAGE_GEMINI_FALLBACK_KEY, enabled ? 'true' : 'false');
        }}
        onSaveProfiles={(next, activeId) => {
          setProfiles(next);
          setActiveProfileId(activeId);
          persistProfiles(next, profiles);
          localStorage.setItem(STORAGE_ACTIVE_PROFILE_KEY, activeId);
        }}
        onSaveAudio={(nextAudio) => {
          setAudioConfig(nextAudio);
          if (isTauri) {
            // Native: voice keys live in Credential Manager.
            const stored = { ...nextAudio, ttsApiKey: '', sttApiKey: '' };
            void Promise.all([
              nextAudio.ttsApiKey?.trim() && invokeTauri('save_secret', { keyId: 'audio:tts', value: nextAudio.ttsApiKey }),
              nextAudio.sttApiKey?.trim() && invokeTauri('save_secret', { keyId: 'audio:stt', value: nextAudio.sttApiKey }),
            ]).then(() => localStorage.setItem(STORAGE_AUDIO_KEY, JSON.stringify(stored)));
          } else {
            localStorage.setItem(STORAGE_AUDIO_KEY, JSON.stringify(nextAudio));
          }
        }}
        onSaveSafety={(nextMode) => {
          setSafetyMode(nextMode);
          localStorage.setItem(STORAGE_SAFETY_KEY, nextMode);
        }}
        onSaveWakeShortcut={setWakeShortcut}
      />
    </div>
  );
}
