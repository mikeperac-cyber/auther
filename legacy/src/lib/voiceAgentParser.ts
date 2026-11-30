import type {
  AgentConnectorKind,
  ScheduleCadence,
  SpawnedAgent,
  VoiceAgentActionHint,
} from '../types';

export interface ParsedScheduleSuggestion {
  cadence: ScheduleCadence;
  intervalMinutes: number;
  timeOfDay?: string;
}

export interface ParsedVoiceAgentCommand {
  name: string;
  goal: string;
  connector: AgentConnectorKind;
  actionHint: VoiceAgentActionHint;
  params: NonNullable<SpawnedAgent['params']>;
  scheduleSuggestion?: ParsedScheduleSuggestion;
}

const STOP_QUERY_PREFIX =
  /^(?:please\s+|hey\s+clicky\s+|clicky\s+)?(?:can you\s+|could you\s+)?(?:spawn|launch|start|create|run|make|spin up|schedule)\s+(?:an?\s+|the\s+)?(?:ai\s+|voice\s+)?(?:gmail|workspace|web|email|inbox|general|coding|research)?\s*(?:agent|assistant)\s*(?:to|for|that)?\s*/i;

function stripLeadingCommandFiller(text: string): string {
  return text
    .replace(STOP_QUERY_PREFIX, '')
    .replace(/^(?:please\s+|hey\s+clicky\s+|clicky\s+)/i, '')
    .trim();
}

function extractTimeOfDay(text: string): string | undefined {
  const match = /\b(?:at\s+)?(\d{1,2})(?::(\d{2}))?\s*(am|pm)?\b/i.exec(text);
  if (!match) return undefined;
  let hour = Number(match[1]);
  const minute = Number(match[2] ?? '0');
  const meridiem = match[3]?.toLowerCase();
  if (meridiem === 'pm' && hour < 12) hour += 12;
  if (meridiem === 'am' && hour === 12) hour = 0;
  if (hour > 23 || minute > 59) return undefined;
  return `${String(hour).padStart(2, '0')}:${String(minute).padStart(2, '0')}`;
}

export function extractScheduleSuggestion(text: string): ParsedScheduleSuggestion | undefined {
  const lower = text.toLowerCase();
  const minMatch = /\bevery\s+(\d{1,3})\s*(?:min|mins|minute|minutes)\b/i.exec(lower);
  if (minMatch) {
    const mins = Math.max(1, Number(minMatch[1]));
    return {
      cadence: mins === 15 ? 'every_15m' : 'custom_minutes',
      intervalMinutes: mins,
    };
  }

  const hrMatch = /\bevery\s+(\d{1,2})\s*(?:hr|hrs|hour|hours)\b/i.exec(lower);
  if (hrMatch) {
    const hrs = Math.max(1, Number(hrMatch[1]));
    return {
      cadence: hrs === 1 ? 'hourly' : 'custom_minutes',
      intervalMinutes: hrs * 60,
    };
  }

  if (/\b(hourly|every\s+hour)\b/i.test(lower)) {
    return { cadence: 'hourly', intervalMinutes: 60 };
  }

  if (/\b(weekday|weekdays|every\s+weekday)\b/i.test(lower)) {
    return {
      cadence: 'weekdays',
      intervalMinutes: 1440,
      timeOfDay: extractTimeOfDay(lower) || '09:00',
    };
  }

  if (/\b(daily|every\s+day|every\s+morning|every\s+evening|schedule)\b/i.test(lower)) {
    const defaultTime = /\bevening\b/i.test(lower) ? '18:00' : '09:00';
    return {
      cadence: 'daily',
      intervalMinutes: 1440,
      timeOfDay: extractTimeOfDay(lower) || defaultTime,
    };
  }

  return undefined;
}

export function inferGeneralTaskConnector(text: string): AgentConnectorKind {
  const lower = text.toLowerCase();
  if (/\b(gmail|email|emails|inbox|mail)\b/i.test(lower)) return 'gmail';
  if (/\b(workspace|files?|folder|repo|codebase|script)\b/i.test(lower)) return 'workspace';
  if (/\b(web|search\s+online|internet|lookup|google)\b/i.test(lower)) return 'web';
  return 'general';
}

function extractSearchQuery(text: string, fallback = ''): string {
  const quoted = /["“”']([^"“”']{2,})["“”']/.exec(text);
  if (quoted?.[1]) return quoted[1].trim();

  const patterns = [
    /(?:search|find|look up|check|fetch|read|list|get|summarize|triage|research)\s+(?:my\s+|recent\s+|unread\s+|in\s+)?(?:gmail|emails?|inbox|messages?|the\s+web|web|workspace)\s+(?:for|about|matching|from|on|regarding)\s+(.+)$/i,
    /(?:for|about|matching|regarding)\s+(.+)$/i,
    /(?:from)\s+([a-z0-9_.+-]+@[a-z0-9.-]+|[a-z0-9 ._-]{2,})$/i,
  ];
  for (const re of patterns) {
    const m = re.exec(text);
    if (m?.[1]) {
      return m[1]
        .replace(/[.?!]+$/, '')
        .replace(/\s+without\s+(?:a\s+|any\s+)?terminal.*$/i, '')
        .trim();
    }
  }
  return fallback;
}

function extractEmailDetails(text: string): {
  to: string;
  subject: string;
  body: string;
} {
  const emailMatch = /([a-zA-Z0-9._%+-]+@[a-zA-Z0-9.-]+\.[a-zA-Z]{2,})/.exec(text);
  const toNameMatch = /(?:email|mail|gmail|message|reply|write)\s+(?:to\s+)?([A-Z][a-z]+(?:\s+[A-Z][a-z]+)?)/i.exec(
    text
  );
  const to = emailMatch?.[1] || toNameMatch?.[1]?.trim() || '';

  const subjectMatch =
    /(?:subject(?:\s+is|\s+titled)?|titled|about|regarding)\s+["“”']?([^"“”'\n]+?)["“”']?(?:\s+(?:saying|with\s+body|body|message)\s+(.+))?$/i.exec(
      text
    );
  const bodyMatch = /(?:saying|with\s+body|message)\s+["“”']?(.+?)["“”']?$/i.exec(text);

  const subject = subjectMatch?.[1]?.trim() || 'Follow-up from HeyClicky';
  const body =
    subjectMatch?.[2]?.trim() ||
    bodyMatch?.[1]?.trim() ||
    stripLeadingCommandFiller(text);

  return { to, subject, body };
}

/**
 * Parses natural spoken or typed voice commands into structured general or
 * multi-connector agent tasks (General AI, Gmail, Workspace, Web)
 * plus optional recurring schedule intent—with zero terminal dependency.
 * Returns null for direct on-screen cursor/pointing/annotation questions.
 */
export function parseVoiceAgentCommand(rawUtterance: string): ParsedVoiceAgentCommand | null {
  const text = rawUtterance.trim();
  if (!text) return null;

  const lower = text.toLowerCase();
  const scheduleSuggestion = extractScheduleSuggestion(text);

  const explicitSpawn =
    /\b(spawn|launch|start|create|spin\s+up|schedule)\b[\s\S]{0,36}\b(agent|assistant|bot|worker|task|routine)\b/i.test(
      text
    ) || /\bagent\b/i.test(text);

  const mentionsGmail = /\b(gmail|email|emails|inbox|mail)\b/i.test(text);
  const mentionsWorkspace = /\b(workspace|project\s+files|notes\s+folder)\b/i.test(text);
  const mentionsWeb = /\b(web|internet|online)\b/i.test(text);

  const isGmailDirect =
    mentionsGmail &&
    /\b(summarize|triage|read|check|list|find|search|draft|send|reply|compose|sync)\b/i.test(
      text
    );

  // If the utterance doesn't invoke an agent/schedule/Gmail directly,
  // keep returning null so screen-pointing & visual overlay questions flow straight to the screen assistant.
  if (!explicitSpawn && !isGmailDirect && !scheduleSuggestion) {
    return null;
  }

  const cleanGoal = stripLeadingCommandFiller(text) || text;

  // 1. Gmail agent intents
  if (mentionsGmail || /\b(send|draft|compose)\s+(?:an?\s+)?email\b/i.test(lower)) {
    const wantsSend = /\bsend\b/i.test(lower) && !/\bdraft\b/i.test(lower);
    const wantsDraft = /\b(draft|compose|write)\b/i.test(lower);

    if (wantsSend || wantsDraft) {
      const { to, subject, body } = extractEmailDetails(text);
      return {
        name: wantsSend ? 'Gmail Outreach Agent' : 'Gmail Draft Agent',
        goal: cleanGoal,
        connector: 'gmail',
        actionHint: wantsSend ? 'send_email' : 'draft_email',
        params: { to, subject, body },
        scheduleSuggestion,
      };
    }

    const query = extractSearchQuery(text);
    return {
      name: query ? 'Gmail Search Agent' : 'Gmail Inbox Triage',
      goal: cleanGoal,
      connector: 'gmail',
      actionHint: query ? 'search_gmail' : 'summarize_inbox',
      params: { query },
      scheduleSuggestion,
    };
  }

  // 2. Workspace agent intents
  if (mentionsWorkspace) {
    return {
      name: 'Workspace Files Agent',
      goal: cleanGoal,
      connector: 'workspace',
      actionHint: 'workspace_summary',
      params: { query: extractSearchQuery(text) },
      scheduleSuggestion,
    };
  }

  // 5. Explicit web research agent intents
  if (mentionsWeb) {
    const query = extractSearchQuery(text, cleanGoal);
    return {
      name: 'Web Research Agent',
      goal: cleanGoal,
      connector: 'web',
      actionHint: 'web_search',
      params: { query },
      scheduleSuggestion,
    };
  }

  // 6. General-purpose AI task agent (coding, planning, analysis, cross-workflow, scheduling)
  return {
    name: scheduleSuggestion ? 'Scheduled General Agent' : 'General AI Agent',
    goal: cleanGoal,
    connector: 'general',
    actionHint: 'general_task',
    params: {
      title: cleanGoal.slice(0, 64),
      content: cleanGoal,
    },
    scheduleSuggestion,
  };
}

