import { useEffect, useState } from 'react';
import {
  Bot,
  CalendarClock,
  CheckCircle2,
  ChevronDown,
  ChevronUp,
  History,
  LogOut,
  Mail,
  Mic,
  MicOff,
  Pause,
  Play,
  RefreshCw,
  RotateCcw,
  StickyNote,
  Trash2,
  X,
} from 'lucide-react';
import type {
  AgentConnectorKind,
  AgentSchedule,
  GmailMessageSummary,
  ScheduleCadence,
  SpawnedAgent,
} from '../types';
import {
  formatCountdown,
  formatScheduleCadence,
} from '../lib/agentStorage';
import {
  listRecentGmailMessages,
  signInWithGmail,
  signOutGmail,
} from '../lib/gmailAuth';

type DrawerTab = 'spawn' | 'history' | 'schedules';

interface AgentsIntegrationsDrawerProps {
  open: boolean;
  gmailUserEmail: string | null;
  agents: SpawnedAgent[];
  schedules: AgentSchedule[];
  listening: boolean;
  transcript: string;
  micLevel: number;
  onClose: () => void;
  onGmailChanged: (email: string | null) => void;
  onToggleVoiceSpawn: () => void;
  onSpawnQuickAgent: (goal: string, connector: AgentConnectorKind) => void;
  onRerunAgent: (agentId: string) => void;
  onFocusAgentNotepad: (notepadId: string) => void;
  onCreateSchedule: (params: {
    label: string;
    goalPrompt: string;
    connector: AgentConnectorKind;
    cadence: ScheduleCadence;
    intervalMinutes?: number;
    timeOfDay?: string;
  }) => void;
  onToggleSchedule: (scheduleId: string) => void;
  onRunScheduleNow: (scheduleId: string) => void;
  onDeleteSchedule: (scheduleId: string) => void;
  onClearHistory: () => void;
}

const VOICE_AGENT_RECIPES: Array<{
  label: string;
  goal: string;
  connector: AgentConnectorKind;
}> = [
  {
    label: 'Research & Open Guide',
    goal: 'Create a structured action checklist for launching a desktop app update',
    connector: 'general',
  },
  {
    label: 'Generate Workspace Code',
    goal: 'Create workspace helper script notes.md documenting setup steps',
    connector: 'workspace',
  },
  {
    label: 'Summarize Unread Gmail',
    goal: 'Summarize unread Gmail messages',
    connector: 'gmail',
  },
  {
    label: 'Draft Email (Editable)',
    goal: 'Send an email to alex@example.com about Release Notes saying Ready for review',
    connector: 'gmail',
  },
  {
    label: 'Research Web Topic',
    goal: 'Search the web for Tauri v2 tray icon best practices',
    connector: 'web',
  },
  {
    label: 'Draft Action Plan',
    goal: 'Create a prioritized weekly execution plan in my notepad',
    connector: 'general',
  },
];

function formatTimestamp(ms: number): string {
  try {
    return new Date(ms).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' });
  } catch {
    return '';
  }
}

export function AgentsIntegrationsDrawer({
  open,
  gmailUserEmail,
  agents,
  schedules,
  listening,
  transcript,
  micLevel,
  onClose,
  onGmailChanged,
  onToggleVoiceSpawn,
  onSpawnQuickAgent,
  onRerunAgent,
  onFocusAgentNotepad,
  onCreateSchedule,
  onToggleSchedule,
  onRunScheduleNow,
  onDeleteSchedule,
  onClearHistory,
}: AgentsIntegrationsDrawerProps) {
  const [drawerTab, setDrawerTab] = useState<DrawerTab>('spawn');
  const [expandedAgentId, setExpandedAgentId] = useState<string | null>(null);
  const [nowTick, setNowTick] = useState(() => Date.now());

  const [gmailMessages, setGmailMessages] = useState<GmailMessageSummary[]>([]);
  const [gmailLoading, setGmailLoading] = useState(false);
  const [gmailError, setGmailError] = useState<string | null>(null);

  const [agentGoalInput, setAgentGoalInput] = useState('');
  const [agentConnector, setAgentConnector] = useState<AgentConnectorKind>('general');
  const [cadenceOption, setCadenceOption] = useState<'once' | ScheduleCadence>('once');
  const [scheduleTimeOfDay, setScheduleTimeOfDay] = useState('09:00');

  useEffect(() => {
    if (!open || drawerTab !== 'schedules') return;
    setNowTick(Date.now());
    const id = window.setInterval(() => setNowTick(Date.now()), 15_000);
    return () => window.clearInterval(id);
  }, [open, drawerTab]);

  if (!open) return null;

  const handleGoogleLogin = async (retryAgentId?: string) => {
    setGmailLoading(true);
    setGmailError(null);
    try {
      const { user } = await signInWithGmail();
      onGmailChanged(user.email || 'Connected');
      if (retryAgentId) {
        onRerunAgent(retryAgentId);
      } else {
        const msgs = await listRecentGmailMessages(4);
        setGmailMessages(msgs);
      }
    } catch (err) {
      setGmailError(err instanceof Error ? err.message : 'Google Sign-In failed');
    } finally {
      setGmailLoading(false);
    }
  };

  const handleLoadGmail = async () => {
    setGmailLoading(true);
    setGmailError(null);
    try {
      const msgs = await listRecentGmailMessages(5);
      setGmailMessages(msgs);
    } catch (err) {
      setGmailError(err instanceof Error ? err.message : 'Failed loading Gmail');
    } finally {
      setGmailLoading(false);
    }
  };

  const handleSpawnOrScheduleSubmit = (e: React.FormEvent) => {
    e.preventDefault();
    const goal = agentGoalInput.trim();
    if (!goal) return;

    if (cadenceOption === 'once') {
      onSpawnQuickAgent(goal, agentConnector);
    } else {
      onCreateSchedule({
        label: goal.slice(0, 48),
        goalPrompt: goal,
        connector: agentConnector,
        cadence: cadenceOption,
        timeOfDay:
          cadenceOption === 'daily' || cadenceOption === 'weekdays'
            ? scheduleTimeOfDay
            : undefined,
      });
      setDrawerTab('schedules');
    }
    setAgentGoalInput('');
  };

  const renderAgentCard = (ag: SpawnedAgent, showFullSteps = false) => {
    const isExpanded = showFullSteps || expandedAgentId === ag.id;
    return (
      <div
        key={ag.id}
        className="rounded-lg border border-slate-800 bg-slate-900/70 p-3 text-xs"
      >
        <div className="flex items-center justify-between gap-2">
          <div className="min-w-0">
            <div className="truncate font-semibold text-white">{ag.name}</div>
            <div className="mt-0.5 font-mono text-[10px] text-slate-400 tabular-nums">
              {ag.connector}
              {ag.providerUsed ? ` · ${ag.providerUsed}` : ''}
              {` · ${formatTimestamp(ag.createdAt)}`}
            </div>
          </div>
          <span
            className={`font-mono text-[11px] shrink-0 ${
              ag.status === 'completed'
                ? 'text-emerald-400'
                : ag.status === 'error'
                ? 'text-rose-400'
                : ag.status === 'awaiting_approval'
                ? 'text-amber-300'
                : 'text-blue-400'
            }`}
          >
            {ag.status === 'awaiting_approval' ? 'awaiting review' : ag.status}
          </span>
        </div>

        <p className="mt-1.5 text-slate-300">{ag.goal}</p>

        {ag.output && (
          <p className="mt-1 text-[11px] text-slate-400">{ag.output}</p>
        )}

        {ag.steps.length > 0 && (
          <div className="mt-2 border-t border-slate-800 pt-2">
            {!showFullSteps && ag.steps.length > 2 && (
              <button
                type="button"
                onClick={() => setExpandedAgentId(isExpanded ? null : ag.id)}
                className="mb-1 inline-flex items-center gap-1 text-[10px] font-medium text-slate-400 hover:text-slate-200"
              >
                {isExpanded ? <ChevronUp className="h-3 w-3" /> : <ChevronDown className="h-3 w-3" />}
                <span className="tabular-nums">
                  {isExpanded ? 'Hide steps' : `${ag.steps.length} step(s)`}
                </span>
              </button>
            )}
            <ul className="space-y-0.5 font-mono text-[11px] text-slate-300">
              {(isExpanded ? ag.steps : ag.steps.slice(-2)).map((st, idx) => (
                <li key={idx}>· {st}</li>
              ))}
            </ul>
          </div>
        )}

        <div className="mt-2.5 flex flex-wrap items-center gap-1.5">
          {ag.needsAuth === 'gmail' && !gmailUserEmail && (
            <button
              type="button"
              onClick={() => void handleGoogleLogin(ag.id)}
              className="inline-flex items-center gap-1.5 rounded-md border border-slate-300 bg-white px-2.5 py-1 text-[11px] font-medium text-slate-900 hover:bg-slate-100 whitespace-nowrap shrink-0"
            >
              <Mail className="h-3 w-3 text-blue-600" />
              <span>Sign in &amp; Run</span>
            </button>
          )}
          {ag.notepadId && (
            <button
              type="button"
              onClick={() => onFocusAgentNotepad(ag.notepadId!)}
              className="inline-flex items-center gap-1 rounded-md border border-slate-700 bg-slate-800 px-2 py-1 text-[11px] font-medium text-slate-200 hover:bg-slate-700 whitespace-nowrap shrink-0"
            >
              <StickyNote className="h-3 w-3 text-amber-300" />
              <span>Open Note</span>
            </button>
          )}
          <button
            type="button"
            onClick={() => onRerunAgent(ag.id)}
            className="inline-flex items-center gap-1 rounded-md border border-slate-700 bg-slate-800 px-2 py-1 text-[11px] font-medium text-slate-300 hover:bg-slate-700 hover:text-white whitespace-nowrap shrink-0"
          >
            <RotateCcw className="h-3 w-3" />
            <span>Re-run</span>
          </button>
        </div>
      </div>
    );
  };

  return (
    <div className="fixed inset-y-0 right-0 z-50 flex w-[min(480px,95vw)] flex-col border-l border-slate-800 bg-slate-900/96 text-slate-100 shadow-2xl backdrop-blur-xl">
      {/* Header */}
      <div className="flex items-center justify-between border-b border-slate-800 px-5 py-4">
        <div>
          <h2 className="font-display text-base font-semibold text-white">
            AI Agents &amp; Connected Apps
          </h2>
          <p className="text-xs text-slate-400">
            General tasks, Gmail, Workspace &amp; Web — saved locally with schedules.
          </p>
        </div>
        <button
          type="button"
          onClick={onClose}
          className="rounded-lg p-1.5 text-slate-400 hover:bg-slate-800 hover:text-white"
          aria-label="Close panel"
        >
          <X className="h-4 w-4" />
        </button>
      </div>

      {/* Navigation Tabs */}
      <div className="flex items-center gap-1 border-b border-slate-800 px-5 py-2.5 text-xs">
        <button
          type="button"
          onClick={() => setDrawerTab('spawn')}
          className={`inline-flex items-center gap-1.5 rounded-lg px-3 py-1.5 font-medium transition-colors whitespace-nowrap shrink-0 ${
            drawerTab === 'spawn'
              ? 'bg-slate-800 text-white'
              : 'text-slate-400 hover:text-slate-200'
          }`}
        >
          <Bot className="h-3.5 w-3.5" />
          <span>Spawn &amp; Apps</span>
        </button>
        <button
          type="button"
          onClick={() => setDrawerTab('history')}
          className={`inline-flex items-center gap-1.5 rounded-lg px-3 py-1.5 font-medium transition-colors whitespace-nowrap shrink-0 tabular-nums ${
            drawerTab === 'history'
              ? 'bg-slate-800 text-white'
              : 'text-slate-400 hover:text-slate-200'
          }`}
        >
          <History className="h-3.5 w-3.5" />
          <span>History ({agents.length})</span>
        </button>
        <button
          type="button"
          onClick={() => setDrawerTab('schedules')}
          className={`inline-flex items-center gap-1.5 rounded-lg px-3 py-1.5 font-medium transition-colors whitespace-nowrap shrink-0 tabular-nums ${
            drawerTab === 'schedules'
              ? 'bg-slate-800 text-white'
              : 'text-slate-400 hover:text-slate-200'
          }`}
        >
          <CalendarClock className="h-3.5 w-3.5" />
          <span>Schedules ({schedules.length})</span>
        </button>
      </div>

      <div className="flex-1 overflow-y-auto scrollbar-hud space-y-5 p-5">
        {drawerTab === 'spawn' && (
          <>
            {/* Voice Command & General AI Launcher */}
            <section className="space-y-3 rounded-xl border border-slate-800 bg-slate-950/60 p-4">
              <div className="flex items-center justify-between gap-2">
                <div>
                  <h3 className="font-display text-sm font-semibold text-white">
                    Spawn Any Task or Voice Agent
                  </h3>
                  <p className="text-[11px] text-slate-400">
                    Try: &ldquo;Spawn an agent to plan my week&rdquo; or &ldquo;Daily at 9am summarize Gmail&rdquo;
                  </p>
                </div>
                <button
                  type="button"
                  onClick={onToggleVoiceSpawn}
                  className={`inline-flex items-center gap-1.5 rounded-lg px-3 py-1.5 text-xs font-medium transition-colors whitespace-nowrap shrink-0 ${
                    listening
                      ? 'bg-rose-600 text-white hover:bg-rose-500'
                      : 'bg-blue-600 text-white hover:bg-blue-500'
                  }`}
                >
                  {listening ? <Mic className="h-3.5 w-3.5" /> : <MicOff className="h-3.5 w-3.5" />}
                  <span>{listening ? 'Listening...' : 'Speak Command'}</span>
                </button>
              </div>

              {listening && (
                <div className="flex items-center justify-between gap-3 rounded-lg border border-rose-500/30 bg-rose-500/10 px-3 py-2 text-xs text-rose-100">
                  <span className="truncate">
                    {transcript || 'Listening for general, Gmail, Workspace, or scheduled command...'}
                  </span>
                  <div className="flex h-4 items-center gap-0.5 shrink-0" aria-hidden="true">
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

              <form onSubmit={handleSpawnOrScheduleSubmit} className="space-y-2">
                <div className="flex gap-2">
                  <select
                    value={agentConnector}
                    onChange={(e) => setAgentConnector(e.target.value as AgentConnectorKind)}
                    className="rounded-lg border border-slate-800 bg-slate-900 px-2.5 py-1.5 text-xs text-slate-200"
                  >
                    <option value="general">General AI</option>
                    <option value="gmail">Gmail</option>
                    <option value="workspace">Workspace</option>
                    <option value="web">Web</option>
                  </select>
                  <input
                    type="text"
                    value={agentGoalInput}
                    onChange={(e) => setAgentGoalInput(e.target.value)}
                    placeholder="Describe any task, email, research, or code goal..."
                    className="min-w-0 flex-1 rounded-lg border border-slate-800 bg-slate-900 px-3 py-1.5 text-xs text-white focus:border-blue-500 focus:outline-none"
                  />
                </div>

                <div className="flex flex-wrap items-center justify-between gap-2">
                  <div className="flex items-center gap-2">
                    <select
                      value={cadenceOption}
                      onChange={(e) =>
                        setCadenceOption(e.target.value as 'once' | ScheduleCadence)
                      }
                      aria-label="Run frequency"
                      className="rounded-lg border border-slate-800 bg-slate-900 px-2.5 py-1.5 text-xs text-slate-200"
                    >
                      <option value="once">Run once now</option>
                      <option value="every_15m">Schedule · Every 15m</option>
                      <option value="hourly">Schedule · Hourly</option>
                      <option value="daily">Schedule · Daily</option>
                      <option value="weekdays">Schedule · Weekdays</option>
                    </select>
                    {(cadenceOption === 'daily' || cadenceOption === 'weekdays') && (
                      <input
                        type="time"
                        value={scheduleTimeOfDay}
                        onChange={(e) => setScheduleTimeOfDay(e.target.value)}
                        aria-label="Schedule time"
                        className="rounded-lg border border-slate-800 bg-slate-900 px-2 py-1 font-mono text-xs text-white"
                      />
                    )}
                  </div>
                  <button
                    type="submit"
                    className="inline-flex items-center gap-1.5 rounded-lg bg-blue-600 px-3 py-1.5 text-xs font-medium text-white hover:bg-blue-500 whitespace-nowrap shrink-0"
                  >
                    {cadenceOption === 'once' ? (
                      <>
                        <Play className="h-3 w-3" />
                        <span>Spawn Now</span>
                      </>
                    ) : (
                      <>
                        <CalendarClock className="h-3 w-3" />
                        <span>Save Schedule</span>
                      </>
                    )}
                  </button>
                </div>
              </form>

              <div className="flex flex-wrap gap-1.5 pt-1">
                {VOICE_AGENT_RECIPES.map((recipe) => (
                  <button
                    key={recipe.label}
                    type="button"
                    onClick={() => onSpawnQuickAgent(recipe.goal, recipe.connector)}
                    className="rounded-lg border border-slate-800 bg-slate-900/80 px-2.5 py-1 text-[11px] font-medium text-slate-300 transition-colors hover:border-slate-700 hover:bg-slate-800 hover:text-white whitespace-nowrap"
                  >
                    {recipe.label}
                  </button>
                ))}
              </div>
            </section>

            {/* Gmail Connection */}
            <section className="space-y-3 rounded-xl border border-slate-800 bg-slate-950/60 p-4">
              <div className="flex items-center justify-between">
                <div className="flex items-center gap-2">
                  <Mail className="h-4 w-4 text-blue-400" />
                  <h3 className="font-display text-sm font-semibold text-white">Gmail</h3>
                </div>
                {gmailUserEmail && (
                  <span className="inline-flex items-center gap-1 text-xs font-medium text-emerald-400">
                    <CheckCircle2 className="h-3.5 w-3.5" />
                    <span>{gmailUserEmail}</span>
                  </span>
                )}
              </div>

              {!gmailUserEmail ? (
                <div className="space-y-2">
                  <p className="text-xs leading-relaxed text-slate-400">
                    Read threads, summarize action items, and review editable email drafts before sending.
                  </p>
                  <button
                    type="button"
                    onClick={() => void handleGoogleLogin()}
                    disabled={gmailLoading}
                    className="inline-flex items-center gap-2.5 rounded-lg border border-slate-300 bg-white px-4 py-2 text-xs font-medium text-slate-900 shadow-xs transition-colors hover:bg-slate-100 disabled:opacity-50"
                  >
                    <svg width="16" height="16" viewBox="0 0 48 48" aria-hidden="true">
                      <path fill="#EA4335" d="M24 9.5c3.54 0 6.71 1.22 9.21 3.6l6.85-6.85C35.9 2.38 30.47 0 24 0 14.62 0 6.51 5.38 2.56 13.22l7.98 6.19C12.43 13.72 17.74 9.5 24 9.5z" />
                      <path fill="#4285F4" d="M46.98 24.55c0-1.57-.15-3.09-.38-4.55H24v9.02h12.94c-.58 2.96-2.26 5.48-4.78 7.18l7.73 6c4.51-4.18 7.09-10.36 7.09-17.65z" />
                      <path fill="#FBBC05" d="M10.53 28.59c-.48-1.45-.76-2.99-.76-4.59s.27-3.14.76-4.59l-7.98-6.19C.92 16.46 0 20.12 0 24c0 3.88.92 7.54 2.56 10.78l7.97-6.19z" />
                      <path fill="#34A853" d="M24 48c6.48 0 11.93-2.13 15.89-5.81l-7.73-6c-2.15 1.45-4.92 2.3-8.16 2.3-6.26 0-11.57-4.22-13.47-9.91l-7.98 6.19C6.51 42.62 14.62 48 24 48z" />
                    </svg>
                    <span>{gmailLoading ? 'Signing in...' : 'Sign in with Google'}</span>
                  </button>
                </div>
              ) : (
                <div className="space-y-2.5">
                  <div className="flex items-center gap-2">
                    <button
                      type="button"
                      onClick={() => void handleLoadGmail()}
                      disabled={gmailLoading}
                      className="inline-flex items-center gap-1.5 rounded-lg bg-slate-800 px-3 py-1.5 text-xs font-medium text-slate-200 hover:bg-slate-700"
                    >
                      <RefreshCw className={`h-3 w-3 ${gmailLoading ? 'animate-spin' : ''}`} />
                      <span>Sync Inbox</span>
                    </button>
                    <button
                      type="button"
                      onClick={async () => {
                        await signOutGmail();
                        setGmailMessages([]);
                        onGmailChanged(null);
                      }}
                      className="inline-flex items-center gap-1 rounded-lg px-2.5 py-1.5 text-xs text-slate-400 hover:bg-slate-800 hover:text-white"
                    >
                      <LogOut className="h-3 w-3" />
                      <span>Disconnect</span>
                    </button>
                  </div>
                  {gmailMessages.length > 0 && (
                    <div className="space-y-1.5 max-h-36 overflow-y-auto scrollbar-hud">
                      {gmailMessages.map((m) => (
                        <div
                          key={m.id}
                          className="rounded-lg border border-slate-800 bg-slate-900/70 px-2.5 py-2 text-xs"
                        >
                          <div className="truncate font-medium text-slate-200">{m.subject}</div>
                          <div className="truncate text-[11px] text-slate-400">{m.from}</div>
                        </div>
                      ))}
                    </div>
                  )}
                </div>
              )}

              {gmailError && (
                <p className="rounded-md border border-rose-500/30 bg-rose-500/10 px-2.5 py-1.5 text-xs text-rose-300">
                  {gmailError}
                </p>
              )}
            </section>

            {/* Recent Runs Preview */}
            {agents.length > 0 && (
              <section className="space-y-2.5 rounded-xl border border-slate-800 bg-slate-950/60 p-4">
                <div className="flex items-center justify-between">
                  <h3 className="font-display text-sm font-semibold text-white">
                    Recent Runs
                  </h3>
                  <button
                    type="button"
                    onClick={() => setDrawerTab('history')}
                    className="text-[11px] font-medium text-blue-400 hover:text-blue-300"
                  >
                    View all ({agents.length})
                  </button>
                </div>
                <div className="space-y-2">
                  {agents.slice(0, 3).map((ag) => renderAgentCard(ag, false))}
                </div>
              </section>
            )}
          </>
        )}

        {drawerTab === 'history' && (
          <section className="space-y-3">
            <div className="flex items-center justify-between">
              <div className="text-xs text-slate-400 tabular-nums">
                {agents.length} saved run{agents.length === 1 ? '' : 's'} stored locally
              </div>
              {agents.length > 0 && (
                <button
                  type="button"
                  onClick={onClearHistory}
                  className="inline-flex items-center gap-1 rounded-lg border border-slate-800 bg-slate-900 px-2.5 py-1 text-[11px] text-slate-300 hover:border-rose-500/40 hover:text-rose-300 whitespace-nowrap shrink-0"
                >
                  <Trash2 className="h-3 w-3" />
                  <span>Clear History</span>
                </button>
              )}
            </div>

            {agents.length === 0 ? (
              <div className="rounded-xl border border-slate-800 bg-slate-950/60 p-5 text-xs text-slate-400">
                No agent history yet. Spawn a General AI, Gmail, Workspace, or Web task to save its run locally.
              </div>
            ) : (
              <div className="space-y-2.5">
                {agents.map((ag) => renderAgentCard(ag, true))}
              </div>
            )}
          </section>
        )}

        {drawerTab === 'schedules' && (
          <section className="space-y-3">
            <div className="text-xs text-slate-400">
              Recurring schedules run automatically while HeyClicky is open and save locally across sessions.
            </div>

            {schedules.length === 0 ? (
              <div className="rounded-xl border border-slate-800 bg-slate-950/60 p-5 text-xs text-slate-400">
                No recurring schedules yet. Pick a cadence in &ldquo;Spawn &amp; Apps&rdquo; or say &ldquo;Schedule a daily 9am Gmail summary&rdquo;.
              </div>
            ) : (
              <div className="space-y-2.5">
                {schedules.map((sched) => (
                  <div
                    key={sched.id}
                    className="rounded-xl border border-slate-800 bg-slate-950/60 p-3.5 text-xs"
                  >
                    <div className="flex items-start justify-between gap-2">
                      <div className="min-w-0">
                        <div className="truncate font-semibold text-white">{sched.label}</div>
                        <div className="mt-0.5 font-mono text-[10px] text-slate-400 tabular-nums">
                          {sched.connector} · {formatScheduleCadence(sched)} · Run #{sched.runCount}
                        </div>
                      </div>
                      <span
                        className={`font-mono text-[11px] tabular-nums shrink-0 ${
                          sched.enabled ? 'text-emerald-400' : 'text-slate-500'
                        }`}
                      >
                        {sched.enabled
                          ? `in ${formatCountdown(sched.nextRunAt, nowTick)}`
                          : 'paused'}
                      </span>
                    </div>

                    <p className="mt-1.5 text-slate-300">{sched.goalPrompt}</p>

                    <div className="mt-2.5 flex flex-wrap items-center gap-1.5">
                      <button
                        type="button"
                        onClick={() => onToggleSchedule(sched.id)}
                        className="inline-flex items-center gap-1 rounded-md border border-slate-700 bg-slate-800 px-2.5 py-1 text-[11px] font-medium text-slate-200 hover:bg-slate-700 whitespace-nowrap shrink-0"
                      >
                        {sched.enabled ? (
                          <>
                            <Pause className="h-3 w-3" />
                            <span>Pause</span>
                          </>
                        ) : (
                          <>
                            <Play className="h-3 w-3" />
                            <span>Resume</span>
                          </>
                        )}
                      </button>
                      <button
                        type="button"
                        onClick={() => onRunScheduleNow(sched.id)}
                        className="inline-flex items-center gap-1 rounded-md border border-blue-500/40 bg-blue-600/20 px-2.5 py-1 text-[11px] font-medium text-blue-200 hover:bg-blue-600/30 whitespace-nowrap shrink-0"
                      >
                        <Play className="h-3 w-3" />
                        <span>Run Now</span>
                      </button>
                      <button
                        type="button"
                        onClick={() => onDeleteSchedule(sched.id)}
                        className="inline-flex items-center gap-1 rounded-md border border-slate-800 bg-slate-900 px-2 py-1 text-[11px] text-slate-400 hover:border-rose-500/40 hover:text-rose-300 whitespace-nowrap shrink-0"
                      >
                        <Trash2 className="h-3 w-3" />
                        <span>Delete</span>
                      </button>
                    </div>
                  </div>
                ))}
              </div>
            )}
          </section>
        )}
      </div>
    </div>
  );
}
