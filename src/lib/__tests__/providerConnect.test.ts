import { expect, it } from 'vitest';
import { pickModel } from '../providerConnect';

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
