import { expect, it } from 'vitest';
import { splitForTts } from '../audioEngine';

it('keeps short replies whole and caps long ones at 4 chunks', () => {
  expect(splitForTts('Click the blue button.')).toEqual(['Click the blue button.']);
  const long = Array.from({ length: 30 }, (_, i) => `Sentence number ${i} is here.`).join(' ');
  const chunks = splitForTts(long);
  expect(chunks.length).toBeLessThanOrEqual(4);
  expect(chunks.join(' ').replace(/\s+/g, ' ')).toBe(long);
});
