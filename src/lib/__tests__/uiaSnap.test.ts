import { expect, it } from 'vitest';
import type { UiaElementSummary } from '../../types';
import { snapPointToUia, snapToolArgs } from '../uiaSnap';

const el = (id: string, controlType: string, x: number, y: number, w: number, h: number): UiaElementSummary => ({
  id, name: id, controlType, rect: { x, y, w, h },
});
const btn = el('Save', 'Button', 100, 100, 40, 20);
const pane = el('Main', 'Pane', 0, 0, 1000, 1000);

it('snaps a point inside a button to its center, preferring it over the pane', () => {
  expect(snapPointToUia({ x: 105, y: 102 }, [pane, btn])).toEqual({ point: { x: 120, y: 110 }, element: btn });
});

it('never snaps to containers', () => {
  expect(snapPointToUia({ x: 500, y: 500 }, [pane])).toEqual({ point: { x: 500, y: 500 } });
});

it('snaps nearby points within 40 units, leaves far ones alone', () => {
  expect(snapPointToUia({ x: 120, y: 140 }, [btn]).element).toBe(btn);
  expect(snapPointToUia({ x: 120, y: 175 }, [btn])).toEqual({ point: { x: 120, y: 175 } });
  expect(snapPointToUia({ x: 1, y: 1 }, [])).toEqual({ point: { x: 1, y: 1 } });
});

it('snaps draw pointers (adding a label) and click targets', () => {
  const drawn = snapToolArgs('draw_on_screen', { elements: [{ type: 'pointer', x: 105, y: 102 }, { type: 'box', x: 1, y: 1, w: 1, h: 1 }] }, [btn]);
  expect(drawn.elements).toEqual([{ type: 'pointer', x: 120, y: 110, label: 'Save' }, { type: 'box', x: 1, y: 1, w: 1, h: 1 }]);
  expect(snapToolArgs('click_ui_element', { x: 105, y: 102 }, [btn])).toEqual({ x: 120, y: 110 });
});

it('does not snap into the middle of a large list', () => {
  const list = el('Files', 'List', 0, 0, 500, 500);
  expect(snapPointToUia({ x: 50, y: 300 }, [list])).toEqual({ point: { x: 50, y: 300 } });
});
