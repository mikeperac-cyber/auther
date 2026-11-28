import { describe, expect, it, vi } from 'vitest';
import {
  clampPoint,
  clampRect,
  findSmartNotepadPosition,
  getContainedMediaBounds,
  normToPixel,
  pixelToNorm,
} from '../coordinates';
import { XmlToolCallStreamParser } from '../runtimeBridge';
import { buildSystemPrompt, dispatchToolCall } from '../toolDispatcher';
import { inferPinColorFromUia } from '../pinPresets';
import {
  classifyUiaElementAction,
  resolveContextualUiaAction,
} from '../uiaActions';
import { findPinToAutoUnpin } from '../pinAutoUnpin';
import { buildDragTetherPath } from '../dragTether';
import {
  appendLinkedStepToNotepad,
  findNextStepIndex,
  rectCenterNorm,
} from '../notepadSteps';
import { parseVoiceAgentCommand } from '../voiceAgentParser';
import {
  BUILT_IN_LESSONS,
  createFallbackLessonForTopic,
  instantiateBuiltInLesson,
  resolveDynamicStepAnnotations,
  teachingLessonToMarkdown,
} from '../teachingLessons';
import {
  cleanDictationTranscript,
  describeEditableTarget,
  injectTextIntoEditableElement,
} from '../dictationInjector';
import {
  EXPLAINER_PRESETS,
  EXPLAINER_PRESET_LIST,
  inferPresetForTopic,
} from '../explainerPresets';
import type { NotepadDocument, PinnedCursorTarget, UiaElementSummary } from '../../types';

describe('Normalized 0-1000 Coordinate Math', () => {
  it('clamps points and rectangles strictly within [0, 1000]', () => {
    expect(clampPoint({ x: -25, y: 1420 })).toEqual({ x: 0, y: 1000 });
    expect(clampRect({ x: 950, y: 900, w: 150, h: 200 })).toEqual({
      x: 950,
      y: 900,
      w: 50,
      h: 100,
    });
  });

  it('converts bidirectionally between normalized and physical pixels', () => {
    const bounds = { originX: 1920, originY: 0, widthPx: 1920, heightPx: 1080 };
    const px = normToPixel({ x: 500, y: 250 }, bounds);
    expect(px).toEqual({ x: 2880, y: 270 });
    const norm = pixelToNorm(2880, 270, bounds);
    expect(norm).toEqual({ x: 500, y: 250 });
  });

  it('places floating notepads away from highlighted screen regions', () => {
    const bounds = { originX: 0, originY: 0, widthPx: 1440, heightPx: 900 };
    const pos = findSmartNotepadPosition(bounds, { w: 400, h: 360 }, [
      { x: 650, y: 50, w: 300, h: 300 },
    ]);
    expect(pos.x).toBe(24);
  });

  it('calculates exact letterboxed bounds for object-contain live screen streams', () => {
    // 16:9 shared screen inside a 1000x1000 square viewport -> height = 562.5, top offset = 218.75
    const b = getContainedMediaBounds(
      { originX: 0, originY: 50, widthPx: 1000, heightPx: 1000 },
      1920,
      1080
    );
    expect(b.originX).toBe(0);
    expect(b.originY).toBeCloseTo(268.75, 2);
    expect(b.widthPx).toBe(1000);
    expect(b.heightPx).toBeCloseTo(562.5, 2);
  });
});

describe('XmlToolCallStreamParser', () => {
  it('extracts split <tool_call> blocks cleanly across arbitrary chunks', () => {
    const parser = new XmlToolCallStreamParser();
    const c1 = parser.push('Pointing now. <tool_c');
    expect(c1.visibleText).toBe('Pointing now. ');
    expect(c1.toolCalls).toHaveLength(0);

    const c2 = parser.push('all>{"name":"draw_on_screen","arguments":{"elements":[{"type":"pointer","x":200,"y":300}]}}</tool_c');
    expect(c2.toolCalls).toHaveLength(0);

    const c3 = parser.push('all> Done.');
    expect(c3.toolCalls).toHaveLength(1);
    expect(c3.toolCalls[0].name).toBe('draw_on_screen');
    expect(JSON.parse(c3.toolCalls[0].argumentsJson)).toEqual({
      elements: [{ type: 'pointer', x: 200, y: 300 }],
    });
    expect(c3.visibleText).toBe(' Done.');
  });
});

describe('Tool Dispatcher & Safety Policies', () => {
  const baseSim = {
    openOrFocusApp: vi.fn(() => 'chrome' as const),
    clickElement: vi.fn(() => 'Clicked'),
    typeOrHotkey: vi.fn(() => 'Typed'),
    switchWindowOrDesktop: vi.fn(() => 'Switched'),
    showSearchResults: vi.fn(),
    addShortcut: vi.fn(),
    refreshWorkspaceFiles: vi.fn(async () => {}),
  };

  it('blocks OS mutations in tutor_only mode while allowing draw_on_screen', async () => {
    const drawMock = vi.fn();
    const blocked = await dispatchToolCall(
      'open_or_focus_app',
      JSON.stringify({ app_name: 'chrome' }),
      {
        safetyMode: 'tutor_only',
        requestApproval: async () => true,
        onDrawElements: drawMock,
        onManageNotepad: () => 'n1',
        onTargetFlash: vi.fn(),
        simDispatch: baseSim,
      }
    );
    expect(blocked.ok).toBe(false);
    expect(blocked.summary).toContain('Tutor-Only');

    const allowed = await dispatchToolCall(
      'draw_on_screen',
      JSON.stringify({ elements: [{ type: 'pointer', x: 100, y: 100 }] }),
      {
        safetyMode: 'tutor_only',
        requestApproval: async () => true,
        onDrawElements: drawMock,
        onManageNotepad: () => 'n1',
        onTargetFlash: vi.fn(),
        simDispatch: baseSim,
      }
    );
    expect(allowed.ok).toBe(true);
    expect(drawMock).toHaveBeenCalledTimes(1);
  });

  it('validates shortcut creation and registers shortcuts safely', async () => {
    const addShortcut = vi.fn();
    const res = await dispatchToolCall(
      'create_windows_shortcut',
      JSON.stringify({
        name: 'Launch Gmail',
        target: 'chrome.exe',
        hotkey: 'Ctrl+Alt+G',
        location: 'desktop',
      }),
      {
        safetyMode: 'voice_auto',
        requestApproval: async () => true,
        onDrawElements: vi.fn(),
        onManageNotepad: () => 'n1',
        onTargetFlash: vi.fn(),
        simDispatch: { ...baseSim, addShortcut },
      }
    );
    expect(res.ok).toBe(true);
    expect(addShortcut).toHaveBeenCalledTimes(1);
  });

  it('builds compact XML system prompts when compact mode is enabled', () => {
    const prompt = buildSystemPrompt(true, true, null);
    expect(prompt).toContain('<tool_call>');
    expect(prompt).toContain('0-1000');
  });
});

import { buildMarkdownFilename, exportMarkdownToLocalFs } from '../notepadExport';

describe('Notepad Local Markdown Export', () => {
  it('sanitizes note titles into clean .md filenames', () => {
    expect(buildMarkdownFilename('Architecture Notes: v2!')).toBe('architecture-notes-v2.md');
    expect(buildMarkdownFilename('')).toBe('aether-note.md');
  });

  it('writes markdown to local workspace endpoint when File System Access picker is unavailable', async () => {
    const fetchMock = vi.fn(async () => new Response(JSON.stringify({ ok: true }), { status: 200 }));
    vi.stubGlobal('fetch', fetchMock);
    vi.stubGlobal('window', {});

    const res = await exportMarkdownToLocalFs('Sprint Plan', '# Sprint Plan\n\n- [x] Shipped');
    expect(res.cancelled).toBeUndefined();
    expect(res.filename).toBe('sprint-plan.md');
    expect(res.locationLabel).toBe('aether_workspace/notes/sprint-plan.md');
    expect(fetchMock).toHaveBeenCalledWith(
      '/api/workspace/files',
      expect.objectContaining({ method: 'POST' })
    );

    vi.unstubAllGlobals();
  });
});

describe('Voice-Spawned Agents & Connector Safety Gates', () => {
  const baseSim = {
    openOrFocusApp: vi.fn(() => 'flstudio' as const),
    clickElement: vi.fn(() => 'Clicked'),
    typeOrHotkey: vi.fn(() => 'Typed'),
    switchWindowOrDesktop: vi.fn(() => 'Switched'),
    showSearchResults: vi.fn(),
    addShortcut: vi.fn(),
    refreshWorkspaceFiles: vi.fn(async () => {}),
  };

  it('spawns voice-triggered agents without a terminal', async () => {
    const onSpawnAgent = vi.fn();
    const res = await dispatchToolCall(
      'spawn_agent',
      JSON.stringify({
        name: 'Inbox Triage',
        goal: 'Summarize unread emails',
        connector: 'gmail',
      }),
      {
        safetyMode: 'voice_auto',
        requestApproval: async () => true,
        onDrawElements: vi.fn(),
        onManageNotepad: () => 'n1',
        onTargetFlash: vi.fn(),
        onSpawnAgent,
        simDispatch: baseSim,
      }
    );
    expect(res.ok).toBe(true);
    expect(onSpawnAgent).toHaveBeenCalledWith(
      expect.objectContaining({
        name: 'Inbox Triage',
        connector: 'gmail',
      })
    );
  });

  it('requires explicit confirmation before sending a Gmail message', async () => {
    const requestApproval = vi.fn(async () => false);
    const res = await dispatchToolCall(
      'gmail_action',
      JSON.stringify({
        action: 'send_email',
        to: 'alex@example.com',
        subject: 'Update',
        body: 'Hello',
      }),
      {
        safetyMode: 'voice_auto',
        requestApproval,
        onDrawElements: vi.fn(),
        onManageNotepad: () => 'n1',
        onTargetFlash: vi.fn(),
        simDispatch: baseSim,
      }
    );
    expect(requestApproval).toHaveBeenCalledTimes(1);
    expect(res.ok).toBe(false);
    expect(res.summary).toContain('cancelled');
  });

  it('pins and unpins the companion cursor with clamped coordinates even in tutor_only mode', async () => {
    const onPinCursor = vi.fn();
    const pinRes = await dispatchToolCall(
      'pin_companion_cursor',
      JSON.stringify({
        action: 'pin',
        x: 1240,
        y: -15,
        label: 'Google Search Bar',
        rect: { x: 250, y: 120, w: 480, h: 44 },
      }),
      {
        safetyMode: 'tutor_only',
        requestApproval: async () => false,
        onDrawElements: vi.fn(),
        onManageNotepad: () => 'n1',
        onTargetFlash: vi.fn(),
        onPinCursor,
        simDispatch: baseSim,
      }
    );

    expect(pinRes.ok).toBe(true);
    expect(pinRes.summary).toContain('Google Search Bar');
    expect(onPinCursor).toHaveBeenCalledWith({
      point: { x: 1000, y: 0 },
      label: 'Google Search Bar',
      rect: { x: 250, y: 120, w: 480, h: 44 },
    });

    const unpinRes = await dispatchToolCall(
      'pin_companion_cursor',
      JSON.stringify({ action: 'unpin' }),
      {
        safetyMode: 'tutor_only',
        requestApproval: async () => false,
        onDrawElements: vi.fn(),
        onManageNotepad: () => 'n1',
        onTargetFlash: vi.fn(),
        onPinCursor,
        simDispatch: baseSim,
      }
    );

    expect(unpinRes.ok).toBe(true);
    expect(onPinCursor).toHaveBeenLastCalledWith(null, undefined);
  });

  it('supports pin colors, category inference, and unpin_all for multiple pinned elements', async () => {
    expect(inferPinColorFromUia('Edit', 'Search Box')).toBe('blue');
    expect(inferPinColorFromUia('Button', 'Submit')).toBe('emerald');

    const onPinCursor = vi.fn();
    const res = await dispatchToolCall(
      'pin_companion_cursor',
      JSON.stringify({
        action: 'pin',
        x: 320,
        y: 180,
        label: 'Main Search',
        color: 'blue',
      }),
      {
        safetyMode: 'voice_auto',
        requestApproval: async () => true,
        onDrawElements: vi.fn(),
        onManageNotepad: () => 'n1',
        onTargetFlash: vi.fn(),
        onPinCursor,
        simDispatch: baseSim,
      }
    );
    expect(res.ok).toBe(true);
    expect(onPinCursor).toHaveBeenCalledWith({
      point: { x: 320, y: 180 },
      label: 'Main Search',
      color: 'blue',
      rect: undefined,
    });

    const clearRes = await dispatchToolCall(
      'pin_companion_cursor',
      JSON.stringify({ action: 'unpin_all' }),
      {
        safetyMode: 'voice_auto',
        requestApproval: async () => true,
        onDrawElements: vi.fn(),
        onManageNotepad: () => 'n1',
        onTargetFlash: vi.fn(),
        onPinCursor,
        simDispatch: baseSim,
      }
    );
    expect(clearRes.ok).toBe(true);
    expect(onPinCursor).toHaveBeenLastCalledWith(null, { unpinAll: true });
  });
});

describe('Contextual UIA Cursor Actions', () => {
  it('classifies supported UIA control types into copy, open, search, and toggle actions', () => {
    expect(
      classifyUiaElementAction({
        id: '1',
        name: 'Address Bar',
        controlType: 'Edit',
        rect: { x: 100, y: 40, w: 300, h: 30 },
      })?.kind
    ).toBe('copy');

    expect(
      classifyUiaElementAction({
        id: '2',
        name: 'Copy Snippet',
        controlType: 'Button',
        rect: { x: 100, y: 90, w: 90, h: 30 },
      })?.kind
    ).toBe('copy');

    expect(
      classifyUiaElementAction({
        id: '3',
        name: 'Search Gmail...',
        controlType: 'Edit',
        rect: { x: 100, y: 140, w: 220, h: 30 },
      })?.kind
    ).toBe('search');

    expect(
      classifyUiaElementAction({
        id: '4',
        name: 'Open Settings',
        controlType: 'Button',
        rect: { x: 100, y: 190, w: 120, h: 32 },
      })?.kind
    ).toBe('open');

    expect(
      classifyUiaElementAction({
        id: '5',
        name: 'Auto-follow',
        controlType: 'CheckBox',
        rect: { x: 100, y: 240, w: 110, h: 24 },
      })?.kind
    ).toBe('toggle');

    expect(
      classifyUiaElementAction({
        id: '6',
        name: 'Desktop Window',
        controlType: 'Window',
        rect: { x: 0, y: 0, w: 1000, h: 1000 },
      })
    ).toBeNull();
  });

  it('resolves the tightest nested supported UIA control at the hovered coordinate', () => {
    const outerListItem = {
      id: 'outer',
      name: 'Result Card',
      controlType: 'ListItem',
      rect: { x: 100, y: 100, w: 400, h: 200 },
    };
    const innerCopyButton = {
      id: 'inner_btn',
      name: 'Copy Code',
      controlType: 'Button',
      rect: { x: 420, y: 120, w: 60, h: 28 },
    };
    const elements = [outerListItem, innerCopyButton];

    const onInner = resolveContextualUiaAction({ x: 440, y: 132 }, elements);
    expect(onInner?.element.id).toBe('inner_btn');
    expect(onInner?.kind).toBe('copy');
    expect(onInner?.label).toBe('Copy');

    const onOuterOnly = resolveContextualUiaAction({ x: 160, y: 180 }, elements);
    expect(onOuterOnly?.element.id).toBe('outer');
    expect(onOuterOnly?.kind).toBe('open');

    const outside = resolveContextualUiaAction({ x: 20, y: 20 }, elements);
    expect(outside).toBeNull();
  });
});

describe('Auto-Unpin on Completed Click or Type Actions', () => {
  const samplePins: PinnedCursorTarget[] = [
    {
      id: 'pin_search',
      point: { x: 300, y: 120 },
      label: 'Search Bar',
      color: 'blue',
      category: 'Search',
      rect: { x: 200, y: 100, w: 240, h: 40 },
      pinnedAt: 1000,
    },
    {
      id: 'pin_submit',
      point: { x: 720, y: 540 },
      label: 'Submit Button',
      color: 'emerald',
      category: 'Button',
      rect: { x: 680, y: 520, w: 90, h: 40 },
      pinnedAt: 1001,
    },
  ];

  it('matches and removes only the specific pin targeted by a click coordinate or target name', () => {
    const byPoint = findPinToAutoUnpin({
      pinnedTargets: samplePins,
      activePinId: 'pin_search',
      cursorPos: { x: 300, y: 120 },
      action: { action: 'click', point: { x: 710, y: 535 } },
    });
    expect(byPoint?.id).toBe('pin_submit');

    const byName = findPinToAutoUnpin({
      pinnedTargets: samplePins,
      activePinId: null,
      cursorPos: { x: 500, y: 500 },
      action: { action: 'click', targetName: 'Search Bar' },
    });
    expect(byName?.id).toBe('pin_search');

    const unrelatedClick = findPinToAutoUnpin({
      pinnedTargets: samplePins,
      activePinId: 'pin_search',
      cursorPos: { x: 300, y: 120 },
      action: { action: 'click', point: { x: 920, y: 910 } },
    });
    expect(unrelatedClick).toBeNull();
  });

  it('auto-unpins the active input pin after typing text, while ignoring unrelated hotkeys', () => {
    const typedInput = findPinToAutoUnpin({
      pinnedTargets: samplePins,
      activePinId: 'pin_search',
      cursorPos: { x: 300, y: 120 },
      action: { action: 'type', text: 'quarterly budget' },
    });
    expect(typedInput?.id).toBe('pin_search');

    const globalHotkey = findPinToAutoUnpin({
      pinnedTargets: samplePins,
      activePinId: 'pin_search',
      cursorPos: { x: 300, y: 120 },
      action: { action: 'type', keys: ['Ctrl', 'Tab'] },
    });
    expect(globalHotkey).toBeNull();
  });

  it('fires onTargetActionCompleted only when click or type dispatch succeeds', async () => {
    const simDispatch = {
      openOrFocusApp: vi.fn(() => 'chrome' as const),
      clickElement: vi.fn(() => 'Clicked'),
      typeOrHotkey: vi.fn(() => 'Typed'),
      switchWindowOrDesktop: vi.fn(() => 'Switched'),
      showSearchResults: vi.fn(),
      addShortcut: vi.fn(),
      refreshWorkspaceFiles: vi.fn(async () => {}),
    };

    let activePins = [...samplePins];
    let activePinId: string | null = 'pin_search';

    const onTargetActionCompleted = vi.fn((action) => {
      const match = findPinToAutoUnpin({
        pinnedTargets: activePins,
        activePinId,
        cursorPos: { x: 300, y: 120 },
        action,
      });
      if (match) {
        activePins = activePins.filter((p) => p.id !== match.id);
        if (activePinId === match.id) activePinId = null;
      }
    });

    // Cancelled click in confirm_every mode must NOT auto-unpin
    const cancelledRes = await dispatchToolCall(
      'click_ui_element',
      JSON.stringify({ x: 305, y: 125, target_name: 'Search Bar' }),
      {
        safetyMode: 'confirm_every',
        requestApproval: async () => false,
        onDrawElements: vi.fn(),
        onManageNotepad: () => 'n1',
        onTargetFlash: vi.fn(),
        onTargetActionCompleted,
        simDispatch,
      }
    );
    expect(cancelledRes.ok).toBe(false);
    expect(onTargetActionCompleted).not.toHaveBeenCalled();
    expect(activePins).toHaveLength(2);

    // Successful type action removes pin_search and keeps pin_submit intact
    const typeRes = await dispatchToolCall(
      'type_text_or_hotkey',
      JSON.stringify({ text: 'hello world' }),
      {
        safetyMode: 'voice_auto',
        requestApproval: async () => true,
        onDrawElements: vi.fn(),
        onManageNotepad: () => 'n1',
        onTargetFlash: vi.fn(),
        onTargetActionCompleted,
        simDispatch,
      }
    );
    expect(typeRes.ok).toBe(true);
    expect(activePins.map((p) => p.id)).toEqual(['pin_submit']);

    // Successful click on pin_submit removes pin_submit cleanly
    const clickRes = await dispatchToolCall(
      'click_ui_element',
      JSON.stringify({ x: 720, y: 540 }),
      {
        safetyMode: 'voice_auto',
        requestApproval: async () => true,
        onDrawElements: vi.fn(),
        onManageNotepad: () => 'n1',
        onTargetFlash: vi.fn(),
        onTargetActionCompleted,
        simDispatch,
      }
    );
    expect(clickRes.ok).toBe(true);
    expect(activePins).toHaveLength(0);
  });
});

describe('Drag-and-Drop Ghost State & Visual Tether', () => {
  it('builds a straight tether when distance is tiny and curved quadratic bezier tether when dragged', () => {
    const shortPath = buildDragTetherPath({ x: 100, y: 100 }, { x: 102, y: 101 });
    expect(shortPath).toBe('M 100.0 100.0 L 102.0 101.0');

    const draggedPath = buildDragTetherPath({ x: 100, y: 200 }, { x: 420, y: 360 });
    expect(draggedPath.startsWith('M 100.0 200.0 Q ')).toBe(true);
    expect(draggedPath.endsWith(' 420.0 360.0')).toBe(true);
  });

  it('drives onDragGhostStart, onDragGhostMove, and onDragGhostEnd and respects tutor_only safety mode', async () => {
    const simDispatch = {
      openOrFocusApp: vi.fn(() => 'chrome' as const),
      clickElement: vi.fn(() => 'Clicked'),
      typeOrHotkey: vi.fn(() => 'Typed'),
      switchWindowOrDesktop: vi.fn(() => 'Switched'),
      showSearchResults: vi.fn(),
      addShortcut: vi.fn(),
      refreshWorkspaceFiles: vi.fn(async () => {}),
    };

    const onDragGhostStart = vi.fn();
    const onDragGhostMove = vi.fn();
    const onDragGhostEnd = vi.fn();

    const blocked = await dispatchToolCall(
      'drag_and_drop',
      JSON.stringify({ from_x: 200, from_y: 250, to_x: 680, to_y: 420, target_name: 'File Card' }),
      {
        safetyMode: 'tutor_only',
        requestApproval: async () => true,
        onDrawElements: vi.fn(),
        onManageNotepad: () => 'n1',
        onTargetFlash: vi.fn(),
        onDragGhostStart,
        onDragGhostMove,
        onDragGhostEnd,
        simDispatch,
      }
    );
    expect(blocked.ok).toBe(false);
    expect(onDragGhostStart).not.toHaveBeenCalled();

    const okRes = await dispatchToolCall(
      'drag_and_drop',
      JSON.stringify({ from_x: 200, from_y: 250, to_x: 680, to_y: 420, target_name: 'File Card' }),
      {
        safetyMode: 'voice_auto',
        requestApproval: async () => true,
        onDrawElements: vi.fn(),
        onManageNotepad: () => 'n1',
        onTargetFlash: vi.fn(),
        onDragGhostStart,
        onDragGhostMove,
        onDragGhostEnd,
        simDispatch,
      }
    );
    expect(okRes.ok).toBe(true);
    expect(onDragGhostStart).toHaveBeenCalledWith({
      sourcePoint: { x: 200, y: 250 },
      targetPoint: { x: 680, y: 420 },
      elementLabel: 'File Card',
    });
    expect(onDragGhostMove).toHaveBeenCalledWith({ x: 680, y: 420 });
    expect(onDragGhostEnd).toHaveBeenCalledWith({ x: 680, y: 420 });
  });
});

describe('Built-in Interactive Screen Notepad Helpers', () => {
  it('computes clamped region centers and next sequential step index', () => {
    expect(rectCenterNorm({ x: 200, y: 100, w: 120, h: 40 })).toEqual({
      x: 260,
      y: 120,
    });
    expect(rectCenterNorm({ x: 960, y: 980, w: 120, h: 60 })).toEqual({
      x: 1000,
      y: 1000,
    });

    const md = '# Title\n## Subtitle\n\n1. First step\n2. Second step\n';
    expect(findNextStepIndex(md)).toBe(3);
    expect(findNextStepIndex('# Empty')).toBe(1);
  });

  it('appends a new numbered step and persists linkedRegions on the active notepad tab', () => {
    const doc: NotepadDocument = {
      id: 'note_primary',
      title: 'heyclicky notepad',
      activeTabId: 'tab_1',
      position: { x: 40, y: 80 },
      size: { w: 420, h: 360 },
      tabs: [
        {
          id: 'tab_1',
          title: 'Screen Guide',
          markdownContent:
            '# HeyClicky Screen Notepad\n## Live workspace guide\n\n1. Open the search bar.\n',
          linkedRegions: [{ itemIndex: 1, rect: { x: 100, y: 50, w: 200, h: 36 } }],
        },
      ],
    };

    const updated = appendLinkedStepToNotepad(doc, 'Run Build Button', {
      x: 680,
      y: 420,
      w: 110,
      h: 34,
    });

    const tab = updated.tabs[0];
    expect(tab.markdownContent).toContain('2. Interact with **Run Build Button**');
    expect(tab.linkedRegions).toEqual([
      { itemIndex: 1, rect: { x: 100, y: 50, w: 200, h: 36 } },
      { itemIndex: 2, rect: { x: 680, y: 420, w: 110, h: 34 } },
    ]);
  });
});

describe('Zero-Terminal Voice Agent Command Parser', () => {
  it('parses General AI, Gmail, Web, and Workspace voice commands cleanly', () => {
    const gmailSum = parseVoiceAgentCommand('Spawn a Gmail agent to summarize unread emails');
    expect(gmailSum?.connector).toBe('gmail');
    expect(gmailSum?.actionHint).toBe('summarize_inbox');

    const gmailSearch = parseVoiceAgentCommand('Check my Gmail for quarterly invoices');
    expect(gmailSearch?.connector).toBe('gmail');
    expect(gmailSearch?.actionHint).toBe('search_gmail');
    expect(gmailSearch?.params.query).toBe('quarterly invoices');

    const gmailSend = parseVoiceAgentCommand(
      'Spawn an agent to send an email to alex@example.com about Release Notes saying Ready to ship'
    );
    expect(gmailSend?.connector).toBe('gmail');
    expect(gmailSend?.actionHint).toBe('send_email');
    expect(gmailSend?.params.to).toBe('alex@example.com');
    expect(gmailSend?.params.subject).toBe('Release Notes');
    expect(gmailSend?.params.body).toBe('Ready to ship');

    const webAgent = parseVoiceAgentCommand('Spawn a web agent to research Tauri v2 tray icon API');
    expect(webAgent?.connector).toBe('web');
    expect(webAgent?.actionHint).toBe('web_search');
    expect(webAgent?.params.query).toContain('Tauri v2 tray icon API');

    const wsAgent = parseVoiceAgentCommand('Launch a workspace agent to list project files');
    expect(wsAgent?.connector).toBe('workspace');
    expect(wsAgent?.actionHint).toBe('workspace_summary');
  });

  it('ignores normal on-screen cursor or pointing instructions so they stay with the screen LLM', () => {
    expect(parseVoiceAgentCommand('Point at the Search button on screen')).toBeNull();
    expect(parseVoiceAgentCommand('Pin Clicky to the Submit button')).toBeNull();
    expect(parseVoiceAgentCommand('Explain what window is open right now')).toBeNull();
  });

  it('routes general-purpose agent prompts to connector="general" and extracts recurring schedules', () => {
    const generalCmd = parseVoiceAgentCommand(
      'Spawn an AI agent to create a TypeScript checklist for launching v2'
    );
    expect(generalCmd?.connector).toBe('general');
    expect(generalCmd?.actionHint).toBe('general_task');
    expect(generalCmd?.scheduleSuggestion).toBeUndefined();

    const dailyGmail = parseVoiceAgentCommand(
      'Schedule a daily 9am Gmail agent to summarize unread emails'
    );
    expect(dailyGmail?.connector).toBe('gmail');
    expect(dailyGmail?.scheduleSuggestion).toEqual({
      cadence: 'daily',
      intervalMinutes: 1440,
      timeOfDay: '09:00',
    });

    const every30m = parseVoiceAgentCommand(
      'Launch a general assistant every 30 minutes to check release status'
    );
    expect(every30m?.connector).toBe('general');
    expect(every30m?.scheduleSuggestion).toEqual({
      cadence: 'custom_minutes',
      intervalMinutes: 30,
    });
  });
});

import {
  buildNotepadReviewContent,
  extractEditableApprovalDraft,
  extractFieldsFromReviewNotepad,
  serializeEditedApprovalArgs,
} from '../approvalDrafts';
import {
  STORAGE_AGENT_HISTORY_KEY,
  advanceScheduleAfterRun,
  clearAgentHistory,
  computeNextRunTimestamp,
  createAgentSchedule,
  findDueSchedules,
  loadAgentHistory,
  saveAgentHistory,
} from '../agentStorage';

describe('Editable Approval Drafts (Toast & Floating Notepad)', () => {
  it('extracts editable fields and round-trips edits through Notepad review', () => {
    const rawArgs = JSON.stringify({
      action: 'send_email',
      to: 'old@example.com',
      subject: 'Draft Title',
      body: 'Original body text',
    });
    const extracted = extractEditableApprovalDraft('gmail_action', rawArgs);
    expect(extracted.editableKind).toBe('email');
    expect(extracted.draftFields.to).toBe('old@example.com');

    const review = buildNotepadReviewContent({
      approvalId: 'appr_1',
      toolName: 'gmail_action',
      reason: 'Send email',
      editableKind: extracted.editableKind,
      draftFields: extracted.draftFields,
    });

    const doc: NotepadDocument = {
      id: 'review_appr_1',
      title: review.title,
      activeTabId: 'tab_review',
      position: { x: 40, y: 80 },
      size: { w: 460, h: 400 },
      reviewDraft: {
        ...review.reviewDraft,
        recipientOrTarget: 'edited@example.com',
        subjectOrPath: 'Updated Subject',
      },
      tabs: [
        {
          id: 'tab_review',
          title: review.tabTitle,
          markdownContent: 'Edited email body inside Notepad',
        },
      ],
    };

    const editedFields = extractFieldsFromReviewNotepad(doc);
    const finalJson = serializeEditedApprovalArgs(
      'gmail_action',
      rawArgs,
      'email',
      editedFields
    );
    expect(JSON.parse(finalJson)).toEqual({
      action: 'send_email',
      to: 'edited@example.com',
      subject: 'Updated Subject',
      body: 'Edited email body inside Notepad',
    });
  });

  it('applies editedArgsJson overrides inside dispatchToolCall', async () => {
    const simDispatch = {
      openOrFocusApp: vi.fn(() => 'chrome' as const),
      clickElement: vi.fn((name, x, y) => `Clicked ${name} at (${x}, ${y})`),
      typeOrHotkey: vi.fn(() => 'Typed'),
      switchWindowOrDesktop: vi.fn(() => 'Switched'),
      showSearchResults: vi.fn(),
      addShortcut: vi.fn(),
      refreshWorkspaceFiles: vi.fn(async () => {}),
    };

    const res = await dispatchToolCall(
      'click_ui_element',
      JSON.stringify({ target_name: 'Old Button', x: 100, y: 100, button: 'left' }),
      {
        safetyMode: 'confirm_every',
        requestApproval: async () => ({
          approved: true,
          editedArgsJson: JSON.stringify({
            target_name: 'Edited Button',
            x: 420,
            y: 310,
            button: 'left',
          }),
        }),
        onDrawElements: vi.fn(),
        onManageNotepad: () => 'n1',
        onTargetFlash: vi.fn(),
        simDispatch,
      }
    );

    expect(res.ok).toBe(true);
    expect(simDispatch.clickElement).toHaveBeenCalledWith('Edited Button', 420, 310, 'left');
  });
});

describe('Local Agent History & Recurring Schedules Storage', () => {
  it('computes future schedule timestamps, due checks, and post-run advances', () => {
    const baseMs = new Date(2026, 4, 4, 8, 30, 0, 0).getTime(); // Mon May 4 2026 08:30
    expect(computeNextRunTimestamp('every_15m', 15, undefined, baseMs)).toBe(
      baseMs + 15 * 60_000
    );
    expect(computeNextRunTimestamp('hourly', 60, undefined, baseMs)).toBe(
      baseMs + 60 * 60_000
    );

    const dailyNext = new Date(
      computeNextRunTimestamp('daily', 1440, '09:00', baseMs)
    );
    expect(dailyNext.getHours()).toBe(9);
    expect(dailyNext.getMinutes()).toBe(0);
    expect(dailyNext.getDate()).toBe(4);

    const sched = createAgentSchedule({
      label: 'Morning Triage',
      goalPrompt: 'Summarize Gmail inbox',
      connector: 'gmail',
      cadence: 'every_15m',
      nowMs: baseMs,
    });
    expect(findDueSchedules([sched], baseMs + 5_000)).toHaveLength(0);
    expect(findDueSchedules([sched], baseMs + 16 * 60_000)).toHaveLength(1);

    const advanced = advanceScheduleAfterRun(sched, baseMs + 16 * 60_000);
    expect(advanced.runCount).toBe(1);
    expect(advanced.nextRunAt).toBe(baseMs + 31 * 60_000);
  });

  it('persists agent history in localStorage and sanitizes interrupted active runs on load', () => {
    const store = new Map<string, string>();
    vi.stubGlobal('localStorage', {
      getItem: (k: string) => store.get(k) ?? null,
      setItem: (k: string, v: string) => store.set(k, v),
      removeItem: (k: string) => store.delete(k),
    });

    saveAgentHistory([
      {
        id: 'ag_running',
        name: 'General AI Agent',
        goal: 'Draft checklist',
        connector: 'general',
        status: 'running',
        steps: ['Reasoning...'],
        createdAt: 1000,
      },
      {
        id: 'ag_done',
        name: 'Done Agent',
        goal: 'Search Web',
        connector: 'web',
        status: 'completed',
        steps: ['Found 2 results'],
        createdAt: 900,
      },
    ]);

    expect(store.has(STORAGE_AGENT_HISTORY_KEY)).toBe(true);
    const loaded = loadAgentHistory();
    expect(loaded).toHaveLength(2);
    expect(loaded[0].status).toBe('error');
    expect(loaded[0].output).toContain('Interrupted');
    expect(loaded[1].status).toBe('completed');
    expect(loaded[1].connector).toBe('web');

    clearAgentHistory();
    expect(loadAgentHistory()).toHaveLength(0);
    vi.unstubAllGlobals();
  });
});

describe('Screen Assistance & Interactive Teaching', () => {
  const sampleUia: UiaElementSummary[] = [
    {
      id: 'demo-search',
      name: 'Practice Search',
      controlType: 'Edit',
      rect: { x: 100, y: 240, w: 340, h: 48 },
    },
    {
      id: 'demo-drag-card',
      name: 'Sample Lesson Card',
      controlType: 'Button',
      rect: { x: 110, y: 450, w: 180, h: 90 },
    },
    {
      id: 'demo-drop-zone',
      name: 'Completed Drop Zone',
      controlType: 'Group',
      rect: { x: 340, y: 450, w: 180, h: 90 },
    },
    {
      id: 'demo-formula-card',
      name: 'Normalized Coordinate Formula',
      controlType: 'Text',
      rect: { x: 110, y: 610, w: 400, h: 90 },
    },
  ];

  it('instantiates built-in lessons and dynamically resolves UIA bounds including drag-and-drop', () => {
    const lesson = instantiateBuiltInLesson('lesson_screen_basics', 'guided');
    expect(lesson.active).toBe(true);
    expect(lesson.level).toBe('guided');
    expect(lesson.steps.length).toBeGreaterThanOrEqual(4);
    expect(lesson.steps.every((s) => s.completed === false)).toBe(true);

    const dragStep = lesson.steps.find((s) => s.expectedAction === 'drag_target');
    expect(dragStep).toBeDefined();

    const resolved = resolveDynamicStepAnnotations(dragStep!, sampleUia);
    const boxes = resolved.filter((el) => el.type === 'box');
    const arrow = resolved.find((el) => el.type === 'arrow');

    expect(boxes).toHaveLength(2);
    expect(boxes[0]).toMatchObject({ x: 110, y: 450, w: 180, h: 90 });
    expect(boxes[1]).toMatchObject({ x: 340, y: 450, w: 180, h: 90 });
    expect(arrow).toMatchObject({
      type: 'arrow',
      from_x: 200,
      from_y: 495,
      to_x: 430,
      to_y: 495,
    });
  });

  it('exports lessons to Notepad Markdown with KaTeX math and linked screen regions', () => {
    const mathLesson = instantiateBuiltInLesson('lesson_math_code');
    const { markdownContent, linkedRegions } = teachingLessonToMarkdown(mathLesson, sampleUia);

    expect(markdownContent).toContain('# Math, Code & Coordinate Normalization');
    expect(markdownContent).toContain('$$x_{norm} = \\frac{x_{px} - origin_x}{width_{px}} \\times 1000$$');
    expect(linkedRegions.length).toBe(mathLesson.steps.length);
    expect(linkedRegions[0]).toEqual({
      itemIndex: 1,
      rect: { x: 110, y: 610, w: 400, h: 90 },
    });
  });

  it('builds a clean fallback topic lesson anchored to available UIA elements', () => {
    const fallback = createFallbackLessonForTopic('Pivot Tables in Excel', 'beginner', sampleUia);
    expect(fallback.source).toBe('custom');
    expect(fallback.topic).toBe('Pivot Tables in Excel');
    expect(fallback.steps).toHaveLength(3);
    expect(fallback.steps[0].targetElementId).toBe('demo-search');
    expect(fallback.steps[1].targetElementId).toBe('demo-drag-card');
  });

  it('dispatches start_teaching_lesson even in tutor_only mode', async () => {
    const onStartTeachingLesson = vi.fn();
    const res = await dispatchToolCall(
      'start_teaching_lesson',
      JSON.stringify({
        title: 'Quick Keyboard Navigation',
        topic: 'Shortcuts',
        level: 'beginner',
        steps: [
          {
            title: 'Focus Search',
            instruction: 'Press Ctrl+K or click the search bar.',
            why_it_matters: 'Fast navigation keeps your hands on the keyboard.',
            shortcut_hint: 'Ctrl+K',
            target_element_id: 'demo-search',
            expected_action: 'click_target',
            annotations: [
              { type: 'box', x: 100, y: 240, w: 340, h: 48, label: 'Search' },
            ],
          },
        ],
      }),
      {
        safetyMode: 'tutor_only',
        requestApproval: async () => false,
        onDrawElements: vi.fn(),
        onManageNotepad: () => 'n1',
        onTargetFlash: vi.fn(),
        onStartTeachingLesson,
        simDispatch: {
          openOrFocusApp: vi.fn(() => 'flstudio' as const),
          clickElement: vi.fn(() => 'Clicked'),
          typeOrHotkey: vi.fn(() => 'Typed'),
          switchWindowOrDesktop: vi.fn(() => 'Switched'),
          showSearchResults: vi.fn(),
          addShortcut: vi.fn(),
          refreshWorkspaceFiles: vi.fn(async () => {}),
        },
      }
    );

    expect(res.ok).toBe(true);
    expect(res.summary).toContain('Quick Keyboard Navigation');
    expect(onStartTeachingLesson).toHaveBeenCalledTimes(1);
    expect(onStartTeachingLesson).toHaveBeenCalledWith(
      expect.objectContaining({
        title: 'Quick Keyboard Navigation',
        topic: 'Shortcuts',
        level: 'beginner',
        steps: [
          expect.objectContaining({
            title: 'Focus Search',
            targetElementId: 'demo-search',
            expectedAction: 'click_target',
          }),
        ],
      })
    );
  });
});

describe('HeyClicky Voice Dictation & Transcript Cleanup', () => {
  it('cleans punctuation spacing and capitalizes sentence starts cleanly', () => {
    expect(cleanDictationTranscript('  hello   world ,  this works !  ', '')).toBe(
      'Hello world, this works!'
    );
    expect(cleanDictationTranscript('add a follow up line', 'Previous word')).toBe(
      ' add a follow up line'
    );
    expect(cleanDictationTranscript('new sentence here', 'Done. ')).toBe('New sentence here');
    expect(cleanDictationTranscript('   ')).toBe('');
  });

  it('returns clipboard_fallback gracefully when no DOM element is focused', () => {
    expect(describeEditableTarget(null)).toBe('Active Workspace');
    const res = injectTextIntoEditableElement(null, 'send the updated design');
    expect(res).toEqual({
      ok: false,
      insertedText: 'Send the updated design',
      targetLabel: 'Active Workspace',
      method: 'clipboard_fallback',
    });
  });

  it('injects formatted text into a focused HTMLInputElement via native setter', () => {
    class MockHTMLInputElement {
      value = 'Draft:';
      selectionStart = 6;
      selectionEnd = 6;
      type = 'text';
      disabled = false;
      readOnly = false;
      isContentEditable = false;
      focused = false;
      events: string[] = [];
      getAttribute(name: string) {
        return name === 'aria-label' ? 'Compose Subject' : null;
      }
      focus() {
        this.focused = true;
      }
      setSelectionRange(start: number, end: number) {
        this.selectionStart = start;
        this.selectionEnd = end;
      }
      dispatchEvent(ev: { type: string }) {
        this.events.push(ev.type);
        return true;
      }
    }

    vi.stubGlobal('HTMLElement', MockHTMLInputElement);
    vi.stubGlobal('HTMLInputElement', MockHTMLInputElement);
    vi.stubGlobal('HTMLTextAreaElement', class MockTextarea {});
    vi.stubGlobal(
      'Event',
      class MockEvent {
        type: string;
        constructor(type: string) {
          this.type = type;
        }
      }
    );

    try {
      const input = new MockHTMLInputElement() as unknown as HTMLElement;
      const res = injectTextIntoEditableElement(input, 'review sprint goals !');
      expect(res.ok).toBe(true);
      expect(res.method).toBe('dom_input');
      expect(res.targetLabel).toBe('Compose Subject');
      expect((input as unknown as MockHTMLInputElement).value).toBe('Draft: review sprint goals!');
      expect((input as unknown as MockHTMLInputElement).focused).toBe(true);
      expect((input as unknown as MockHTMLInputElement).events).toEqual(['input', 'change']);
    } finally {
      vi.unstubAllGlobals();
    }
  });
});

describe('3D Visual Explainers & Tool Dispatch', () => {
  it('maps topics accurately to the four domain explainer presets', () => {
    expect(inferPresetForTopic('Blender 3-point lighting rig')).toBe('blender_lighting_rig');
    expect(inferPresetForTopic('Figma Auto-Layout padding constraints')).toBe('figma_autolayout');
    expect(inferPresetForTopic('Email follow-up agent workflow')).toBe('email_workflow_pipeline');
    expect(inferPresetForTopic('CSS Box Model and DevTools layout')).toBe('css_box_stack');
    expect(EXPLAINER_PRESET_LIST).toHaveLength(4);
    for (const item of EXPLAINER_PRESET_LIST) {
      expect(EXPLAINER_PRESETS[item.id].parts.length).toBeGreaterThanOrEqual(3);
    }
  });

  it('dispatches show_3d_explainer even in tutor_only safety mode', async () => {
    const onShow3DExplainer = vi.fn(() => 'Opened 3D explainer');
    const res = await dispatchToolCall(
      'show_3d_explainer',
      JSON.stringify({
        action: 'open',
        preset: 'blender_lighting_rig',
        title: 'Studio Lighting Breakdown',
        exploded: 0.75,
        highlight_part: 'key_light',
      }),
      {
        safetyMode: 'tutor_only',
        requestApproval: async () => false,
        onDrawElements: vi.fn(),
        onManageNotepad: () => 'n1',
        onTargetFlash: vi.fn(),
        onShow3DExplainer,
        simDispatch: {
          openOrFocusApp: vi.fn(() => null),
          clickElement: vi.fn(() => 'Clicked'),
          typeOrHotkey: vi.fn(() => 'Typed'),
          switchWindowOrDesktop: vi.fn(() => 'Switched'),
          showSearchResults: vi.fn(),
          addShortcut: vi.fn(),
          refreshWorkspaceFiles: vi.fn(async () => {}),
        },
      }
    );

    expect(res.ok).toBe(true);
    expect(onShow3DExplainer).toHaveBeenCalledWith({
      action: 'open',
      preset: 'blender_lighting_rig',
      title: 'Studio Lighting Breakdown',
      exploded: 0.75,
      highlight_part: 'key_light',
      workflow_tag: undefined,
    });
  });

  it('includes coding, creative, and email/productivity workflow lessons with zero Notion references', () => {
    const coding = instantiateBuiltInLesson('lesson_coding_devtools');
    const creative = instantiateBuiltInLesson('lesson_creative_blender_figma');
    const emailProd = instantiateBuiltInLesson('lesson_email_productivity');

    expect(coding.explainerPreset).toBe('css_box_stack');
    expect(creative.explainerPreset).toBe('blender_lighting_rig');
    expect(emailProd.explainerPreset).toBe('email_workflow_pipeline');

    const serialized = JSON.stringify(BUILT_IN_LESSONS);
    expect(serialized.toLowerCase()).not.toContain('notion');
  });
});



