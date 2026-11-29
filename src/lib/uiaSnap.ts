import type { NormalizedPoint, UiaElementSummary } from '../types';
import { rectCenterNorm } from './notepadSteps';

const MAX_TARGET_AREA = 20000; // 2% of the 1000x1000 space
const CONTAINERS = new Set(['Pane', 'Window', 'Document', 'Group']);

/** Snaps a model-chosen point to the real control it meant: smallest containing control, else nearest within maxDist. */
export function snapPointToUia(
  p: NormalizedPoint,
  els: UiaElementSummary[],
  maxDist = 40
): { point: NormalizedPoint; element?: UiaElementSummary } {
  const targets = els.filter((e) => !CONTAINERS.has(e.controlType) && e.rect.w > 0 && e.rect.h > 0);
  const inside = targets
    .filter((e) => p.x >= e.rect.x && p.x <= e.rect.x + e.rect.w && p.y >= e.rect.y && p.y <= e.rect.y + e.rect.h)
    .sort((a, b) => a.rect.w * a.rect.h - b.rect.w * b.rect.h)[0];
  // A big control (list, tree, editor) is a region, not a target: its center is the wrong spot.
  if (inside && inside.rect.w * inside.rect.h > MAX_TARGET_AREA) return { point: p };
  if (inside) return { point: rectCenterNorm(inside.rect), element: inside };
  let best: UiaElementSummary | undefined;
  let bestD = maxDist;
  for (const e of targets) {
    const c = rectCenterNorm(e.rect);
    const d = Math.hypot(c.x - p.x, c.y - p.y);
    if (d <= bestD) [best, bestD] = [e, d];
  }
  return best ? { point: rectCenterNorm(best.rect), element: best } : { point: p };
}

/** Applies snapping to the point-bearing tools; returns args unchanged when nothing snapped. */
export function snapToolArgs(
  toolName: string,
  args: Record<string, unknown>,
  els: UiaElementSummary[]
): Record<string, unknown> {
  if (els.length === 0) return args;
  const snapXY = (o: Record<string, unknown>) => {
    if (typeof o.x !== 'number' || typeof o.y !== 'number') return o;
    const { point, element } = snapPointToUia({ x: o.x, y: o.y }, els);
    if (!element) return o;
    return { ...o, ...point, label: o.label ?? element.name };
  };
  if (toolName === 'click_ui_element') {
    const { label: _l, ...rest } = snapXY(args) as Record<string, unknown>;
    return rest;
  }
  if (toolName === 'draw_on_screen' && Array.isArray(args.elements)) {
    return {
      ...args,
      elements: (args.elements as Array<Record<string, unknown>>).map((e) =>
        e.type === 'pointer' || e.type === 'circle' ? snapXY(e) : e
      ),
    };
  }
  return args;
}
