import type { NormalizedPoint, NormalizedRect, NotepadDocument } from '../types';

export function rectCenterNorm(rect: NormalizedRect): NormalizedPoint {
  return {
    x: Math.max(0, Math.min(1000, rect.x + rect.w / 2)),
    y: Math.max(0, Math.min(1000, rect.y + rect.h / 2)),
  };
}

export function findNextStepIndex(markdown: string): number {
  let maxIndex = 0;
  for (const line of markdown.split('\n')) {
    const match = /^\s*(\d+)\.\s+/.exec(line);
    if (match) {
      const n = Number(match[1]);
      if (Number.isFinite(n) && n > maxIndex) {
        maxIndex = n;
      }
    }
  }
  return maxIndex + 1;
}

export function appendLinkedStepToNotepad(
  notepad: NotepadDocument,
  elementLabel: string,
  rect: NormalizedRect
): NotepadDocument {
  const activeTab =
    notepad.tabs.find((t) => t.id === notepad.activeTabId) ?? notepad.tabs[0];
  if (!activeTab) return notepad;

  const cleanLabel = elementLabel.trim() || 'Screen Control';
  const nextIndex = findNextStepIndex(activeTab.markdownContent);
  const existingBody = activeTab.markdownContent.trimEnd();
  const nextLine = `${nextIndex}. Interact with **${cleanLabel}**`;
  const nextMarkdown = existingBody ? `${existingBody}\n${nextLine}\n` : `${nextLine}\n`;

  const prevRegions = (activeTab.linkedRegions ?? []).filter(
    (r) => r.itemIndex !== nextIndex
  );

  return {
    ...notepad,
    tabs: notepad.tabs.map((t) =>
      t.id === activeTab.id
        ? {
            ...t,
            markdownContent: nextMarkdown,
            linkedRegions: [...prevRegions, { itemIndex: nextIndex, rect }],
          }
        : t
    ),
  };
}
