export interface PixelPoint {
  x: number;
  y: number;
}

/**
 * Builds a taut SVG quadratic Bezier path for the drag-and-drop tether line
 * stretching from the grabbed source point back to the companion cursor.
 */
export function buildDragTetherPath(source: PixelPoint, target: PixelPoint): string {
  const dx = target.x - source.x;
  const dy = target.y - source.y;
  const dist = Math.hypot(dx, dy);

  if (dist < 4) {
    return `M ${source.x.toFixed(1)} ${source.y.toFixed(1)} L ${target.x.toFixed(1)} ${target.y.toFixed(1)}`;
  }

  const mx = (source.x + target.x) / 2;
  const my = (source.y + target.y) / 2;

  // Subtle upward/perpendicular bow proportional to span, capped for visual crispness
  const bend = Math.min(26, dist * 0.14);
  const nx = -dy / dist;
  const ny = dx / dist;
  const cx = mx + nx * bend * 0.35;
  const cy = my + ny * bend * 0.35 - bend * 0.25;

  return `M ${source.x.toFixed(1)} ${source.y.toFixed(1)} Q ${cx.toFixed(1)} ${cy.toFixed(1)} ${target.x.toFixed(1)} ${target.y.toFixed(1)}`;
}
