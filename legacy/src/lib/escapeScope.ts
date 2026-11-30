import type { VoiceCaptionMode } from '../types';

/** Esc is grabbed globally only while AetherCursor has something to interrupt or clear. */
export function shouldCaptureEscape(s: {
  captionMode: VoiceCaptionMode | null;
  listening: boolean;
  thinking: boolean;
  guideActive: boolean;
  drawingCount: number;
}): boolean {
  return (
    s.listening || s.thinking || s.guideActive || s.drawingCount > 0 || (s.captionMode !== null && s.captionMode !== 'idle')
  );
}
