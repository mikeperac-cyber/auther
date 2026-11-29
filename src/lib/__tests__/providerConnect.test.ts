import { expect, it } from 'vitest';
import { modelCandidates, pickModel } from '../providerConnect';

it('keeps the preferred model when the provider has it', () => {
  expect(pickModel(['a', 'gpt-4o-mini'], 'gpt-4o-mini')).toBe('gpt-4o-mini');
});

it('otherwise prefers a fast vision-capable chat model over embeddings/audio', () => {
  expect(pickModel(['text-embedding-3', 'whisper-1', 'gemini-2.5-flash', 'gemini-2.5-pro'], 'gemini-4-hydrogen')).toBe('gemini-2.5-flash');
});

it('falls back to the first chat model, then to the preferred id', () => {
  expect(pickModel(['whisper-1', 'some-model'], 'x')).toBe('some-model');
  expect(pickModel([], 'x')).toBe('x');
});

it('prefers lite models and skips non-chat Gemini variants', () => {
  const m = ['models/gemini-3.5-flash', 'models/gemini-3.5-flash-lite', 'models/gemini-3.8-live', 'models/lyria-3.5'];
  expect(modelCandidates(m, 'nope')).toEqual(['models/gemini-3.5-flash-lite', 'models/gemini-3.5-flash']);
});
