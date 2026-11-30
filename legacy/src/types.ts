export interface NormalizedPoint {
  x: number; // 0..1000
  y: number; // 0..1000
}

export interface NormalizedRect {
  x: number; // 0..1000
  y: number; // 0..1000
  w: number; // 0..1000
  h: number; // 0..1000
}

export interface PixelRect {
  x: number;
  y: number;
  w: number;
  h: number;
}

export type ProviderKind = 'gemini' | 'custom' | 'ollama' | 'lmstudio' | 'bionic' | 'llamacpp';

export interface ProviderCapabilities {
  vision: boolean;
  nativeTools: boolean;
  compactPrompt: boolean;
}

export interface ProviderProfile {
  id: string;
  name: string;
  kind: ProviderKind;
  baseUrl: string;
  apiKey?: string;
  customHeaders: Record<string, string>;
  selectedModel: string;
  availableModels: string[];
  capabilities: ProviderCapabilities;
  maxImageEdge: 768 | 1280 | 1568;
  realtimeWsEnabled: boolean;
}

export interface GeminiStatusInfo {
  configured: boolean;
  audioReady?: boolean;
  defaultModel: string;
  models: string[];
}

export interface DiscoveredServer {
  kind: ProviderKind;
  name: string;
  baseUrl: string;
  reachable: boolean;
  models: string[];
  latencyMs?: number;
}

export interface AudioConfig {
  sttMode: 'openai_compat' | 'native' | 'gemini';
  sttBaseUrl: string;
  sttModel: string;
  sttApiKey?: string;
  ttsMode: 'openai_compat' | 'native' | 'gemini';
  ttsBaseUrl: string;
  ttsModel: string;
  ttsVoice: string;
  ttsApiKey?: string;
  geminiVoice?: 'Kore' | 'Puck' | 'Charon' | 'Fenrir' | 'Zephyr';
  realtimeWsEnabled: boolean;
}

export type VoiceCaptionMode =
  | 'idle'
  | 'listening'
  | 'hold_to_talk'
  | 'dictating'
  | 'thinking'
  | 'speaking';

export interface VoiceCaptionState {
  mode: VoiceCaptionMode;
  userText: string;
  assistantText: string;
  snapshotCaptured?: boolean;
  dictationTargetLabel?: string;
  updatedAt: number;
}

export type ExplainerPresetId =
  | 'blender_lighting_rig'
  | 'css_box_stack'
  | 'figma_autolayout'
  | 'email_workflow_pipeline';

export interface ExplainerPartInfo {
  id: string;
  label: string;
  role: string;
  summary: string;
  shortcutOrTip?: string;
  accentHex: string;
  linkedRect?: NormalizedRect;
}

export interface ExplainerState {
  id: string;
  preset: ExplainerPresetId;
  title: string;
  subtitle: string;
  workflowTag: 'coding' | 'creative' | 'productivity';
  exploded: number;
  selectedPartId?: string | null;
  highlightedPartId?: string | null;
  open: boolean;
}

export type SafetyMode = 'voice_auto' | 'confirm_every' | 'tutor_only';

export type DrawElement =
  | { type: 'pointer'; x: number; y: number; label?: string; color?: string }
  | { type: 'box'; x: number; y: number; w: number; h: number; label?: string; color?: string }
  | { type: 'arrow'; from_x: number; from_y: number; to_x: number; to_y: number; label?: string; color?: string }
  | { type: 'circle'; x: number; y: number; radius: number; label?: string; color?: string }
  | { type: 'clear' };

export interface LinkedRegion {
  itemIndex: number;
  rect: NormalizedRect;
}

export interface NotepadTab {
  id: string;
  title: string;
  markdownContent: string;
  linkedRegions?: LinkedRegion[];
}

export type EditableApprovalKind = 'email' | 'workspace_files' | 'parameters';

export interface NotepadReviewDraft {
  approvalId: string;
  kind: EditableApprovalKind;
  toolName: string;
  actionSummary: string;
  recipientOrTarget?: string;
  subjectOrPath?: string;
}

export interface NotepadDocument {
  id: string;
  title: string;
  tabs: NotepadTab[];
  activeTabId: string;
  position: { x: number; y: number };
  size: { w: number; h: number };
  reviewDraft?: NotepadReviewDraft;
}

export interface UiaElementSummary {
  id: string;
  name: string;
  controlType: string;
  rect: NormalizedRect;
}

export interface ScreenContextPayload {
  screenshotBase64: string;
  widthPx: number;
  heightPx: number;
  originX: number;
  originY: number;
  scaleFactor: number;
  activeWindowTitle: string;
  cursorNorm: NormalizedPoint;
  uiaElements: UiaElementSummary[];
}

export interface ParsedToolCall {
  id: string;
  name: string;
  argumentsJson: string;
}

export interface ToolResult {
  ok: boolean;
  summary: string;
  requiresApproval?: boolean;
  approvalReason?: string;
  data?: unknown;
}

export interface ApprovalDecision {
  approved: boolean;
  editedArgsJson?: string;
}

export interface ApprovalRequest {
  id: string;
  toolName: string;
  argsJson: string;
  reason: string;
  targetPoint?: NormalizedPoint;
  isOverwrite?: boolean;
  editableKind?: EditableApprovalKind;
  draftFields?: Record<string, string>;
  onSendToNotepad?: (fields: Record<string, string>) => void;
  resolve: (decision: ApprovalDecision) => void;
}

export type ScreenCaptureMode = 'none' | 'native_desktop' | 'browser_stream' | 'image_snapshot';

export type CursorActivityState =
  | 'idle'
  | 'following'
  | 'pinned'
  | 'pointing'
  | 'drawing'
  | 'writing'
  | 'clicking'
  | 'dragging';

export interface DragGhostState {
  sourcePoint: NormalizedPoint;
  targetPoint?: NormalizedPoint;
  elementLabel?: string;
  sourceRect?: NormalizedRect;
  interactive?: boolean;
}

export type PinColorKey = 'rose' | 'emerald' | 'blue' | 'amber' | 'violet';

export interface PinnedCursorTarget {
  id: string;
  point: NormalizedPoint;
  label: string;
  color: PinColorKey;
  category?: string;
  uiaElementId?: string;
  rect?: NormalizedRect;
  pinnedAt: number;
}

export type VoiceAgentActionHint =
  | 'summarize_inbox'
  | 'search_gmail'
  | 'draft_email'
  | 'send_email'
  | 'web_search'
  | 'workspace_summary'
  | 'general_task'
  | 'screen_guide'
  | 'create_files';

export type AgentConnectorKind = 'general' | 'gmail' | 'workspace' | 'web';

export interface SpawnedAgent {
  id: string;
  name: string;
  goal: string;
  connector: AgentConnectorKind;
  status: 'running' | 'awaiting_approval' | 'completed' | 'error';
  steps: string[];
  output?: string;
  needsAuth?: 'gmail';
  notepadId?: string;
  actionHint?: VoiceAgentActionHint;
  providerUsed?: string;
  scheduleId?: string;
  params?: {
    query?: string;
    to?: string;
    subject?: string;
    body?: string;
    title?: string;
    content?: string;
  };
  createdAt: number;
  completedAt?: number;
}

export type ScheduleCadence =
  | 'every_15m'
  | 'hourly'
  | 'daily'
  | 'weekdays'
  | 'custom_minutes';

export interface AgentSchedule {
  id: string;
  label: string;
  goalPrompt: string;
  connector: AgentConnectorKind;
  cadence: ScheduleCadence;
  intervalMinutes: number;
  timeOfDay?: string;
  enabled: boolean;
  createdAt: number;
  lastRunAt?: number;
  nextRunAt: number;
  runCount: number;
}

export interface GmailMessageSummary {
  id: string;
  subject: string;
  from: string;
  snippet: string;
}

export interface SearchResultItem {
  title: string;
  url: string;
  snippet: string;
}

export interface ShortcutItem {
  name: string;
  target: string;
  arguments?: string;
  hotkey?: string;
  location: 'desktop' | 'start_menu';
  createdAt: string;
}

export interface ChatTurnMessage {
  id: string;
  role: 'user' | 'assistant' | 'tool';
  content: string;
  toolCalls?: ParsedToolCall[];
  timestamp: number;
}

export type TeachingLevel = 'beginner' | 'guided' | 'concise';
export type TeachingMode = 'tutor' | 'copilot';

export interface TeachingStep {
  id: string;
  title: string;
  instruction: string;
  whyItMatters: string;
  shortcutHint?: string;
  formula?: string;
  targetElementId?: string;
  expectedAction?: 'click_target' | 'drag_target' | 'pin_target' | 'open_notepad' | 'manual';
  annotations: DrawElement[];
  completed?: boolean;
}

export interface TeachingLesson {
  id: string;
  title: string;
  subtitle: string;
  topic: string;
  source: 'built_in' | 'ai_screen' | 'custom';
  level: TeachingLevel;
  explainerPreset?: ExplainerPresetId;
  steps: TeachingStep[];
  currentStepIndex: number;
  active: boolean;
}

