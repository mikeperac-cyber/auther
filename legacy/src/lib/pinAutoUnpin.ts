import type { NormalizedPoint, PinnedCursorTarget } from '../types';

export interface CompletedCursorTargetAction {
  action: 'click' | 'type';
  point?: NormalizedPoint;
  targetName?: string;
  text?: string;
  keys?: string[];
}

const RECT_HIT_PADDING = 10;
const POINT_HIT_RADIUS = 55;

export function pointMatchesPin(pt: NormalizedPoint, pin: PinnedCursorTarget): boolean {
  if (pin.rect) {
    return (
      pt.x >= pin.rect.x - RECT_HIT_PADDING &&
      pt.x <= pin.rect.x + pin.rect.w + RECT_HIT_PADDING &&
      pt.y >= pin.rect.y - RECT_HIT_PADDING &&
      pt.y <= pin.rect.y + pin.rect.h + RECT_HIT_PADDING
    );
  }
  return Math.hypot(pt.x - pin.point.x, pt.y - pin.point.y) <= POINT_HIT_RADIUS;
}

function distanceToPin(pt: NormalizedPoint, pin: PinnedCursorTarget): number {
  const cx = pin.rect ? pin.rect.x + pin.rect.w / 2 : pin.point.x;
  const cy = pin.rect ? pin.rect.y + pin.rect.h / 2 : pin.point.y;
  return Math.hypot(pt.x - cx, pt.y - cy);
}

function pinArea(pin: PinnedCursorTarget): number {
  return pin.rect ? pin.rect.w * pin.rect.h : POINT_HIT_RADIUS * POINT_HIT_RADIUS;
}

function labelMatchScore(targetName: string | undefined, pin: PinnedCursorTarget): number {
  if (!targetName) return 0;
  const target = targetName.trim().toLowerCase();
  const pinLabel = pin.label.trim().toLowerCase();
  if (target.length < 2 || pinLabel.length < 2) return 0;
  if (pinLabel === target) return 3;
  if (pinLabel.includes(target) || target.includes(pinLabel)) return 2;

  const targetWords = target.split(/\s+/).filter((w) => w.length >= 3);
  if (targetWords.length > 0 && targetWords.every((w) => pinLabel.includes(w))) {
    return 1;
  }
  return 0;
}

function isInputLikePin(pin: PinnedCursorTarget): boolean {
  if (pin.color === 'blue' || pin.color === 'amber') return true;
  if (/search|input|edit|field|box|prompt|text|bar|query/i.test(pin.label)) return true;
  if (/search|input/i.test(pin.category ?? '')) return true;
  return false;
}

function isTargetTypingAction(action: CompletedCursorTargetAction): boolean {
  if (action.point || action.targetName) return true;
  if (action.text && action.text.length > 0) return true;
  if (action.keys?.some((k) => /^(enter|return)$/i.test(k.trim()))) return true;
  return false;
}

/**
 * Resolves which pinned target (if any) was just acted upon by a successfully
 * completed `click` or `type` agent action so the AICursor controller can
 * automatically unpin it and reduce screen clutter.
 */
export function findPinToAutoUnpin(params: {
  pinnedTargets: PinnedCursorTarget[];
  activePinId: string | null;
  cursorPos: NormalizedPoint;
  action: CompletedCursorTargetAction;
}): PinnedCursorTarget | null {
  const { pinnedTargets, activePinId, cursorPos, action } = params;
  if (pinnedTargets.length === 0) return null;

  const activePin = activePinId
    ? pinnedTargets.find((p) => p.id === activePinId) ?? null
    : null;

  if (action.action === 'type') {
    if (!isTargetTypingAction(action)) return null;

    if (!action.point && !action.targetName) {
      if (activePin && (isInputLikePin(activePin) || pointMatchesPin(cursorPos, activePin))) {
        return activePin;
      }

      const matchingInputAtCursor = pinnedTargets
        .filter((pin) => pointMatchesPin(cursorPos, pin) && isInputLikePin(pin))
        .sort((a, b) => distanceToPin(cursorPos, a) - distanceToPin(cursorPos, b));

      return matchingInputAtCursor[0] ?? null;
    }
  }

  if (action.action === 'click' && !action.point && !action.targetName) {
    if (activePin && pointMatchesPin(cursorPos, activePin)) {
      return activePin;
    }
    return null;
  }

  let bestPin: PinnedCursorTarget | null = null;
  let bestScore = -1;
  let bestArea = Number.POSITIVE_INFINITY;
  let bestDist = Number.POSITIVE_INFINITY;

  for (const pin of pinnedTargets) {
    const ptMatch = action.point ? pointMatchesPin(action.point, pin) : false;
    const nameScore = labelMatchScore(action.targetName, pin);

    if (!ptMatch && nameScore === 0) continue;

    // If both point and targetName are supplied, reject contradictory name-only fallback
    // when another element's point was explicitly clicked outside this pin's bounds.
    if (action.point && !ptMatch && nameScore < 2) continue;

    let score = 0;
    if (ptMatch && nameScore > 0) score += 1000;
    else if (ptMatch) score += 500;
    score += nameScore * 100;
    if (pin.id === activePinId) score += 25;

    const area = pinArea(pin);
    const dist = action.point ? distanceToPin(action.point, pin) : 0;

    const isBetter =
      score > bestScore ||
      (score === bestScore && (dist < bestDist || (dist === bestDist && area < bestArea)));

    if (isBetter) {
      bestPin = pin;
      bestScore = score;
      bestArea = area;
      bestDist = dist;
    }
  }

  return bestPin;
}
