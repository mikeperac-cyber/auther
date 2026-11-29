import { expect, it } from 'vitest';
import { shouldCaptureEscape } from '../escapeScope';

const idle = { captionMode: null, listening: false, thinking: false, guideActive: false, drawingCount: 0 } as const;

it('leaves Esc to other apps while idle', () => {
  expect(shouldCaptureEscape(idle)).toBe(false);
  expect(shouldCaptureEscape({ ...idle, captionMode: 'idle' })).toBe(false);
});

it('captures Esc whenever something can be interrupted', () => {
  expect(shouldCaptureEscape({ ...idle, listening: true })).toBe(true);
  expect(shouldCaptureEscape({ ...idle, thinking: true })).toBe(true);
  expect(shouldCaptureEscape({ ...idle, guideActive: true })).toBe(true);
  expect(shouldCaptureEscape({ ...idle, drawingCount: 2 })).toBe(true);
  expect(shouldCaptureEscape({ ...idle, captionMode: 'speaking' })).toBe(true);
});
