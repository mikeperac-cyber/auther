import { motion } from 'motion/react';
import type { DrawElement, NormalizedRect } from '../types';
import { normRectToPixel, normToPixel, type ViewportBounds } from '../lib/coordinates';

interface AnnotationLayerProps {
  elements: DrawElement[];
  bounds: ViewportBounds;
  hoverRegion: NormalizedRect | null;
}

export function AnnotationLayer({ elements, bounds, hoverRegion }: AnnotationLayerProps) {
  const hoverPx = hoverRegion ? normRectToPixel(hoverRegion, bounds) : null;
  const arrowColors = Array.from(
    new Set(
      elements
        .filter((el): el is Extract<DrawElement, { type: 'arrow' }> => el.type === 'arrow')
        .map((el) => el.color || '#3B82F6')
    )
  );
  const markerIdFor = (color: string) =>
    `aether-arrow-${color.replace(/[^a-zA-Z0-9]/g, '') || 'default'}`;

  return (
    <svg
      className="pointer-events-none fixed inset-0 z-30 h-full w-full overflow-visible"
      viewBox={`0 0 ${Math.max(1, bounds.widthPx)} ${Math.max(1, bounds.heightPx)}`}
    >
      <defs>
        {arrowColors.map((color) => (
          <marker
            key={color}
            id={markerIdFor(color)}
            markerWidth="10"
            markerHeight="7"
            refX="8"
            refY="3.5"
            orient="auto"
          >
            <polygon points="0 0, 10 3.5, 0 7" fill={color} />
          </marker>
        ))}
      </defs>

      {elements.map((el, idx) => {
        if (el.type === 'box') {
          const r = normRectToPixel({ x: el.x, y: el.y, w: el.w, h: el.h }, bounds);
          const stroke = el.color || '#3B82F6';
          return (
            <g key={`box-${idx}`}>
              <motion.rect
                initial={{ opacity: 0, scale: 0.96 }}
                animate={{ opacity: 1, scale: 1 }}
                transition={{ duration: 0.18 }}
                x={r.x}
                y={r.y}
                width={r.w}
                height={r.h}
                rx={8}
                fill="rgba(37, 99, 235, 0.10)"
                stroke={stroke}
                strokeWidth={2}
              />
              {el.label && (
                <g transform={`translate(${r.x}, ${Math.max(22, r.y - 8)})`}>
                  <rect
                    x={0}
                    y={-18}
                    width={Math.min(260, el.label.length * 7.4 + 16)}
                    height={22}
                    rx={6}
                    fill="#0F172A"
                    fillOpacity={0.92}
                    stroke="rgba(148,163,184,0.3)"
                  />
                  <text
                    x={8}
                    y={-3}
                    fill="#F8FAFC"
                    fontSize="11.5"
                    fontFamily="DM Sans, sans-serif"
                    fontWeight="500"
                  >
                    {el.label}
                  </text>
                </g>
              )}
            </g>
          );
        }

        if (el.type === 'arrow') {
          const p1 = normToPixel({ x: el.from_x, y: el.from_y }, bounds);
          const p2 = normToPixel({ x: el.to_x, y: el.to_y }, bounds);
          const cx = (p1.x + p2.x) / 2;
          const cy = Math.min(p1.y, p2.y) - 48;
          const d = `M ${p1.x} ${p1.y} Q ${cx} ${cy} ${p2.x} ${p2.y}`;
          const stroke = el.color || '#3B82F6';
          return (
            <g key={`arrow-${idx}`}>
              <motion.path
                d={d}
                fill="none"
                stroke={stroke}
                strokeWidth={2.5}
                strokeLinecap="round"
                markerEnd={`url(#${markerIdFor(stroke)})`}
                initial={{ pathLength: 0, opacity: 0 }}
                animate={{ pathLength: 1, opacity: 1 }}
                transition={{ duration: 0.35, ease: [0.16, 1, 0.3, 1] }}
              />
              {el.label && (
                <text
                  x={cx}
                  y={Math.max(18, cy - 6)}
                  textAnchor="middle"
                  fill="#F8FAFC"
                  fontSize="12"
                  fontWeight="600"
                  className="drop-shadow-[0_1px_4px_rgba(15,23,42,0.95)]"
                >
                  {el.label}
                </text>
              )}
            </g>
          );
        }

        if (el.type === 'circle') {
          const c = normToPixel({ x: el.x, y: el.y }, bounds);
          const radiusPx = Math.max(14, (el.radius / 1000) * Math.min(bounds.widthPx, bounds.heightPx));
          const circumference = 2 * Math.PI * radiusPx;
          return (
            <g key={`circle-${idx}`}>
              <motion.circle
                cx={c.x}
                cy={c.y}
                r={radiusPx}
                fill="rgba(37, 99, 235, 0.08)"
                stroke={el.color || '#3B82F6'}
                strokeWidth={2.5}
                strokeDasharray={circumference}
                initial={{ strokeDashoffset: circumference, opacity: 0 }}
                animate={{ strokeDashoffset: 0, opacity: 1 }}
                transition={{ duration: 0.42, ease: [0.16, 1, 0.3, 1] }}
              />
              {el.label && (
                <text
                  x={c.x}
                  y={c.y - radiusPx - 8}
                  textAnchor="middle"
                  fill="#F8FAFC"
                  fontSize="12"
                  fontWeight="600"
                  className="drop-shadow-[0_1px_4px_rgba(15,23,42,0.95)]"
                >
                  {el.label}
                </text>
              )}
            </g>
          );
        }

        return null;
      })}

      {/* Bidirectional hover highlight from FloatingNotepad numbered items */}
      {hoverPx && (
        <motion.rect
          initial={{ opacity: 0 }}
          animate={{ opacity: 1 }}
          x={hoverPx.x}
          y={hoverPx.y}
          width={hoverPx.w}
          height={hoverPx.h}
          rx={8}
          fill="rgba(59, 130, 246, 0.16)"
          stroke="#60A5FA"
          strokeWidth={2.5}
          strokeDasharray="6 4"
        />
      )}
    </svg>
  );
}
