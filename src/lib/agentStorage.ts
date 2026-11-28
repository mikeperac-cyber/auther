import type {
  AgentConnectorKind,
  AgentSchedule,
  ScheduleCadence,
  SpawnedAgent,
} from '../types';

export const STORAGE_AGENT_HISTORY_KEY = 'aethercursor_agent_history_v1';
export const STORAGE_AGENT_SCHEDULES_KEY = 'aethercursor_agent_schedules_v1';
const MAX_HISTORY_RECORDS = 60;

function getSafeLocalStorage(): Storage | null {
  try {
    if (typeof window !== 'undefined' && window.localStorage) {
      return window.localStorage;
    }
    if (typeof localStorage !== 'undefined') {
      return localStorage;
    }
  } catch {
    return null;
  }
  return null;
}

function normalizeConnector(connector: string): AgentConnectorKind {
  if (connector === 'gmail' || connector === 'workspace' || connector === 'web') {
    return connector;
  }
  return 'general';
}

export function loadAgentHistory(): SpawnedAgent[] {
  const ls = getSafeLocalStorage();
  if (!ls) return [];
  try {
    const raw = ls.getItem(STORAGE_AGENT_HISTORY_KEY);
    if (!raw) return [];
    const parsed = JSON.parse(raw) as SpawnedAgent[];
    if (!Array.isArray(parsed)) return [];
    return parsed.slice(0, MAX_HISTORY_RECORDS).map((ag) => {
      const normalized = {
        ...ag,
        connector: normalizeConnector(ag.connector),
        needsAuth: ag.needsAuth === 'gmail' ? ('gmail' as const) : undefined,
      };
      if (normalized.status === 'running' || normalized.status === 'awaiting_approval') {
        return {
          ...normalized,
          status: 'error',
          output:
            normalized.output ||
            'Interrupted when session closed. Click Re-run to execute again.',
        };
      }
      return normalized;
    });
  } catch {
    return [];
  }
}

export function saveAgentHistory(agents: SpawnedAgent[]): void {
  const ls = getSafeLocalStorage();
  if (!ls) return;
  try {
    ls.setItem(
      STORAGE_AGENT_HISTORY_KEY,
      JSON.stringify(agents.slice(0, MAX_HISTORY_RECORDS))
    );
  } catch {
    // Ignore storage quota errors cleanly
  }
}

export function clearAgentHistory(): void {
  const ls = getSafeLocalStorage();
  if (!ls) return;
  try {
    ls.removeItem(STORAGE_AGENT_HISTORY_KEY);
  } catch {
    // ignore
  }
}

export function loadAgentSchedules(): AgentSchedule[] {
  const ls = getSafeLocalStorage();
  if (!ls) return [];
  try {
    const raw = ls.getItem(STORAGE_AGENT_SCHEDULES_KEY);
    if (!raw) return [];
    const parsed = JSON.parse(raw) as AgentSchedule[];
    return Array.isArray(parsed)
      ? parsed.map((s) => ({ ...s, connector: normalizeConnector(s.connector) }))
      : [];
  } catch {
    return [];
  }
}

export function saveAgentSchedules(schedules: AgentSchedule[]): void {
  const ls = getSafeLocalStorage();
  if (!ls) return;
  try {
    ls.setItem(STORAGE_AGENT_SCHEDULES_KEY, JSON.stringify(schedules));
  } catch {
    // ignore
  }
}

export function computeNextRunTimestamp(
  cadence: ScheduleCadence,
  intervalMinutes = 60,
  timeOfDay?: string,
  fromMs = Date.now()
): number {
  const safeInterval = Math.max(1, Math.round(intervalMinutes || 60));

  if (cadence === 'every_15m') {
    return fromMs + 15 * 60_000;
  }
  if (cadence === 'hourly') {
    return fromMs + 60 * 60_000;
  }
  if (cadence === 'custom_minutes') {
    return fromMs + safeInterval * 60_000;
  }

  // Daily or Weekdays at target HH:mm (defaults to 09:00)
  const [rawH, rawM] = (timeOfDay || '09:00').split(':').map(Number);
  const hour = Number.isFinite(rawH) ? Math.max(0, Math.min(23, rawH)) : 9;
  const minute = Number.isFinite(rawM) ? Math.max(0, Math.min(59, rawM)) : 0;

  const candidate = new Date(fromMs);
  candidate.setSeconds(0, 0);
  candidate.setHours(hour, minute, 0, 0);
  if (candidate.getTime() <= fromMs) {
    candidate.setDate(candidate.getDate() + 1);
  }

  if (cadence === 'weekdays') {
    while (candidate.getDay() === 0 || candidate.getDay() === 6) {
      candidate.setDate(candidate.getDate() + 1);
    }
  }

  return candidate.getTime();
}

export function createAgentSchedule(params: {
  label: string;
  goalPrompt: string;
  connector: AgentConnectorKind;
  cadence: ScheduleCadence;
  intervalMinutes?: number;
  timeOfDay?: string;
  nowMs?: number;
}): AgentSchedule {
  const now = params.nowMs ?? Date.now();
  const intervalMinutes =
    params.cadence === 'every_15m'
      ? 15
      : params.cadence === 'hourly'
      ? 60
      : Math.max(1, params.intervalMinutes ?? 60);

  return {
    id: `sched_${now}_${Math.random().toString(36).slice(2, 6)}`,
    label: params.label.trim() || params.goalPrompt.slice(0, 48),
    goalPrompt: params.goalPrompt.trim(),
    connector: params.connector,
    cadence: params.cadence,
    intervalMinutes,
    timeOfDay:
      params.cadence === 'daily' || params.cadence === 'weekdays'
        ? params.timeOfDay || '09:00'
        : undefined,
    enabled: true,
    createdAt: now,
    nextRunAt: computeNextRunTimestamp(
      params.cadence,
      intervalMinutes,
      params.timeOfDay,
      now
    ),
    runCount: 0,
  };
}

export function findDueSchedules(
  schedules: AgentSchedule[],
  nowMs = Date.now()
): AgentSchedule[] {
  return schedules.filter((s) => s.enabled && nowMs >= s.nextRunAt);
}

export function advanceScheduleAfterRun(
  schedule: AgentSchedule,
  nowMs = Date.now()
): AgentSchedule {
  return {
    ...schedule,
    lastRunAt: nowMs,
    runCount: schedule.runCount + 1,
    nextRunAt: computeNextRunTimestamp(
      schedule.cadence,
      schedule.intervalMinutes,
      schedule.timeOfDay,
      nowMs
    ),
  };
}

export function formatScheduleCadence(schedule: AgentSchedule): string {
  switch (schedule.cadence) {
    case 'every_15m':
      return 'Every 15m';
    case 'hourly':
      return 'Hourly';
    case 'daily':
      return `Daily ${schedule.timeOfDay || '09:00'}`;
    case 'weekdays':
      return `Weekdays ${schedule.timeOfDay || '09:00'}`;
    case 'custom_minutes':
      return `Every ${schedule.intervalMinutes}m`;
  }
}

export function formatCountdown(nextRunAt: number, nowMs = Date.now()): string {
  const diffSec = Math.max(0, Math.round((nextRunAt - nowMs) / 1000));
  if (diffSec === 0) return 'due now';
  if (diffSec < 60) return `${diffSec}s`;
  const mins = Math.floor(diffSec / 60);
  if (mins < 60) return `${mins}m`;
  const hrs = Math.floor(mins / 60);
  const remMins = mins % 60;
  if (hrs < 24) return remMins > 0 ? `${hrs}h ${remMins}m` : `${hrs}h`;
  const days = Math.floor(hrs / 24);
  return `${days}d`;
}
