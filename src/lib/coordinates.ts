import type { NormalizedPoint, NormalizedRect } from '../types';

export interface ViewportBounds {
  originX: number;
  originY: number;
  widthPx: number;
  heightPx: number;
}

export function clampNorm(value: number): number {
  if (!Number.isFinite(value)) return 0;
  return Math.max(0, Math.min(1000, value));
}

export function clampPoint(point: NormalizedPoint): NormalizedPoint {
  return {
    x: clampNorm(point.x),
    y: clampNorm(point.y),
  };
}

export function clampRect(rect: NormalizedRect): NormalizedRect {
  const x = clampNorm(rect.x);
  const y = clampNorm(rect.y);
  const w = Math.max(1, Math.min(1000 - x, rect.w));
  const h = Math.max(1, Math.min(1000 - y, rect.h));
  return { x, y, w, h };
}

export function normToPixel(point: NormalizedPoint, bounds: ViewportBounds): { x: number; y: number } {
  const clamped = clampPoint(point);
  return {
    x: bounds.originX + (clamped.x / 1000) * Math.max(1, bounds.widthPx),
    y: bounds.originY + (clamped.y / 1000) * Math.max(1, bounds.heightPx),
  };
}

export function pixelToNorm(pixelX: number, pixelY: number, bounds: ViewportBounds): NormalizedPoint {
  return clampPoint({
    x: ((pixelX - bounds.originX) / Math.max(1, bounds.widthPx)) * 1000,
    y: ((pixelY - bounds.originY) / Math.max(1, bounds.heightPx)) * 1000,
  });
}

export function normRectToPixel(rect: NormalizedRect, bounds: ViewportBounds): { x: number; y: number; w: number; h: number } {
  const clamped = clampRect(rect);
  return {
    x: bounds.originX + (clamped.x / 1000) * Math.max(1, bounds.widthPx),
    y: bounds.originY + (clamped.y / 1000) * Math.max(1, bounds.heightPx),
    w: (clamped.w / 1000) * Math.max(1, bounds.widthPx),
    h: (clamped.h / 1000) * Math.max(1, bounds.heightPx),
  };
}

export function pixelRectToNorm(
  rect: { x: number; y: number; w: number; h: number },
  bounds: ViewportBounds
): NormalizedRect {
  const width = Math.max(1, bounds.widthPx);
  const height = Math.max(1, bounds.heightPx);
  return clampRect({
    x: ((rect.x - bounds.originX) / width) * 1000,
    y: ((rect.y - bounds.originY) / height) * 1000,
    w: (rect.w / width) * 1000,
    h: (rect.h / height) * 1000,
  });
}

function rectsOverlapArea(
  a: { x: number; y: number; w: number; h: number },
  b: { x: number; y: number; w: number; h: number }
): number {
  const ox = Math.max(0, Math.min(a.x + a.w, b.x + b.w) - Math.max(a.x, b.x));
  const oy = Math.max(0, Math.min(a.y + a.h, b.y + b.h) - Math.max(a.y, b.y));
  return ox * oy;
}

/**
 * Picks a smart floating notepad anchor in pixels so it never obscures highlighted regions.
 */
export function findSmartNotepadPosition(
  bounds: ViewportBounds,
  notepadSize: { w: number; h: number },
  avoidNormRects: NormalizedRect[]
): { x: number; y: number } {
  const margin = 24;
  const maxX = Math.max(margin, bounds.widthPx - notepadSize.w - margin);
  const maxY = Math.max(margin, bounds.heightPx - notepadSize.h - margin);

  const candidates = [
    { x: maxX, y: margin + 56 }, // Top-right
    { x: margin, y: margin + 56 }, // Top-left
    { x: maxX, y: maxY }, // Bottom-right
    { x: margin, y: maxY }, // Bottom-left
  ];

  const avoidPx = avoidNormRects.map((r) => normRectToPixel(r, bounds));
  if (avoidPx.length === 0) {
    return candidates[0];
  }

  let best = candidates[0];
  let bestScore = Infinity;

  for (const cand of candidates) {
    const box = { x: cand.x, y: cand.y, w: notepadSize.w, h: notepadSize.h };
    const overlap = avoidPx.reduce((sum, r) => sum + rectsOverlapArea(box, r), 0);
    if (overlap < bestScore) {
      bestScore = overlap;
      best = cand;
    }
  }
  return best;
}

/**
 * Computes exact rendered pixel bounds for an `object-contain` video or image element inside its container,
 * ensuring 0-1000 normalized annotations and cursor coordinates map directly to real device screen pixels.
 */
export function getContainedMediaBounds(
  container: ViewportBounds,
  mediaWidth: number,
  mediaHeight: number
): ViewportBounds {
  if (
    mediaWidth <= 0 ||
    mediaHeight <= 0 ||
    container.widthPx <= 0 ||
    container.heightPx <= 0
  ) {
    return container;
  }

  const containerAspect = container.widthPx / container.heightPx;
  const mediaAspect = mediaWidth / mediaHeight;

  if (mediaAspect > containerAspect) {
    const renderedH = container.widthPx / mediaAspect;
    const offsetY = (container.heightPx - renderedH) / 2;
    return {
      originX: container.originX,
      originY: container.originY + offsetY,
      widthPx: container.widthPx,
      heightPx: renderedH,
    };
  }

  const renderedW = container.heightPx * mediaAspect;
  const offsetX = (container.widthPx - renderedW) / 2;
  return {
    originX: container.originX + offsetX,
    originY: container.originY,
    widthPx: renderedW,
    heightPx: container.heightPx,
  };
}

