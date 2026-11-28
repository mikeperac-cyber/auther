import type { PinColorKey } from '../types';

export interface PinColorPreset {
  key: PinColorKey;
  name: string;
  shortLabel: string;
  defaultLabel: string;
  hex: string;
  borderClass: string;
  bgClass: string;
  badgeClass: string;
  dotClass: string;
  iconClass: string;
  ringClass: string;
}

export const PIN_COLOR_PRESETS: Record<PinColorKey, PinColorPreset> = {
  rose: {
    key: 'rose',
    name: 'Crimson · Focus',
    shortLabel: 'Focus',
    defaultLabel: 'Focus Target',
    hex: '#FF3B30',
    borderClass: 'border-rose-400/70',
    bgClass: 'bg-rose-500/10',
    badgeClass: 'border-rose-500/45 bg-neutral-950/92 text-rose-100',
    dotClass: 'bg-rose-500',
    iconClass: 'text-rose-400',
    ringClass: 'border-rose-400/90 bg-rose-500/25 shadow-[0_0_10px_rgba(255,59,48,0.65)]',
  },
  emerald: {
    key: 'emerald',
    name: 'Green · Button',
    shortLabel: 'Button',
    defaultLabel: 'Button',
    hex: '#10B981',
    borderClass: 'border-emerald-400/75',
    bgClass: 'bg-emerald-500/10',
    badgeClass: 'border-emerald-500/45 bg-neutral-950/92 text-emerald-100',
    dotClass: 'bg-emerald-500',
    iconClass: 'text-emerald-400',
    ringClass: 'border-emerald-400/90 bg-emerald-500/25 shadow-[0_0_10px_rgba(16,185,129,0.6)]',
  },
  blue: {
    key: 'blue',
    name: 'Blue · Search Bar',
    shortLabel: 'Search',
    defaultLabel: 'Search Bar',
    hex: '#3B82F6',
    borderClass: 'border-blue-400/75',
    bgClass: 'bg-blue-500/10',
    badgeClass: 'border-blue-500/45 bg-neutral-950/92 text-blue-100',
    dotClass: 'bg-blue-500',
    iconClass: 'text-blue-400',
    ringClass: 'border-blue-400/90 bg-blue-500/25 shadow-[0_0_10px_rgba(59,130,246,0.6)]',
  },
  amber: {
    key: 'amber',
    name: 'Amber · Input',
    shortLabel: 'Input',
    defaultLabel: 'Input Field',
    hex: '#F59E0B',
    borderClass: 'border-amber-400/75',
    bgClass: 'bg-amber-500/10',
    badgeClass: 'border-amber-500/45 bg-neutral-950/92 text-amber-100',
    dotClass: 'bg-amber-500',
    iconClass: 'text-amber-400',
    ringClass: 'border-amber-400/90 bg-amber-500/25 shadow-[0_0_10px_rgba(245,158,11,0.6)]',
  },
  violet: {
    key: 'violet',
    name: 'Violet · Panel',
    shortLabel: 'Panel',
    defaultLabel: 'Panel',
    hex: '#8B5CF6',
    borderClass: 'border-violet-400/75',
    bgClass: 'bg-violet-500/10',
    badgeClass: 'border-violet-500/45 bg-neutral-950/92 text-violet-100',
    dotClass: 'bg-violet-500',
    iconClass: 'text-violet-400',
    ringClass: 'border-violet-400/90 bg-violet-500/25 shadow-[0_0_10px_rgba(139,92,246,0.6)]',
  },
};

export const PIN_COLOR_LIST: PinColorPreset[] = [
  PIN_COLOR_PRESETS.emerald,
  PIN_COLOR_PRESETS.blue,
  PIN_COLOR_PRESETS.amber,
  PIN_COLOR_PRESETS.violet,
  PIN_COLOR_PRESETS.rose,
];

export function isValidPinColor(val: unknown): val is PinColorKey {
  return (
    val === 'rose' ||
    val === 'emerald' ||
    val === 'blue' ||
    val === 'amber' ||
    val === 'violet'
  );
}

export function inferPinColorFromUia(controlType?: string, name?: string): PinColorKey {
  const ct = (controlType ?? '').toLowerCase();
  const nm = (name ?? '').toLowerCase();
  if (nm.includes('search') || ct.includes('search') || ct.includes('edit') || ct.includes('combo')) {
    return 'blue';
  }
  if (ct.includes('button') || ct.includes('menu') || ct.includes('link')) {
    return 'emerald';
  }
  if (ct.includes('slider') || ct.includes('check') || ct.includes('radio') || ct.includes('input')) {
    return 'amber';
  }
  if (ct.includes('pane') || ct.includes('window') || ct.includes('tab') || ct.includes('list')) {
    return 'violet';
  }
  return 'rose';
}
