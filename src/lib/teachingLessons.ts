import type {
  DrawElement,
  LinkedRegion,
  NormalizedRect,
  TeachingLesson,
  TeachingLevel,
  TeachingStep,
  UiaElementSummary,
} from '../types';
import { inferPresetForTopic } from './explainerPresets';

export const BUILT_IN_LESSONS: Array<Omit<TeachingLesson, 'currentStepIndex' | 'active'>> = [
  {
    id: 'lesson_screen_basics',
    title: 'Screen Assistance & Drag-Drop Basics',
    subtitle: 'Practice pointing, UIA hovering, dragging with a visual tether, and pinning targets.',
    topic: 'Screen Navigation & Drag-Drop',
    source: 'built_in',
    level: 'beginner',
    steps: [
      {
        id: 'step_search_focus',
        title: '1. Jump to Search & Inspect Controls',
        instruction:
          'Right-click the screen and pick "Jump to Search", or type a topic directly into the Practice Search bar.',
        whyItMatters:
          'Clicky inspects interactive UI controls in normalized 0-1000 coordinates so it can guide you to any input or button without hardcoding pixel offsets.',
        shortcutHint: 'Right-click -> Jump to Search',
        targetElementId: 'demo-search',
        expectedAction: 'click_target',
        annotations: [
          { type: 'box', x: 110, y: 260, w: 360, h: 68, label: 'Target: Search Bar', color: '#3B82F6' },
          { type: 'pointer', x: 290, y: 294, label: 'Try typing or right-clicking' },
        ],
      },
      {
        id: 'step_run_action',
        title: '2. Trigger & Highlight a UI Button',
        instruction:
          'Click "Run Practice Step" on the stage (or hover Clicky over it to reveal the quick Click action icon).',
        whyItMatters:
          'When Clicky hovers over a detected UI element, it displays a contextual action badge right next to the cursor so you can act in one click.',
        shortcutHint: 'Alt+Space to speak a command',
        targetElementId: 'demo-run-btn',
        expectedAction: 'click_target',
        annotations: [
          { type: 'circle', x: 410, y: 400, radius: 52, label: 'Click Button', color: '#10B981' },
          { type: 'arrow', from_x: 240, from_y: 350, to_x: 375, to_y: 392, label: 'Next action', color: '#10B981' },
          { type: 'pointer', x: 410, y: 400, label: 'Click Run Practice Step' },
        ],
      },
      {
        id: 'step_drag_tether',
        title: '3. Grab & Drag to the Target Zone',
        instruction:
          'Drag the "Sample Lesson Card" into the "Completed Drop Zone" (or click "Try with Clicky" to watch the ghost-drag tether).',
        whyItMatters:
          'Clicky tracks the source element with a dashed visual tether line until release so multi-step drag operations stay clear and verifiable.',
        shortcutHint: 'Drag card -> Drop Zone',
        targetElementId: 'demo-drag-card',
        expectedAction: 'drag_target',
        annotations: [
          { type: 'box', x: 110, y: 470, w: 190, h: 110, label: 'Grab Here', color: '#FF3B30' },
          { type: 'box', x: 330, y: 470, w: 190, h: 110, label: 'Drop Here', color: '#10B981' },
          { type: 'arrow', from_x: 210, from_y: 525, to_x: 415, to_y: 525, label: 'Drag across', color: '#FF3B30' },
          { type: 'pointer', x: 205, y: 525, label: 'Grab & Drop Card' },
        ],
      },
      {
        id: 'step_notepad_link',
        title: '4. Save & Link Steps in the Floating Notepad',
        instruction:
          'Click "Open in Notepad" below (or Alt+N), then hover any numbered step to highlight its linked screen region.',
        whyItMatters:
          'Numbered steps in the graph-paper Notepad stay bidirectionally linked to screen regions, turning any walkthrough into a reusable guide.',
        shortcutHint: 'Alt+N · Link UI',
        targetElementId: 'demo-formula-card',
        expectedAction: 'open_notepad',
        annotations: [
          { type: 'box', x: 110, y: 630, w: 410, h: 110, label: 'Reference Card', color: '#3B82F6' },
          { type: 'pointer', x: 315, y: 685, label: 'Save guide to Notepad' },
        ],
      },
    ],
  },
  {
    id: 'lesson_ui_coaching',
    title: 'Live Screen Inspection & Tutor Coaching',
    subtitle: 'Use Tutor Only mode to get safe visual explanations on any shared window or screenshot.',
    topic: 'Live Screen Coaching',
    source: 'built_in',
    level: 'guided',
    steps: [
      {
        id: 'step_share_frame',
        title: '1. Share a Window or Paste a Screenshot',
        instruction:
          'Click "Share Screen", drag an image onto the stage, or press Ctrl+V to paste any UI screenshot you want explained.',
        whyItMatters:
          'HeyClicky scales every video frame or screenshot into exact 0-1000 coordinates so arrows and boxes never drift across monitor resolutions.',
        shortcutHint: 'Ctrl+V to paste image',
        expectedAction: 'manual',
        annotations: [
          { type: 'pointer', x: 500, y: 180, label: 'Share or drop screen image' },
        ],
      },
      {
        id: 'step_tutor_mode',
        title: '2. Switch to Tutor: Show Only for Safe Learning',
        instruction:
          'Select "Tutor: Show Only" in this deck so Clicky draws arrows, circles, and guides without clicking or typing for you.',
        whyItMatters:
          'Tutor Only blocks all OS-mutating clicks and file writes at the dispatcher layer while keeping visual pointers, voice guidance, and notepads active.',
        shortcutHint: 'Safety: Tutor Only',
        expectedAction: 'manual',
        annotations: [
          { type: 'circle', x: 240, y: 760, radius: 46, label: 'Tutor Mode Active', color: '#10B981' },
        ],
      },
      {
        id: 'step_walk_next',
        title: '3. Ask "Walk Next Step" Anytime',
        instruction:
          'Click "Walk Next Step" in the top Clicky island or say "Explain what I should click next" using Alt+Space.',
        whyItMatters:
          'Single-step visual prompting prevents information overload—you focus on one highlighted target at a time.',
        shortcutHint: 'Alt+Space',
        expectedAction: 'manual',
        annotations: [
          { type: 'arrow', from_x: 500, from_y: 120, to_x: 500, to_y: 44, label: 'Clicky Island', color: '#3B82F6' },
          { type: 'pointer', x: 500, y: 36, label: 'Open Clicky Island' },
        ],
      },
    ],
  },
  {
    id: 'lesson_math_code',
    title: 'Math, Code & Coordinate Normalization',
    subtitle: 'See how HeyClicky teaches technical formulas with KaTeX math and type-ready code blocks.',
    topic: 'Math & Code Walkthrough',
    source: 'built_in',
    level: 'guided',
    steps: [
      {
        id: 'step_norm_formula',
        title: '1. Normalized 0-1000 Screen Coordinates',
        instruction:
          'Review how physical monitor coordinates map to HeyClicky normalized space using the formula on the stage.',
        whyItMatters:
          'Normalized coordinates make tutorials portable across 1080p laptops, 4K monitors, and letterboxed browser screenshots.',
        formula: 'x_{norm} = \\frac{x_{px} - origin_x}{width_{px}} \\times 1000',
        targetElementId: 'demo-formula-card',
        expectedAction: 'click_target',
        annotations: [
          { type: 'box', x: 110, y: 630, w: 410, h: 110, label: 'Coordinate Formula', color: '#F59E0B' },
          { type: 'pointer', x: 315, y: 685, label: 'Inspect Formula' },
        ],
      },
      {
        id: 'step_pin_anchor',
        title: '2. Pin Clicky to a Reference Target',
        instruction:
          'Press Alt+P (or click Pin Element) and anchor Clicky onto the search bar to keep a persistent colored marker.',
        whyItMatters:
          'Pinning lets you bookmark multiple controls (e.g., emerald for Primary, blue for Search) while reading notes or code.',
        shortcutHint: 'Alt+P to Pin',
        targetElementId: 'demo-search',
        expectedAction: 'pin_target',
        annotations: [
          { type: 'circle', x: 290, y: 294, radius: 44, label: 'Pin Anchor Here', color: '#10B981' },
        ],
      },
      {
        id: 'step_notepad_code',
        title: '3. Export Lesson Notes & Code Snippets',
        instruction:
          'Click "Open in Notepad" to render the formulas with KaTeX and export them as clean Markdown.',
        whyItMatters:
          'Every formula and code snippet in Notepad supports one-click Copy, Type to Screen, and local Markdown export.',
        shortcutHint: 'Open in Notepad -> Export',
        expectedAction: 'open_notepad',
        annotations: [
          { type: 'pointer', x: 315, y: 685, label: 'Exportable Lesson' },
        ],
      },
    ],
  },
  {
    id: 'lesson_coding_devtools',
    title: 'Coding Editors & Browser DevTools',
    subtitle: 'Inspect CSS box layers in 3D, annotate DOM elements, and dictate snippets into inputs.',
    topic: 'Coding & DevTools Workflow',
    source: 'built_in',
    level: 'guided',
    explainerPreset: 'css_box_stack',
    steps: [
      {
        id: 'step_code_inspect',
        title: '1. Inspect Layout Layers in 3D',
        instruction:
          'Open the 3D Explainer to inspect Margin, Border, Padding, and Content planes while pointing Clicky at the target input.',
        whyItMatters:
          'Seeing stacked CSS planes alongside live DOM coordinates clarifies why spacing or overflow shifts occur.',
        shortcutHint: 'Alt+3 -> Toggle 3D Box Stack',
        formula: 'width_{total} = content + 2 \\cdot (padding + border + margin)',
        targetElementId: 'demo-search',
        expectedAction: 'click_target',
        annotations: [
          { type: 'box', x: 110, y: 260, w: 360, h: 68, label: 'Inspect Input Box', color: '#38BDF8' },
          { type: 'pointer', x: 290, y: 294, label: 'Check computed spacing' },
        ],
      },
      {
        id: 'step_code_dictate',
        title: '2. One-Key Voice Dictation into Code/Search',
        instruction:
          'Focus the Practice Search or Notepad code area and press Alt+D to dictate a selector or prompt directly into the input.',
        whyItMatters:
          'Dictation injects clean text straight into whichever editor field or browser input is currently focused.',
        shortcutHint: 'Alt+D -> Dictate into Input',
        targetElementId: 'demo-search',
        expectedAction: 'click_target',
        annotations: [
          { type: 'circle', x: 290, y: 294, radius: 40, label: 'Focus & Press Alt+D', color: '#10B981' },
        ],
      },
      {
        id: 'step_code_notepad',
        title: '3. Export Snippets to AetherWorkspace',
        instruction:
          'Save the step-by-step fix in the Floating Notepad and run Type to Screen or Export Markdown when ready.',
        whyItMatters:
          'Keeping reproducible fixes linked to the exact UI control accelerates debugging across sessions.',
        shortcutHint: 'Alt+N -> Floating Notepad',
        expectedAction: 'open_notepad',
        annotations: [
          { type: 'pointer', x: 315, y: 685, label: 'Open in Notepad' },
        ],
      },
    ],
  },
  {
    id: 'lesson_creative_blender_figma',
    title: 'Design & Creative Tools (Figma & Blender)',
    subtitle: 'Master 3-point Blender lighting rigs and Figma Auto-Layout constraints with 3D models.',
    topic: 'Blender Lighting & Figma Auto-Layout',
    source: 'built_in',
    level: 'guided',
    explainerPreset: 'blender_lighting_rig',
    steps: [
      {
        id: 'step_creative_keylight',
        title: '1. Inspect Key, Fill & Rim Light Angles',
        instruction:
          'Click parts in the 3D Explainer to inspect how the 45° Key Light, cool Fill Light, and Rim Light separate subject depth.',
        whyItMatters:
          'Understanding azimuth and elevation in 3D makes Blender scene setup and Figma shading consistent.',
        shortcutHint: 'Explode 3D Rig · Click Lights',
        formula: 'I_{rim} \\propto (1 - \\vec{N} \\cdot \\vec{V})^{p}',
        expectedAction: 'manual',
        annotations: [
          { type: 'circle', x: 760, y: 540, radius: 54, label: 'Orbit 3D Lighting Rig', color: '#F59E0B' },
        ],
      },
      {
        id: 'step_creative_figma_drag',
        title: '2. Switch 3D Preset to Figma Auto-Layout',
        instruction:
          'Switch the 3D preset to Figma Auto-Layout to see padding rails, gap spacers, and Hugging vs. Fill frames, then practice dragging a layer card.',
        whyItMatters:
          'Visualizing frame constraints as nested physical rails prevents broken responsive cards.',
        shortcutHint: 'Drag Layer Card -> Drop Zone',
        targetElementId: 'demo-drag-card',
        expectedAction: 'drag_target',
        annotations: [
          { type: 'box', x: 110, y: 470, w: 190, h: 110, label: 'Drag Frame Card', color: '#A855F7' },
          { type: 'arrow', from_x: 210, from_y: 525, to_x: 415, to_y: 525, label: 'Auto-Layout Insert', color: '#A855F7' },
        ],
      },
      {
        id: 'step_creative_pin',
        title: '3. Pin Creative Controls & Study Notes',
        instruction:
          'Pin the studio reference card with Alt+P and save lighting/spacing cheat sheets to the warm paper Notepad.',
        whyItMatters:
          'Pinned anchors stay locked while you tweak shaders or design tokens.',
        shortcutHint: 'Alt+P -> Pin Canvas Target',
        expectedAction: 'open_notepad',
        annotations: [
          { type: 'pointer', x: 315, y: 685, label: 'Pin Studio Notes' },
        ],
      },
    ],
  },
  {
    id: 'lesson_email_productivity',
    title: 'Email, Web Research & Daily Productivity',
    subtitle: 'Hold Alt+Space to capture screen context, spawn agents, and review drafts in Notepad.',
    topic: 'Email, Research & Productivity',
    source: 'built_in',
    level: 'beginner',
    explainerPreset: 'email_workflow_pipeline',
    steps: [
      {
        id: 'step_prod_hold_talk',
        title: '1. Hold-to-Talk with Instant Screen Grab',
        instruction:
          'Hold Alt+Space to snap the current window and speak your request; release when finished to dispatch immediately.',
        whyItMatters:
          'Instant keydown capture ensures Clicky sees the exact email thread or article you are looking at right when you speak.',
        shortcutHint: 'Hold Alt+Space -> Release',
        expectedAction: 'manual',
        annotations: [
          { type: 'pointer', x: 500, y: 44, label: 'Hold Alt+Space to Talk & Capture' },
        ],
      },
      {
        id: 'step_prod_dictate',
        title: '2. Dictate Replies Directly into Compose Inputs',
        instruction:
          'Click inside any text box and press Alt+D to dictate clean punctuation directly without leaving your app.',
        whyItMatters:
          'Fast voice dictation eliminates context-switching between chat windows and your work.',
        shortcutHint: 'Alt+D -> Dictate into Focused Box',
        targetElementId: 'demo-search',
        expectedAction: 'click_target',
        annotations: [
          { type: 'box', x: 110, y: 260, w: 360, h: 68, label: 'Focused Input Target', color: '#10B981' },
        ],
      },
      {
        id: 'step_prod_review_notepad',
        title: '3. Editable Preview Before Sending',
        instruction:
          'Review AI-drafted emails or research digests inside the Floating Notepad or Approval Toast before sending.',
        whyItMatters:
          'You stay in full control of recipients, tone, and facts while keeping all agent runs saved locally.',
        shortcutHint: 'Review Draft in Notepad',
        expectedAction: 'open_notepad',
        annotations: [
          { type: 'pointer', x: 315, y: 685, label: 'Open Editable Draft' },
        ],
      },
    ],
  },
];

export function instantiateBuiltInLesson(
  lessonId: string,
  levelOverride?: TeachingLevel
): TeachingLesson {
  const found =
    BUILT_IN_LESSONS.find((l) => l.id === lessonId) ?? BUILT_IN_LESSONS[0];
  return {
    ...found,
    level: levelOverride ?? found.level,
    currentStepIndex: 0,
    active: true,
    steps: found.steps.map((s) => ({ ...s, completed: false })),
  };
}

export function createFallbackLessonForTopic(
  topic: string,
  level: TeachingLevel,
  uiaElements: UiaElementSummary[]
): TeachingLesson {
  const cleanTopic = topic.trim() || 'Screen Walkthrough';
  const firstEl = uiaElements[0];
  const secondEl = uiaElements[1];

  const boxFor = (el: UiaElementSummary | undefined, fallback: NormalizedRect): NormalizedRect =>
    el ? el.rect : fallback;

  const firstRect = boxFor(firstEl, { x: 180, y: 260, w: 320, h: 64 });
  const secondRect = boxFor(secondEl, { x: 220, y: 420, w: 260, h: 64 });

  const centerOf = (r: NormalizedRect) => ({
    x: Math.round(r.x + r.w / 2),
    y: Math.round(r.y + r.h / 2),
  });

  const c1 = centerOf(firstRect);
  const c2 = centerOf(secondRect);

  return {
    id: `lesson_custom_${Date.now()}`,
    title: cleanTopic.length > 48 ? `${cleanTopic.slice(0, 45)}...` : cleanTopic,
    subtitle: `Interactive ${level} walkthrough tailored to your active workspace.`,
    topic: cleanTopic,
    source: 'custom',
    level,
    explainerPreset: inferPresetForTopic(cleanTopic),
    currentStepIndex: 0,
    active: true,
    steps: [
      {
        id: 'custom_step_1',
        title: `1. Orient & Locate Primary Target`,
        instruction: firstEl
          ? `Start by focusing "${firstEl.name}" (${firstEl.controlType}) highlighted on screen for "${cleanTopic}".`
          : `Share a window or screenshot, then point Clicky at the starting control for "${cleanTopic}".`,
        whyItMatters:
          'Starting from a clearly highlighted entry point prevents misclicks and establishes context before taking action.',
        shortcutHint: 'Alt+Space for voice help',
        targetElementId: firstEl?.id,
        expectedAction: firstEl ? 'click_target' : 'manual',
        annotations: [
          {
            type: 'box',
            ...firstRect,
            label: firstEl?.name || 'Starting Control',
            color: '#3B82F6',
          },
          { type: 'pointer', x: c1.x, y: c1.y, label: firstEl?.name || 'Start here' },
        ],
        completed: false,
      },
      {
        id: 'custom_step_2',
        title: `2. Execute & Verify Next Action`,
        instruction: secondEl
          ? `Move from "${firstEl?.name || 'Step 1'}" to "${secondEl.name}" and verify the UI state updates as expected.`
          : `Perform the primary action for "${cleanTopic}" while keeping Tutor Mode on if you only want visual guidance.`,
        whyItMatters:
          'Checking the state transition after each step catches errors early and builds lasting mental models.',
        shortcutHint: 'Hover Notepad steps to highlight',
        targetElementId: secondEl?.id,
        expectedAction: secondEl ? 'click_target' : 'manual',
        annotations: [
          {
            type: 'arrow',
            from_x: c1.x,
            from_y: c1.y,
            to_x: c2.x,
            to_y: c2.y,
            label: 'Follow path',
            color: '#10B981',
          },
          {
            type: 'circle',
            x: c2.x,
            y: c2.y,
            radius: 42,
            label: secondEl?.name || 'Next target',
            color: '#10B981',
          },
          { type: 'pointer', x: c2.x, y: c2.y, label: 'Verify result' },
        ],
        completed: false,
      },
      {
        id: 'custom_step_3',
        title: `3. Capture Takeaways in Notepad`,
        instruction:
          'Open this walkthrough in the Floating Notepad to save linked screen regions, shortcuts, or study notes.',
        whyItMatters:
          'Turning a guided session into linked Markdown notes lets you replay or export the workflow anytime.',
        shortcutHint: 'Alt+N',
        expectedAction: 'open_notepad',
        annotations: [
          { type: 'pointer', x: c2.x, y: c2.y, label: 'Save to Notepad' },
        ],
        completed: false,
      },
    ],
  };
}

export function resolveDynamicStepAnnotations(
  step: TeachingStep,
  uiaElements: UiaElementSummary[]
): DrawElement[] {
  if (!step.targetElementId) return step.annotations;
  const target = uiaElements.find((el) => el.id === step.targetElementId);
  if (!target) return step.annotations;

  const cx = Math.round(target.rect.x + target.rect.w / 2);
  const cy = Math.round(target.rect.y + target.rect.h / 2);

  // If this is a drag step and drop zone exists, dynamically align both grab & drop rects
  const dropZone =
    step.expectedAction === 'drag_target'
      ? uiaElements.find((el) => el.id === 'demo-drop-zone')
      : undefined;

  if (dropZone) {
    const dropCx = Math.round(dropZone.rect.x + dropZone.rect.w / 2);
    const dropCy = Math.round(dropZone.rect.y + dropZone.rect.h / 2);
    return [
      {
        type: 'box',
        x: target.rect.x,
        y: target.rect.y,
        w: target.rect.w,
        h: target.rect.h,
        label: `Grab: ${target.name}`,
        color: '#FF3B30',
      },
      {
        type: 'box',
        x: dropZone.rect.x,
        y: dropZone.rect.y,
        w: dropZone.rect.w,
        h: dropZone.rect.h,
        label: `Drop: ${dropZone.name}`,
        color: '#10B981',
      },
      {
        type: 'arrow',
        from_x: cx,
        from_y: cy,
        to_x: dropCx,
        to_y: dropCy,
        label: 'Drag & Drop',
        color: '#FF3B30',
      },
      {
        type: 'pointer',
        x: cx,
        y: cy,
        label: step.title,
      },
    ];
  }

  return [
    {
      type: 'box',
      x: target.rect.x,
      y: target.rect.y,
      w: target.rect.w,
      h: target.rect.h,
      label: target.name,
      color: '#3B82F6',
    },
    {
      type: 'circle',
      x: cx,
      y: cy,
      radius: Math.max(24, Math.min(54, Math.round(Math.max(target.rect.w, target.rect.h) * 0.45))),
      color: '#10B981',
    },
    {
      type: 'pointer',
      x: cx,
      y: cy,
      label: target.name,
    },
  ];
}

export function teachingLessonToMarkdown(
  lesson: TeachingLesson,
  uiaElements: UiaElementSummary[] = []
): { markdownContent: string; linkedRegions: LinkedRegion[] } {
  const lines: string[] = [
    `# ${lesson.title}`,
    `## ${lesson.subtitle} · Level: ${lesson.level}`,
    '',
  ];
  const linkedRegions: LinkedRegion[] = [];

  lesson.steps.forEach((step, idx) => {
    const itemNum = idx + 1;
    const cleanTitle = step.title.replace(/^\d+\.\s*/, '');
    lines.push(`${itemNum}. **${cleanTitle}** — ${step.instruction}`);
    if (step.whyItMatters) {
      lines.push(`   - Why: ${step.whyItMatters}`);
    }
    if (step.shortcutHint) {
      lines.push(`   - Shortcut: \`${step.shortcutHint}\``);
    }
    if (step.formula) {
      lines.push(`   $$${step.formula}$$`);
    }
    lines.push('');

    const resolved = resolveDynamicStepAnnotations(step, uiaElements);
    const boxEl = resolved.find(
      (a): a is Extract<DrawElement, { type: 'box' }> => a.type === 'box'
    );
    if (boxEl) {
      linkedRegions.push({
        itemIndex: itemNum,
        rect: { x: boxEl.x, y: boxEl.y, w: boxEl.w, h: boxEl.h },
      });
    } else {
      const ptEl = resolved.find(
        (a): a is Extract<DrawElement, { type: 'pointer' }> => a.type === 'pointer'
      );
      if (ptEl) {
        linkedRegions.push({
          itemIndex: itemNum,
          rect: {
            x: Math.max(0, ptEl.x - 45),
            y: Math.max(0, ptEl.y - 25),
            w: 90,
            h: 50,
          },
        });
      }
    }
  });

  return {
    markdownContent: lines.join('\n'),
    linkedRegions,
  };
}
