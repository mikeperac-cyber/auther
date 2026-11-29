import type { NormalizedPoint, UiaElementSummary } from '../types';

export type ContextualActionKind = 'copy' | 'open' | 'search' | 'toggle';

export interface ContextualUiaAction {
  kind: ContextualActionKind;
  label: string;
  element: UiaElementSummary;
}

const SUPPORTED_UIA_TYPES = new Set([
  'button',
  'edit',
  'hyperlink',
  'menuitem',
  'tabitem',
  'checkbox',
  'combobox',
  'document',
  'text',
  'listitem',
]);

export function classifyUiaElementAction(el: UiaElementSummary): ContextualUiaAction | null {
  const ctype = el.controlType.trim().toLowerCase();
  if (!SUPPORTED_UIA_TYPES.has(ctype)) return null;

  const nameLower = el.name.trim().toLowerCase();

  if (nameLower.includes('copy') || nameLower.includes('duplicate')) {
    return { kind: 'copy', label: 'Copy', element: el };
  }
  if (nameLower.includes('search') || nameLower.includes('find')) {
    return { kind: 'search', label: 'Search', element: el };
  }
  if (ctype === 'edit' || ctype === 'document' || ctype === 'text') {
    return { kind: 'copy', label: 'Copy', element: el };
  }
  if (ctype === 'checkbox' || ctype === 'combobox') {
    return { kind: 'toggle', label: 'Select', element: el };
  }
  // Button, Hyperlink, MenuItem, TabItem, ListItem
  return { kind: 'open', label: 'Open', element: el };
}

/**
 * Finds the tightest supported UIA control containing `cursorNorm` and
 * returns its contextual cursor action ('copy', 'open', 'search', or 'toggle').
 */
export function resolveContextualUiaAction(
  cursorNorm: NormalizedPoint | null | undefined,
  uiaElements: UiaElementSummary[]
): ContextualUiaAction | null {
  if (!cursorNorm || uiaElements.length === 0) return null;

  let bestMatch: UiaElementSummary | null = null;
  let bestArea = Number.POSITIVE_INFINITY;

  for (const el of uiaElements) {
    const { x, y, w, h } = el.rect;
    if (
      cursorNorm.x >= x &&
      cursorNorm.x <= x + w &&
      cursorNorm.y >= y &&
      cursorNorm.y <= y + h
    ) {
      const area = w * h;
      if (area < bestArea) {
        bestArea = area;
        bestMatch = el;
      }
    }
  }

  if (!bestMatch) return null;
  return classifyUiaElementAction(bestMatch);
}
