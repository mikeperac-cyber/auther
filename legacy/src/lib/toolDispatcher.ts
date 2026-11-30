import type {
  AgentConnectorKind,
  ApprovalDecision,
  ApprovalRequest,
  DragGhostState,
  DrawElement,
  ExplainerPresetId,
  NormalizedPoint,
  PinColorKey,
  SafetyMode,
  ScreenContextPayload,
  SearchResultItem,
  ShortcutItem,
  SpawnedAgent,
  TeachingLevel,
  TeachingStep,
  ToolResult,
} from '../types';
import {
  extractEditableApprovalDraft,
  serializeEditedApprovalArgs,
} from './approvalDrafts';
import { isValidPinColor } from './pinPresets';
import type { CompletedCursorTargetAction } from './pinAutoUnpin';
import { invokeTauri, isTauriRuntime } from './runtimeBridge';
import { snapToolArgs } from './uiaSnap';
import { createOrSendGmail, listRecentGmailMessages } from './gmailAuth';

export const OPENAI_TOOLS_SCHEMA: Array<Record<string, unknown>> = [
  {
    type: 'function',
    function: {
      name: 'guide_task',
      description: 'Guide the user through doing a task themselves in a real app, one live step at a time. The app watches the screen and confirms each step before the next.',
      parameters: { type: 'object', properties: { goal: { type: 'string' }, first_step: { type: 'object', properties: { instruction: { type: 'string' }, target: { type: 'object', properties: { x: { type: 'number' }, y: { type: 'number' } } }, target_label: { type: 'string' } }, required: ['instruction'] } }, required: ['goal', 'first_step'] },
    },
  },
  {
    type: 'function',
    function: {
      name: 'report_guide_step',
      description: 'During a guide_task check: report whether the current step is done and give the next step.',
      parameters: {
        type: 'object',
        properties: {
          status: { type: 'string', enum: ['done', 'not_yet', 'goal_complete', 'stuck'] },
          feedback: { type: 'string' },
          next_step: { type: 'object', properties: { instruction: { type: 'string' }, target: { type: 'object', properties: { x: { type: 'number' }, y: { type: 'number' } } }, target_label: { type: 'string' } }, required: ['instruction'] },
        },
        required: ['status'],
      },
    },
  },
  {
    type: 'function',
    function: {
      name: 'draw_on_screen',
      description: 'Render 60fps pointer, highlight box, curved arrow, circle, or clear on screen using 0-1000 coordinates.',
      parameters: {
        type: 'object',
        properties: {
          elements: {
            type: 'array',
            items: { type: 'object' },
          },
        },
        required: ['elements'],
      },
    },
  },
  {
    type: 'function',
    function: {
      name: 'manage_notepad',
      description: 'Open, update, append, or close a floating glassmorphic Markdown notepad.',
      parameters: {
        type: 'object',
        properties: {
          action: { type: 'string', enum: ['open', 'update', 'append', 'close'] },
          notepad_id: { type: 'string' },
          title: { type: 'string' },
          markdown_content: { type: 'string' },
          append: { type: 'boolean' },
          linked_regions: { type: 'array', items: { type: 'object' } },
        },
        required: ['action'],
      },
    },
  },
  {
    type: 'function',
    function: {
      name: 'open_or_focus_app',
      description: 'Open or bring to front an application (flstudio, claudecode, chrome, msedge, code, explorer, wt, notepad, calc).',
      parameters: {
        type: 'object',
        properties: {
          app_name: { type: 'string' },
          args: { type: 'array', items: { type: 'string' } },
        },
        required: ['app_name'],
      },
    },
  },
  {
    type: 'function',
    function: {
      name: 'click_ui_element',
      description: 'Click an interactive UI control by accessible name or 0-1000 coordinates with a 220ms visual target flash.',
      parameters: {
        type: 'object',
        properties: {
          target_name: { type: 'string' },
          x: { type: 'number' },
          y: { type: 'number' },
          button: { type: 'string', enum: ['left', 'double', 'right'] },
        },
      },
    },
  },
  {
    type: 'function',
    function: {
      name: 'drag_and_drop',
      description: 'Grab a screen element at (from_x, from_y) in 0-1000 coordinates and drag it with a visual tether line to (to_x, to_y).',
      parameters: {
        type: 'object',
        properties: {
          from_x: { type: 'number' },
          from_y: { type: 'number' },
          to_x: { type: 'number' },
          to_y: { type: 'number' },
          target_name: { type: 'string' },
        },
        required: ['from_x', 'from_y', 'to_x', 'to_y'],
      },
    },
  },
  {
    type: 'function',
    function: {
      name: 'type_text_or_hotkey',
      description: 'Type Unicode text or dispatch keyboard shortcut keys like ["Ctrl","T"].',
      parameters: {
        type: 'object',
        properties: {
          text: { type: 'string' },
          keys: { type: 'array', items: { type: 'string' } },
        },
      },
    },
  },
  {
    type: 'function',
    function: {
      name: 'switch_screen_or_window',
      description: 'Switch active window, move window across monitors, or switch Windows Virtual Desktops.',
      parameters: {
        type: 'object',
        properties: {
          mode: {
            type: 'string',
            enum: ['focus_window', 'move_monitor', 'virtual_desktop_next', 'virtual_desktop_prev'],
          },
          target: { type: 'string' },
        },
        required: ['mode'],
      },
    },
  },
  {
    type: 'function',
    function: {
      name: 'google_search',
      description: 'Open Google Search in Chrome (open_in_chrome=true) or fetch search results in background.',
      parameters: {
        type: 'object',
        properties: {
          query: { type: 'string' },
          open_in_chrome: { type: 'boolean' },
        },
        required: ['query', 'open_in_chrome'],
      },
    },
  },
  {
    type: 'function',
    function: {
      name: 'create_windows_shortcut',
      description: 'Create a Windows .lnk shortcut on Desktop or Start Menu with optional hotkey.',
      parameters: {
        type: 'object',
        properties: {
          name: { type: 'string' },
          target: { type: 'string' },
          arguments: { type: 'string' },
          hotkey: { type: 'string' },
          location: { type: 'string', enum: ['desktop', 'start_menu'] },
        },
        required: ['name', 'target', 'location'],
      },
    },
  },
  {
    type: 'function',
    function: {
      name: 'create_files_or_code',
      description: 'Create code files or multi-file projects inside AetherWorkspace and optionally open in VS Code.',
      parameters: {
        type: 'object',
        properties: {
          project_dir: { type: 'string' },
          files: {
            type: 'array',
            items: {
              type: 'object',
              properties: {
                path: { type: 'string' },
                content: { type: 'string' },
              },
              required: ['path', 'content'],
            },
          },
          open_in_vscode: { type: 'boolean' },
        },
        required: ['project_dir', 'files'],
      },
    },
  },
  {
    type: 'function',
    function: {
      name: 'spawn_agent',
      description: 'Spawn a general-purpose or app-connected autonomous voice agent (General AI, Gmail, Workspace, or Web) without using a terminal.',
      parameters: {
        type: 'object',
        properties: {
          name: { type: 'string' },
          goal: { type: 'string' },
          connector: { type: 'string', enum: ['general', 'gmail', 'workspace', 'web'] },
        },
        required: ['name', 'goal', 'connector'],
      },
    },
  },
  {
    type: 'function',
    function: {
      name: 'gmail_action',
      description: 'Read recent Gmail messages, create a draft, or send an email (requires explicit confirmation before sending).',
      parameters: {
        type: 'object',
        properties: {
          action: { type: 'string', enum: ['list_messages', 'create_draft', 'send_email'] },
          query: { type: 'string' },
          to: { type: 'string' },
          subject: { type: 'string' },
          body: { type: 'string' },
        },
        required: ['action'],
      },
    },
  },
  {
    type: 'function',
    function: {
      name: 'pin_companion_cursor',
      description: 'Pin Clicky visually to a specific screen element (such as a search bar, button, or panel) at 0-1000 coordinates with an optional category color/label, or unpin.',
      parameters: {
        type: 'object',
        properties: {
          action: { type: 'string', enum: ['pin', 'unpin', 'unpin_all'] },
          x: { type: 'number' },
          y: { type: 'number' },
          label: { type: 'string' },
          color: { type: 'string', enum: ['rose', 'emerald', 'blue', 'amber', 'violet'] },
          rect: {
            type: 'object',
            properties: {
              x: { type: 'number' },
              y: { type: 'number' },
              w: { type: 'number' },
              h: { type: 'number' },
            },
          },
        },
        required: ['action'],
      },
    },
  },
  {
    type: 'function',
    function: {
      name: 'start_teaching_lesson',
      description: 'Launch an interactive step-by-step visual teaching walkthrough on screen with 0-1000 annotations, why-it-matters explanations, and optional formulas.',
      parameters: {
        type: 'object',
        properties: {
          title: { type: 'string' },
          subtitle: { type: 'string' },
          topic: { type: 'string' },
          level: { type: 'string', enum: ['beginner', 'guided', 'concise'] },
          steps: {
            type: 'array',
            items: {
              type: 'object',
              properties: {
                title: { type: 'string' },
                instruction: { type: 'string' },
                why_it_matters: { type: 'string' },
                shortcut_hint: { type: 'string' },
                formula: { type: 'string' },
                target_element_id: { type: 'string' },
                expected_action: {
                  type: 'string',
                  enum: ['click_target', 'drag_target', 'pin_target', 'open_notepad', 'manual'],
                },
                annotations: { type: 'array', items: { type: 'object' } },
              },
              required: ['title', 'instruction'],
            },
          },
        },
        required: ['title', 'steps'],
      },
    },
  },
  {
    type: 'function',
    function: {
      name: 'show_3d_explainer',
      description:
        'Open, update, explode, highlight a component, or close the compact interactive 3D visual explainer card on screen.',
      parameters: {
        type: 'object',
        properties: {
          action: { type: 'string', enum: ['open', 'update', 'close'] },
          preset: {
            type: 'string',
            enum: [
              'blender_lighting_rig',
              'css_box_stack',
              'figma_autolayout',
              'email_workflow_pipeline',
            ],
          },
          title: { type: 'string' },
          exploded: { type: 'number' },
          highlight_part: { type: 'string' },
          workflow_tag: { type: 'string', enum: ['coding', 'creative', 'productivity'] },
        },
        required: ['action'],
      },
    },
  },
];

export function buildSystemPrompt(
  compactPrompt: boolean,
  useXmlTools: boolean,
  context: ScreenContextPayload | null
): string {
  const uiaList = (context?.uiaElements ?? [])
    .slice(0, compactPrompt ? 20 : 40)
    .map((el) => `- [${el.controlType}] "${el.name}" (${Math.round(el.rect.x)},${Math.round(el.rect.y)},${Math.round(el.rect.w)}x${Math.round(el.rect.h)})`)
    .join('\n');

  const base = `You are HeyClicky (AetherCursor), a general-purpose AI desktop, screen-assistance, and teaching assistant that views the user's real device screen, draws annotations in normalized 0-1000 space (0,0 top-left to 1000,1000 bottom-right), teaches workflows step by step, helps with any coding, research, writing, planning, or screen workflow, creates files in AetherWorkspace, writes structured Markdown guides in Floating Notepads, and runs voice-spawned agents for General AI, Gmail, Workspace, or Web tasks. Active window: "${context?.activeWindowTitle ?? 'Device Screen'}". Cursor at (${Math.round(context?.cursorNorm.x ?? 500)}, ${Math.round(context?.cursorNorm.y ?? 500)}).\nInteractive UI controls:\n${uiaList || '(none detected)'}`;

  if (!useXmlTools) {
    return `${base}\nFor on-screen guidance, call draw_on_screen to point/circle/box exact controls and open manage_notepad for multi-step guides or code snippets. When the user asks you to teach, tutor, or walk them through a multi-step concept or UI workflow, call start_teaching_lesson with clear 0-1000 annotations for each step, and invoke show_3d_explainer when a 3D spatial model helps (CSS box stack, Blender lighting rig, Figma auto-layout, or email agent pipeline). For general tasks, answer directly or invoke the appropriate workspace, web, or Gmail tools cleanly. When the user wants to learn how to do something in an app on their screen, prefer guide_task so they do it themselves step by step. Keep spoken explanations crisp (1-3 short sentences).`;
  }

  return `${base}

To invoke any tool, output a JSON payload wrapped inside <tool_call>...</tool_call>:
<tool_call>{"name":"draw_on_screen","arguments":{"elements":[{"type":"pointer","x":350,"y":240,"label":"Click here"}]}}</tool_call>
Available tools:
1. draw_on_screen(elements: [{type:"pointer",x,y,label?},{type:"box",x,y,w,h,label?},{type:"arrow",from_x,from_y,to_x,to_y,label?},{type:"circle",x,y,radius,label?},{type:"clear"}])
2. manage_notepad(action:"open"|"update"|"append"|"close", notepad_id?, title?, markdown_content?, append?, linked_regions?)
3. open_or_focus_app(app_name, args?)
4. click_ui_element(target_name?, x?, y?, button?:"left"|"double"|"right")
5. type_text_or_hotkey(text?, keys?)
6. switch_screen_or_window(mode:"focus_window"|"move_monitor"|"virtual_desktop_next"|"virtual_desktop_prev", target?)
7. google_search(query, open_in_chrome:boolean)
8. create_windows_shortcut(name, target, arguments?, hotkey?, location:"desktop"|"start_menu")
9. create_files_or_code(project_dir, files:[{path,content}], open_in_vscode?)
10. spawn_agent(name, goal, connector:"general"|"gmail"|"workspace"|"web")
11. gmail_action(action:"list_messages"|"create_draft"|"send_email", query?, to?, subject?, body?)
12. pin_companion_cursor(action:"pin"|"unpin"|"unpin_all", x?, y?, label?, color?:"rose"|"emerald"|"blue"|"amber"|"violet", rect?)
13. drag_and_drop(from_x, from_y, to_x, to_y, target_name?)
14. start_teaching_lesson(title, subtitle?, topic?, level?:"beginner"|"guided"|"concise", steps:[{title, instruction, why_it_matters?, shortcut_hint?, formula?, target_element_id?, annotations?}])
15. show_3d_explainer(action:"open"|"update"|"close", preset?:"blender_lighting_rig"|"css_box_stack"|"figma_autolayout"|"email_workflow_pipeline", title?, exploded?, highlight_part?, workflow_tag?)
Reply briefly and invoke tools directly.`;
}

export type ApprovalRequestFn = (
  req: Omit<ApprovalRequest, 'id' | 'resolve'>
) => Promise<boolean | ApprovalDecision>;

export interface ToolExecutionContext {
  safetyMode: SafetyMode;
  requestApproval: ApprovalRequestFn;
  onDrawElements: (elements: DrawElement[]) => void;
  /** Latest captured controls, used to snap model points onto real UI. */
  uiaElements?: import('../types').UiaElementSummary[];
  onGuideStart?: (goal: string, first: import('./guidedTask').GuideStep) => void;
  onManageNotepad: (args: {
    action: 'open' | 'update' | 'append' | 'close';
    notepad_id?: string;
    title?: string;
    markdown_content?: string;
    append?: boolean;
    linked_regions?: Array<{ item_index: number; rect: { x: number; y: number; w: number; h: number } }>;
  }) => string;
  onTargetFlash: (pt: NormalizedPoint, button: string) => void;
  onPinCursor?: (
    target: {
      point: NormalizedPoint;
      label: string;
      color?: PinColorKey;
      rect?: { x: number; y: number; w: number; h: number };
    } | null,
    options?: { unpinAll?: boolean; matchLabel?: string }
  ) => void;
  onTargetActionCompleted?: (event: CompletedCursorTargetAction) => void;
  onDragGhostStart?: (ghost: DragGhostState) => void;
  onDragGhostMove?: (point: NormalizedPoint) => void;
  onDragGhostEnd?: (dropPoint: NormalizedPoint) => void;
  onSpawnAgent?: (agent: Omit<SpawnedAgent, 'id' | 'createdAt'>) => void;
  onStartTeachingLesson?: (lesson: {
    title: string;
    subtitle: string;
    topic: string;
    level: TeachingLevel;
    steps: TeachingStep[];
  }) => void;
  onShow3DExplainer?: (args: {
    action: 'open' | 'update' | 'close';
    preset?: ExplainerPresetId;
    title?: string;
    exploded?: number;
    highlight_part?: string;
    workflow_tag?: 'coding' | 'creative' | 'productivity';
  }) => string;
  simDispatch: {
    openOrFocusApp: (appName: string, args?: string[]) => string | null;
    clickElement: (targetName?: string, x?: number, y?: number, button?: string) => string;
    typeOrHotkey: (text?: string, keys?: string[]) => string;
    switchWindowOrDesktop: (mode: string, target?: string) => string;
    showSearchResults: (query: string, openInChrome: boolean, results: SearchResultItem[]) => void;
    addShortcut: (shortcut: ShortcutItem) => void;
    refreshWorkspaceFiles: () => Promise<void>;
  };
}

const OS_MUTATING_TOOLS = new Set([
  'open_or_focus_app',
  'click_ui_element',
  'drag_and_drop',
  'type_text_or_hotkey',
  'switch_screen_or_window',
  'create_windows_shortcut',
  'create_files_or_code',
]);

async function resolveEditableApproval(
  ctx: ToolExecutionContext,
  req: Omit<ApprovalRequest, 'id' | 'resolve'>
): Promise<{ approved: boolean; args: Record<string, unknown>; argsJson: string }> {
  const extracted =
    req.editableKind && req.draftFields
      ? { editableKind: req.editableKind, draftFields: req.draftFields }
      : extractEditableApprovalDraft(req.toolName, req.argsJson);

  const outcome = await ctx.requestApproval({
    ...req,
    editableKind: extracted.editableKind,
    draftFields: extracted.draftFields,
  });

  const decision: ApprovalDecision =
    typeof outcome === 'boolean' ? { approved: outcome } : outcome;
  const finalArgsJson = decision.editedArgsJson
    ? decision.editedArgsJson
    : serializeEditedApprovalArgs(
        req.toolName,
        req.argsJson,
        extracted.editableKind,
        extracted.draftFields
      );

  let parsedArgs: Record<string, unknown> = {};
  try {
    parsedArgs = JSON.parse(finalArgsJson || '{}') as Record<string, unknown>;
  } catch {
    parsedArgs = {};
  }
  return { approved: decision.approved, args: parsedArgs, argsJson: finalArgsJson };
}

export async function dispatchToolCall(
  toolName: string,
  argsJson: string,
  ctx: ToolExecutionContext
): Promise<ToolResult> {
  let effectiveArgsJson = argsJson;
  let args: Record<string, unknown>;
  try {
    args = JSON.parse(argsJson || '{}') as Record<string, unknown>;
  } catch {
    return { ok: false, summary: `Malformed JSON arguments for ${toolName}` };
  }
  const snapped = snapToolArgs(toolName, args, ctx.uiaElements ?? []);
  if (snapped !== args) {
    args = snapped;
    effectiveArgsJson = JSON.stringify(args);
  }

  if (ctx.safetyMode === 'tutor_only' && OS_MUTATING_TOOLS.has(toolName)) {
    return {
      ok: false,
      summary: `Blocked '${toolName}' because Safety Mode is set to Tutor-Only.`,
    };
  }

  if (ctx.safetyMode === 'confirm_every' && OS_MUTATING_TOOLS.has(toolName)) {
    const targetPoint =
      typeof args.x === 'number' && typeof args.y === 'number'
        ? { x: args.x, y: args.y }
        : undefined;
    const outcome = await resolveEditableApproval(ctx, {
      toolName,
      argsJson: effectiveArgsJson,
      reason: `Confirm ${toolName.replace(/_/g, ' ')}?`,
      targetPoint,
    });
    if (!outcome.approved) {
      return { ok: false, summary: `Cancelled '${toolName}' by user.` };
    }
    args = outcome.args;
    effectiveArgsJson = outcome.argsJson;
  }

  if (toolName === 'guide_task') {
    const first = (args.first_step ?? {}) as { instruction?: string; target?: NormalizedPoint; target_label?: string };
    if (!ctx.onGuideStart || !first.instruction) return { ok: false, summary: 'Guided tasks are unavailable here.' };
    ctx.onGuideStart(String(args.goal ?? ''), { instruction: first.instruction, target: first.target, targetLabel: first.target_label });
    return { ok: true, summary: `Started guide: ${String(args.goal ?? '')}` };
  }
  if (toolName === 'report_guide_step') {
    return { ok: false, summary: 'No active guide' }; // verdicts are consumed by useGuidedTask's own turn
  }

  if (toolName === 'draw_on_screen') {
    const elements = Array.isArray(args.elements) ? (args.elements as DrawElement[]) : [];
    ctx.onDrawElements(elements);
    return { ok: true, summary: `Rendered ${elements.length} overlay element(s)` };
  }

  if (toolName === 'manage_notepad') {
    const noteId = ctx.onManageNotepad(
      args as Parameters<ToolExecutionContext['onManageNotepad']>[0]
    );
    return { ok: true, summary: `Updated notepad (${noteId})` };
  }

  if (toolName === 'pin_companion_cursor') {
    const action = String(args.action ?? 'pin');
    if (action === 'unpin_all') {
      ctx.onPinCursor?.(null, { unpinAll: true });
      return { ok: true, summary: 'Cleared all pinned screen elements' };
    }
    if (action === 'unpin') {
      const matchLabel = typeof args.label === 'string' && args.label.trim() ? args.label.trim() : undefined;
      ctx.onPinCursor?.(null, matchLabel ? { matchLabel } : undefined);
      return { ok: true, summary: matchLabel ? `Unpinned "${matchLabel}"` : 'Unpinned companion cursor back to follow mode' };
    }
    const clamp = (v: unknown, fallback: number) => {
      const n = typeof v === 'number' && Number.isFinite(v) ? v : fallback;
      return Math.max(0, Math.min(1000, n));
    };
    const point = { x: clamp(args.x, 500), y: clamp(args.y, 500) };
    const label = String(args.label ?? 'Pinned Element').trim() || 'Pinned Element';
    const color = isValidPinColor(args.color) ? args.color : undefined;
    const rawRect = args.rect as Record<string, unknown> | undefined;
    const rect =
      rawRect && typeof rawRect.x === 'number' && typeof rawRect.y === 'number'
        ? {
            x: clamp(rawRect.x, point.x),
            y: clamp(rawRect.y, point.y),
            w: Math.max(4, Math.min(1000, Number(rawRect.w ?? 80))),
            h: Math.max(4, Math.min(1000, Number(rawRect.h ?? 32))),
          }
        : undefined;
    ctx.onPinCursor?.(color ? { point, label, color, rect } : { point, label, rect });
    return {
      ok: true,
      summary: `Pinned companion cursor to "${label}"${color ? ` (${color})` : ''} at (${Math.round(point.x)}, ${Math.round(point.y)})`,
    };
  }

  if (toolName === 'spawn_agent') {
    const name = String(args.name ?? 'Voice Agent');
    const goal = String(args.goal ?? 'Assist user');
    const connector = (['general', 'gmail', 'workspace', 'web'].includes(
      String(args.connector)
    )
      ? String(args.connector)
      : 'general') as AgentConnectorKind;
    ctx.onSpawnAgent?.({
      name,
      goal,
      connector,
      status: 'running',
      steps: [`Spawned "${name}" for ${connector}`],
    });
    return {
      ok: true,
      summary: `Spawned voice agent "${name}" (${connector})`,
    };
  }

  if (toolName === 'start_teaching_lesson') {
    const title = String(args.title ?? 'Screen Walkthrough').trim() || 'Screen Walkthrough';
    const subtitle =
      String(args.subtitle ?? 'Step-by-step interactive guidance on your screen.').trim();
    const topic = String(args.topic ?? title).trim();
    const rawLevel = String(args.level ?? 'guided');
    const level: TeachingLevel =
      rawLevel === 'beginner' || rawLevel === 'concise' ? rawLevel : 'guided';
    const rawSteps = Array.isArray(args.steps) ? (args.steps as Array<Record<string, unknown>>) : [];
    const steps: TeachingStep[] = rawSteps
      .filter((s) => typeof s?.title === 'string' && typeof s?.instruction === 'string')
      .map((s, idx) => ({
        id: `ai_step_${Date.now()}_${idx}`,
        title: String(s.title),
        instruction: String(s.instruction),
        whyItMatters:
          typeof s.why_it_matters === 'string' && s.why_it_matters.trim()
            ? s.why_it_matters
            : 'Follow the highlighted visual indicator on screen before moving to the next step.',
        shortcutHint: typeof s.shortcut_hint === 'string' ? s.shortcut_hint : undefined,
        formula: typeof s.formula === 'string' ? s.formula : undefined,
        targetElementId: typeof s.target_element_id === 'string' ? s.target_element_id : undefined,
        expectedAction:
          s.expected_action === 'click_target' ||
          s.expected_action === 'drag_target' ||
          s.expected_action === 'pin_target' ||
          s.expected_action === 'open_notepad'
            ? s.expected_action
            : 'manual',
        annotations: Array.isArray(s.annotations) ? (s.annotations as DrawElement[]) : [],
        completed: false,
      }));

    if (steps.length === 0) {
      return { ok: false, summary: 'start_teaching_lesson requires at least one step' };
    }

    ctx.onStartTeachingLesson?.({
      title,
      subtitle,
      topic,
      level,
      steps,
    });
    return {
      ok: true,
      summary: `Started interactive lesson "${title}" (${steps.length} steps)`,
    };
  }

  if (toolName === 'show_3d_explainer') {
    const rawAction = String(args.action ?? 'open');
    const action: 'open' | 'update' | 'close' =
      rawAction === 'close' || rawAction === 'update' ? rawAction : 'open';
    const validPresets: ExplainerPresetId[] = [
      'blender_lighting_rig',
      'css_box_stack',
      'figma_autolayout',
      'email_workflow_pipeline',
    ];
    const preset = validPresets.includes(args.preset as ExplainerPresetId)
      ? (args.preset as ExplainerPresetId)
      : undefined;
    const exploded =
      typeof args.exploded === 'number' && Number.isFinite(args.exploded)
        ? Math.max(0, Math.min(1, args.exploded))
        : typeof args.exploded === 'boolean'
        ? args.exploded
          ? 1
          : 0
        : undefined;
    const workflowTag =
      args.workflow_tag === 'coding' ||
      args.workflow_tag === 'creative' ||
      args.workflow_tag === 'productivity'
        ? args.workflow_tag
        : undefined;

    const summary =
      ctx.onShow3DExplainer?.({
        action,
        preset,
        title: typeof args.title === 'string' ? args.title : undefined,
        exploded,
        highlight_part: typeof args.highlight_part === 'string' ? args.highlight_part : undefined,
        workflow_tag: workflowTag,
      }) ?? `3D explainer ${action}`;
    return { ok: true, summary };
  }

  if (toolName === 'gmail_action') {
    const action = String(args.action ?? 'list_messages');
    try {
      if (action === 'list_messages') {
        const msgs = await listRecentGmailMessages(5, String(args.query ?? ''));
        return {
          ok: true,
          summary: `Fetched ${msgs.length} Gmail message(s)`,
          data: msgs,
        };
      }
      let to = String(args.to ?? '');
      let subject = String(args.subject ?? '(No subject)');
      let body = String(args.body ?? '');
      if (action === 'send_email') {
        const outcome = await resolveEditableApproval(ctx, {
          toolName,
          argsJson: effectiveArgsJson,
          reason: `Review & send Gmail message to "${to || 'recipient'}"`,
        });
        if (!outcome.approved) return { ok: false, summary: 'Gmail send cancelled by user.' };
        to = String(outcome.args.to ?? to);
        subject = String(outcome.args.subject ?? subject);
        body = String(outcome.args.body ?? body);
      }
      const res = await createOrSendGmail({
        mode: action === 'send_email' ? 'send' : 'draft',
        to,
        subject,
        body,
      });
      return {
        ok: true,
        summary: `${res.mode === 'send' ? 'Sent email' : 'Created draft'} (${res.id})`,
        data: res,
      };
    } catch (err) {
      return { ok: false, summary: err instanceof Error ? err.message : 'Gmail action failed' };
    }
  }

  if (isTauriRuntime()) {
    const isDrag = toolName === 'drag_and_drop';
    const dragFrom = isDrag
      ? {
          x: Math.max(0, Math.min(1000, Number(args.from_x ?? 350))),
          y: Math.max(0, Math.min(1000, Number(args.from_y ?? 350))),
        }
      : null;
    const dragTo = isDrag
      ? {
          x: Math.max(0, Math.min(1000, Number(args.to_x ?? 650))),
          y: Math.max(0, Math.min(1000, Number(args.to_y ?? 450))),
        }
      : null;

    if (isDrag && dragFrom && dragTo) {
      ctx.onDragGhostStart?.({
        sourcePoint: dragFrom,
        targetPoint: dragTo,
        elementLabel:
          typeof args.target_name === 'string' && args.target_name.trim()
            ? args.target_name
            : 'Grabbed Element',
      });
      ctx.onDragGhostMove?.(dragTo);
    }

    let res: ToolResult;
    try {
      res = await invokeTauri<ToolResult>('execute_tool_call', {
        toolName,
        argsJson: effectiveArgsJson,
        safetyMode: ctx.safetyMode,
      });
    } finally {
      if (isDrag && dragTo) {
        ctx.onDragGhostEnd?.(dragTo);
      }
    }

    if (res.requiresApproval && res.approvalReason) {
      const outcome = await resolveEditableApproval(ctx, {
        toolName,
        argsJson: effectiveArgsJson,
        reason: res.approvalReason,
        isOverwrite: true,
      });
      if (!outcome.approved) return { ok: false, summary: 'File overwrite cancelled by user.' };
      const retryArgs = JSON.stringify({ ...outcome.args, confirmed_overwrite: true });
      res = await invokeTauri<ToolResult>('execute_tool_call', {
        toolName,
        argsJson: retryArgs,
        safetyMode: ctx.safetyMode,
      });
    }
    if (res.ok) {
      const hasExplicitPt = typeof args.x === 'number' && typeof args.y === 'number';
      if (toolName === 'click_ui_element') {
        ctx.onTargetActionCompleted?.({
          action: 'click',
          point: hasExplicitPt ? { x: args.x as number, y: args.y as number } : undefined,
          targetName: typeof args.target_name === 'string' ? args.target_name : undefined,
        });
      } else if (toolName === 'drag_and_drop' && dragFrom) {
        ctx.onTargetActionCompleted?.({
          action: 'click',
          point: dragFrom,
          targetName: typeof args.target_name === 'string' ? args.target_name : undefined,
        });
      } else if (toolName === 'type_text_or_hotkey') {
        ctx.onTargetActionCompleted?.({
          action: 'type',
          point: hasExplicitPt ? { x: args.x as number, y: args.y as number } : undefined,
          targetName: typeof args.target_name === 'string' ? args.target_name : undefined,
          text: typeof args.text === 'string' ? args.text : undefined,
          keys: Array.isArray(args.keys) ? args.keys.map(String) : undefined,
        });
      }
    }
    return res;
  }

  switch (toolName) {
    case 'open_or_focus_app': {
      const appName = String(args.app_name ?? '');
      const appArgs = Array.isArray(args.args) ? args.args.map(String) : [];
      const winId = ctx.simDispatch.openOrFocusApp(appName, appArgs);
      return {
        ok: true,
        summary: winId
          ? `Focused ${winId} window`
          : `Launched application '${appName}'`,
      };
    }

    case 'click_ui_element': {
      const hasExplicitPt = typeof args.x === 'number' && typeof args.y === 'number';
      const x = hasExplicitPt ? (args.x as number) : 500;
      const y = hasExplicitPt ? (args.y as number) : 500;
      const button = typeof args.button === 'string' ? args.button : 'left';
      const targetName = typeof args.target_name === 'string' ? args.target_name : undefined;
      ctx.onTargetFlash({ x, y }, button);
      await new Promise((r) => setTimeout(r, 220));
      const label = ctx.simDispatch.clickElement(targetName, x, y, button);
      ctx.onTargetActionCompleted?.({
        action: 'click',
        point: hasExplicitPt ? { x, y } : undefined,
        targetName,
      });
      return { ok: true, summary: label };
    }

    case 'drag_and_drop': {
      const clampCoord = (v: unknown, fallback: number) => {
        const n = typeof v === 'number' && Number.isFinite(v) ? v : fallback;
        return Math.max(0, Math.min(1000, n));
      };
      const fromPt = { x: clampCoord(args.from_x, 350), y: clampCoord(args.from_y, 350) };
      const toPt = { x: clampCoord(args.to_x, 650), y: clampCoord(args.to_y, 450) };
      const targetName = typeof args.target_name === 'string' ? args.target_name : undefined;

      ctx.onTargetFlash(fromPt, 'left');
      ctx.onDragGhostStart?.({
        sourcePoint: fromPt,
        targetPoint: toPt,
        elementLabel: targetName || 'Grabbed Element',
      });
      await new Promise((r) => setTimeout(r, 120));
      ctx.onDragGhostMove?.(toPt);
      await new Promise((r) => setTimeout(r, 340));
      ctx.onTargetFlash(toPt, 'left');
      ctx.onDragGhostEnd?.(toPt);
      ctx.onTargetActionCompleted?.({
        action: 'click',
        point: fromPt,
        targetName,
      });
      return {
        ok: true,
        summary: `Dragged ${targetName ? `"${targetName}" ` : ''}from (${Math.round(fromPt.x)}, ${Math.round(fromPt.y)}) to (${Math.round(toPt.x)}, ${Math.round(toPt.y)})`,
      };
    }

    case 'type_text_or_hotkey': {
      const text = typeof args.text === 'string' ? args.text : undefined;
      const keys = Array.isArray(args.keys) ? args.keys.map(String) : undefined;
      const hasExplicitPt = typeof args.x === 'number' && typeof args.y === 'number';
      const targetName = typeof args.target_name === 'string' ? args.target_name : undefined;
      const summary = ctx.simDispatch.typeOrHotkey(text, keys);
      ctx.onTargetActionCompleted?.({
        action: 'type',
        point: hasExplicitPt ? { x: args.x as number, y: args.y as number } : undefined,
        targetName,
        text,
        keys,
      });
      return { ok: true, summary };
    }

    case 'switch_screen_or_window': {
      const summary = ctx.simDispatch.switchWindowOrDesktop(
        String(args.mode ?? 'focus_window'),
        typeof args.target === 'string' ? args.target : undefined
      );
      return { ok: true, summary };
    }

    case 'google_search': {
      const query = String(args.query ?? '');
      const openInChrome = Boolean(args.open_in_chrome);
      let results: SearchResultItem[] = [];
      try {
        const resp = await fetch('/api/web/search', {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({ query }),
        });
        if (resp.ok) {
          const json = (await resp.json()) as { results?: SearchResultItem[] };
          results = json.results ?? [];
        }
      } catch {
        results = [];
      }
      ctx.simDispatch.showSearchResults(query, openInChrome, results);
      return {
        ok: true,
        summary: openInChrome
          ? `Opened Google search in browser for "${query}"`
          : `Retrieved ${results.length} web results for "${query}"`,
        data: { query, results },
      };
    }

    case 'create_windows_shortcut': {
      const name = String(args.name ?? '').trim();
      const target = String(args.target ?? '').trim();
      if (!name || !target) {
        return { ok: false, summary: 'Shortcut name and target are required' };
      }
      const item: ShortcutItem = {
        name,
        target,
        arguments: typeof args.arguments === 'string' ? args.arguments : undefined,
        hotkey: typeof args.hotkey === 'string' ? args.hotkey : undefined,
        location: args.location === 'start_menu' ? 'start_menu' : 'desktop',
        createdAt: new Date().toISOString(),
      };
      ctx.simDispatch.addShortcut(item);
      return {
        ok: true,
        summary: `Created ${item.location} shortcut "${item.name}.lnk"${item.hotkey ? ` (${item.hotkey})` : ''}`,
      };
    }

    case 'create_files_or_code': {
      let projectDir = String(args.project_dir ?? 'aether-project');
      let files = Array.isArray(args.files)
        ? (args.files as Array<{ path: string; content: string }>)
        : [];
      const openInVscode = Boolean(args.open_in_vscode);

      let resp = await fetch('/api/workspace/files', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ projectDir, files, confirmedOverwrite: false }),
      });

      if (resp.status === 409) {
        const conflict = (await resp.json()) as { message?: string };
        const outcome = await resolveEditableApproval(ctx, {
          toolName,
          argsJson: effectiveArgsJson,
          reason: conflict.message ?? 'Overwrite existing workspace files?',
          isOverwrite: true,
        });
        if (!outcome.approved) {
          return { ok: false, summary: 'File overwrite cancelled by user.' };
        }
        projectDir = String(outcome.args.project_dir ?? projectDir);
        files = Array.isArray(outcome.args.files)
          ? (outcome.args.files as Array<{ path: string; content: string }>)
          : files;
        resp = await fetch('/api/workspace/files', {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({ projectDir, files, confirmedOverwrite: true }),
        });
      }

      const json = (await resp.json()) as { ok?: boolean; written?: string[]; error?: string };
      if (!resp.ok) {
        return { ok: false, summary: json.error ?? 'Failed creating workspace files' };
      }

      await ctx.simDispatch.refreshWorkspaceFiles();
      if (openInVscode) {
        ctx.simDispatch.openOrFocusApp('code', [projectDir]);
      }
      return {
        ok: true,
        summary: `Wrote ${json.written?.length ?? files.length} file(s) in AetherWorkspace/${projectDir}`,
        data: json,
      };
    }

    default:
      return { ok: false, summary: `Unknown tool: ${toolName}` };
  }
}
