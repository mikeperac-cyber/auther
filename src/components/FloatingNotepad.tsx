import React, { useEffect, useRef, useState } from 'react';
import katex from 'katex';
import {
  AlertCircle,
  Check,
  CheckCircle2,
  Copy,
  Crosshair,
  Download,
  Edit3,
  Eye,
  Keyboard,
  MousePointer2,
  Pin,
  Play,
  Plus,
  X,
} from 'lucide-react';
import type { NormalizedRect, NotepadDocument, PixelRect } from '../types';
import { exportMarkdownToLocalFs } from '../lib/notepadExport';

interface FloatingNotepadProps {
  notepad: NotepadDocument;
  pickingUi?: boolean;
  onChange: (updated: NotepadDocument) => void;
  onClose: (id: string) => void;
  onHoverRegion: (rect: NormalizedRect | null) => void;
  onBoundsChange: (id: string, rect: PixelRect) => void;
  onStartLinkUi?: (notepadId: string) => void;
  onPointStep?: (stepText: string, rect?: NormalizedRect) => void;
  onExecuteStep?: (stepText: string, rect?: NormalizedRect) => void;
  onPinStep?: (stepText: string, rect: NormalizedRect) => void;
  onTypeToScreen?: (text: string) => void;
  onRunAllSteps?: (notepad: NotepadDocument) => void;
  onExported?: (info: { filename: string; locationLabel: string }) => void;
  onConfirmReviewDraft?: (notepad: NotepadDocument) => void;
  onDiscardReviewDraft?: (notepad: NotepadDocument) => void;
}

function renderKatexHtml(expr: string, displayMode: boolean): string {
  try {
    return katex.renderToString(expr.trim(), {
      displayMode,
      throwOnError: false,
      strict: false,
    });
  } catch {
    return expr;
  }
}

function extractTypableSnippet(text: string): string | null {
  const backtickMatch = /`([^`]+)`/.exec(text);
  if (backtickMatch?.[1]) return backtickMatch[1];
  const quoteMatch = /"([^"]{2,})"/.exec(text);
  if (quoteMatch?.[1] && /\b(type|enter|write|search|paste|input)\b/i.test(text)) {
    return quoteMatch[1];
  }
  return null;
}

function CodeBlock({
  code,
  lang,
  onTypeToScreen,
}: {
  code: string;
  lang: string;
  onTypeToScreen?: (text: string) => void;
}) {
  const [copied, setCopied] = useState(false);

  const handleCopy = async () => {
    try {
      await navigator.clipboard.writeText(code);
      setCopied(true);
      setTimeout(() => setCopied(false), 1500);
    } catch {
      // Clipboard blocked in non-HTTPS contexts
    }
  };

  return (
    <div className="my-2.5 overflow-hidden rounded-lg border border-[#D4C8C2] bg-[#242429] text-slate-100">
      <div className="flex items-center justify-between border-b border-white/10 px-3 py-1.5 text-xs text-slate-300">
        <span className="font-mono">{lang || 'code'}</span>
        <div className="flex items-center gap-1.5">
          {onTypeToScreen && (
            <button
              type="button"
              onClick={() => onTypeToScreen(code)}
              title="Type code into active UI input"
              className="inline-flex items-center gap-1 rounded px-2 py-0.5 text-xs font-medium text-slate-300 transition-colors hover:bg-white/10 hover:text-white whitespace-nowrap shrink-0"
            >
              <Keyboard className="h-3 w-3" />
              <span>Type</span>
            </button>
          )}
          <button
            type="button"
            onClick={handleCopy}
            className="inline-flex items-center gap-1 rounded px-2 py-0.5 text-xs font-medium text-slate-300 transition-colors hover:bg-white/10 hover:text-white whitespace-nowrap shrink-0"
          >
            {copied ? <Check className="h-3.5 w-3.5 text-emerald-400" /> : <Copy className="h-3.5 w-3.5" />}
            <span>{copied ? 'Copied' : 'Copy'}</span>
          </button>
        </div>
      </div>
      <pre className="overflow-x-auto p-3 font-mono text-xs leading-relaxed text-slate-100">
        <code>{code}</code>
      </pre>
    </div>
  );
}

function renderInlineFormatted(text: string): React.ReactNode[] {
  const tokens: React.ReactNode[] = [];
  const regex = /(\$\$?[^$]+\$\$?|`[^`]+`|\*\*[^*]+\*\*)/g;
  let lastIndex = 0;
  let match: RegExpExecArray | null;
  let k = 0;

  while ((match = regex.exec(text)) !== null) {
    if (match.index > lastIndex) {
      tokens.push(text.slice(lastIndex, match.index));
    }
    const raw = match[0];
    if (raw.startsWith('$$') && raw.endsWith('$$')) {
      tokens.push(
        <span
          key={k++}
          className="inline-block align-middle"
          dangerouslySetInnerHTML={{ __html: renderKatexHtml(raw.slice(2, -2), false) }}
        />
      );
    } else if (raw.startsWith('$') && raw.endsWith('$')) {
      tokens.push(
        <span
          key={k++}
          className="inline-block align-middle"
          dangerouslySetInnerHTML={{ __html: renderKatexHtml(raw.slice(1, -1), false) }}
        />
      );
    } else if (raw.startsWith('`') && raw.endsWith('`')) {
      tokens.push(
        <code
          key={k++}
          className="rounded border border-[#D9CECA] bg-white/75 px-1.5 py-0.5 font-mono text-[12px] text-[#242429]"
        >
          {raw.slice(1, -1)}
        </code>
      );
    } else if (raw.startsWith('**') && raw.endsWith('**')) {
      tokens.push(
        <strong key={k++} className="font-semibold text-[#1B1B20]">
          {raw.slice(2, -2)}
        </strong>
      );
    }
    lastIndex = match.index + raw.length;
  }

  if (lastIndex < text.length) {
    tokens.push(text.slice(lastIndex));
  }
  return tokens;
}

export function FloatingNotepad({
  notepad,
  pickingUi = false,
  onChange,
  onClose,
  onHoverRegion,
  onBoundsChange,
  onStartLinkUi,
  onPointStep,
  onExecuteStep,
  onPinStep,
  onTypeToScreen,
  onRunAllSteps,
  onExported,
  onConfirmReviewDraft,
  onDiscardReviewDraft,
}: FloatingNotepadProps) {
  const cardRef = useRef<HTMLDivElement>(null);
  const [editMode, setEditMode] = useState(Boolean(notepad.reviewDraft));
  const [exportStatus, setExportStatus] = useState<{
    state: 'idle' | 'saving' | 'saved' | 'error';
    message?: string;
  }>({ state: 'idle' });
  const exportTimerRef = useRef<number | null>(null);

  const activeTab =
    notepad.tabs.find((t) => t.id === notepad.activeTabId) ?? notepad.tabs[0];

  useEffect(() => {
    if (notepad.reviewDraft) {
      setEditMode(true);
    }
  }, [notepad.reviewDraft]);

  useEffect(() => {
    return () => {
      if (exportTimerRef.current) window.clearTimeout(exportTimerRef.current);
    };
  }, []);

  const onBoundsChangeRef = useRef(onBoundsChange);
  onBoundsChangeRef.current = onBoundsChange;

  useEffect(() => {
    const el = cardRef.current;
    if (!el) return;
    const report = () => {
      const r = el.getBoundingClientRect();
      onBoundsChangeRef.current(notepad.id, {
        x: Math.round(r.left),
        y: Math.round(r.top),
        w: Math.round(r.width),
        h: Math.round(r.height),
      });
    };
    report();
    const obs = new ResizeObserver(report);
    obs.observe(el);
    return () => obs.disconnect();
  }, [notepad.id, notepad.position.x, notepad.position.y, notepad.size.w, notepad.size.h]);

  const startDrag = (e: React.MouseEvent) => {
    if ((e.target as HTMLElement).closest('button')) return;
    e.preventDefault();
    const startX = e.clientX;
    const startY = e.clientY;
    const origX = notepad.position.x;
    const origY = notepad.position.y;

    const onMove = (mv: MouseEvent) => {
      onChange({
        ...notepad,
        position: {
          x: Math.max(8, Math.min(window.innerWidth - 160, origX + (mv.clientX - startX))),
          y: Math.max(48, Math.min(window.innerHeight - 100, origY + (mv.clientY - startY))),
        },
      });
    };
    const onUp = () => {
      window.removeEventListener('mousemove', onMove);
      window.removeEventListener('mouseup', onUp);
    };
    window.addEventListener('mousemove', onMove);
    window.addEventListener('mouseup', onUp);
  };

  const startResize = (e: React.MouseEvent) => {
    e.preventDefault();
    e.stopPropagation();
    const startX = e.clientX;
    const startY = e.clientY;
    const origW = notepad.size.w;
    const origH = notepad.size.h;

    const onMove = (mv: MouseEvent) => {
      onChange({
        ...notepad,
        size: {
          w: Math.max(320, Math.min(780, origW + (mv.clientX - startX))),
          h: Math.max(220, Math.min(720, origH + (mv.clientY - startY))),
        },
      });
    };
    const onUp = () => {
      window.removeEventListener('mousemove', onMove);
      window.removeEventListener('mouseup', onUp);
    };
    window.addEventListener('mousemove', onMove);
    window.addEventListener('mouseup', onUp);
  };

  const updateActiveMarkdown = (nextMarkdown: string) => {
    if (!activeTab) return;
    onChange({
      ...notepad,
      tabs: notepad.tabs.map((t) =>
        t.id === activeTab.id ? { ...t, markdownContent: nextMarkdown } : t
      ),
    });
  };

  const toggleCheckboxAtLine = (lineIdx: number) => {
    if (!activeTab) return;
    const lines = activeTab.markdownContent.split('\n');
    const line = lines[lineIdx] ?? '';
    if (line.includes('- [ ] ')) {
      lines[lineIdx] = line.replace('- [ ] ', '- [x] ');
    } else if (line.includes('- [x] ')) {
      lines[lineIdx] = line.replace('- [x] ', '- [ ] ');
    }
    updateActiveMarkdown(lines.join('\n'));
  };

  const handleAddTab = () => {
    const id = `tab_${Date.now()}`;
    onChange({
      ...notepad,
      tabs: [
        ...notepad.tabs,
        {
          id,
          title: `Note ${notepad.tabs.length + 1}`,
          markdownContent:
            '# Quick Screen Guide\n## Link controls or write steps to drive the UI\n\n1. Use Link UI in the top bar to attach any screen element.\n',
        },
      ],
      activeTabId: id,
    });
  };

  const handleCloseTab = (tabId: string) => {
    if (notepad.tabs.length <= 1) {
      onClose(notepad.id);
      return;
    }
    const nextTabs = notepad.tabs.filter((t) => t.id !== tabId);
    onChange({
      ...notepad,
      tabs: nextTabs,
      activeTabId: notepad.activeTabId === tabId ? nextTabs[0].id : notepad.activeTabId,
    });
  };

  const handleExportMd = async () => {
    if (!activeTab || exportStatus.state === 'saving') return;
    if (exportTimerRef.current) window.clearTimeout(exportTimerRef.current);
    setExportStatus({ state: 'saving' });

    try {
      const result = await exportMarkdownToLocalFs(
        activeTab.title,
        activeTab.markdownContent
      );
      if (result.cancelled) {
        setExportStatus({ state: 'idle' });
        return;
      }
      setExportStatus({
        state: 'saved',
        message: `Exported to ${result.locationLabel}`,
      });
      onExported?.({
        filename: result.filename,
        locationLabel: result.locationLabel,
      });
      exportTimerRef.current = window.setTimeout(() => {
        setExportStatus({ state: 'idle' });
      }, 4000);
    } catch (err) {
      setExportStatus({
        state: 'error',
        message: err instanceof Error ? err.message : 'Failed to export Markdown file',
      });
    }
  };

  const renderMarkdownBlocks = (markdown: string) => {
    const lines = markdown.split('\n');
    const blocks: React.ReactNode[] = [];
    let i = 0;

    while (i < lines.length) {
      const line = lines[i];

      if (line.trim().startsWith('```')) {
        const lang = line.trim().slice(3).trim();
        const codeLines: string[] = [];
        i++;
        while (i < lines.length && !lines[i].trim().startsWith('```')) {
          codeLines.push(lines[i]);
          i++;
        }
        blocks.push(
          <CodeBlock
            key={`cb-${i}`}
            code={codeLines.join('\n')}
            lang={lang}
            onTypeToScreen={onTypeToScreen}
          />
        );
        i++;
        continue;
      }

      if (line.trim().startsWith('$$') && line.trim() !== '$$') {
        const expr = line.trim().slice(2).replace(/\$\$$/, '');
        blocks.push(
          <div
            key={`k-${i}`}
            className="my-2 overflow-x-auto rounded-lg border border-[#E0D4CE] bg-white/65 p-2.5 text-center text-[#242429]"
            dangerouslySetInnerHTML={{ __html: renderKatexHtml(expr, true) }}
          />
        );
        i++;
        continue;
      }

      if (line.startsWith('### ')) {
        blocks.push(
          <h4 key={i} className="mt-3 mb-1 font-display text-sm font-semibold text-[#2B2A2F]">
            {renderInlineFormatted(line.slice(4))}
          </h4>
        );
      } else if (line.startsWith('## ')) {
        blocks.push(
          <p key={i} className="mt-0.5 mb-4 text-[13.5px] font-medium text-[#756E6E]">
            {renderInlineFormatted(line.slice(3))}
          </p>
        );
      } else if (line.startsWith('# ')) {
        blocks.push(
          <h2
            key={i}
            className="mt-0.5 mb-1 font-display text-[22px] font-bold tracking-tight text-[#242429] leading-snug"
          >
            {renderInlineFormatted(line.slice(2))}
          </h2>
        );
      } else if (line.trim().startsWith('- [ ] ') || line.trim().startsWith('- [x] ')) {
        const checked = line.trim().startsWith('- [x] ');
        const text = line.trim().slice(6);
        const lineIdx = i;
        blocks.push(
          <div
            key={i}
            className="group my-1 flex items-center justify-between gap-2 rounded-md px-1.5 py-1 transition-colors hover:bg-[#EFE6E0]/70"
          >
            <label className="flex flex-1 cursor-pointer items-start gap-2.5 text-[14px] leading-snug text-[#2A2A30]">
              <input
                type="checkbox"
                checked={checked}
                onChange={() => toggleCheckboxAtLine(lineIdx)}
                className="mt-0.5 h-3.5 w-3.5 rounded border-[#B9ABA5] text-[#A93A32] focus:ring-[#A93A32]"
              />
              <span className={checked ? 'text-[#8C8382] line-through' : ''}>
                {renderInlineFormatted(text)}
              </span>
            </label>
            {!checked && onExecuteStep && (
              <button
                type="button"
                onClick={() => onExecuteStep(text)}
                title="Execute this item on screen with Clicky"
                className="opacity-0 group-hover:opacity-100 inline-flex items-center gap-1 rounded px-1.5 py-0.5 text-[11px] font-medium text-[#A93A32] transition-opacity hover:bg-[#A93A32]/10 whitespace-nowrap shrink-0"
              >
                <Play className="h-3 w-3" />
                <span>Run</span>
              </button>
            )}
          </div>
        );
      } else if (/^\d+\.\s+/.test(line.trim())) {
        const match = /^(\d+)\.\s+(.*)$/.exec(line.trim());
        const itemNum = Number(match?.[1] ?? 0);
        const content = match?.[2] ?? line;
        const linked = activeTab?.linkedRegions?.find((r) => r.itemIndex === itemNum);
        const typable = extractTypableSnippet(content);

        blocks.push(
          <div
            key={i}
            onMouseEnter={() => linked && onHoverRegion(linked.rect)}
            onMouseLeave={() => linked && onHoverRegion(null)}
            className={`group my-1.5 flex items-start justify-between gap-2 rounded-lg px-2 py-1.5 transition-colors ${
              linked
                ? 'hover:bg-[#EFE5DF]/80'
                : 'hover:bg-[#EFE5DF]/55'
            }`}
          >
            <button
              type="button"
              onClick={() => {
                if (linked) {
                  onPointStep?.(content, linked.rect);
                } else {
                  onPointStep?.(content);
                }
              }}
              className="flex flex-1 items-start gap-2.5 text-left text-[14.5px] leading-snug text-[#26262C]"
            >
              <span
                className="mt-0.5 inline-flex h-5 w-5 shrink-0 items-center justify-center rounded-full border border-[#A93A32]/75 text-[11px] font-semibold text-[#A93A32] tabular-nums"
              >
                {itemNum}
              </span>
              <span className="font-medium">{renderInlineFormatted(content)}</span>
            </button>

            {/* Row Screen-Interaction Affordances */}
            <div className="flex items-center gap-0.5 opacity-0 transition-opacity group-hover:opacity-100 focus-within:opacity-100 shrink-0">
              {onPointStep && (
                <button
                  type="button"
                  onClick={(e) => {
                    e.stopPropagation();
                    onPointStep(content, linked?.rect);
                  }}
                  title="Point Clicky at this screen target"
                  className="inline-flex items-center gap-1 rounded px-1.5 py-0.5 text-[11px] font-medium text-[#6B6465] hover:bg-black/5 hover:text-[#242429] whitespace-nowrap"
                >
                  <MousePointer2 className="h-3 w-3 text-[#A93A32]" />
                  <span>Point</span>
                </button>
              )}
              {linked && onPinStep && (
                <button
                  type="button"
                  onClick={(e) => {
                    e.stopPropagation();
                    onPinStep(content, linked.rect);
                  }}
                  title="Pin Clicky to this linked screen element"
                  className="inline-flex items-center gap-1 rounded px-1.5 py-0.5 text-[11px] font-medium text-[#6B6465] hover:bg-black/5 hover:text-[#242429] whitespace-nowrap"
                >
                  <Pin className="h-3 w-3 text-emerald-700" />
                  <span>Pin</span>
                </button>
              )}
              {typable && onTypeToScreen && (
                <button
                  type="button"
                  onClick={(e) => {
                    e.stopPropagation();
                    onTypeToScreen(typable);
                  }}
                  title={`Type "${typable}" into active screen input`}
                  className="inline-flex items-center gap-1 rounded px-1.5 py-0.5 text-[11px] font-medium text-[#6B6465] hover:bg-black/5 hover:text-[#242429] whitespace-nowrap"
                >
                  <Keyboard className="h-3 w-3 text-blue-700" />
                  <span>Type</span>
                </button>
              )}
              {onExecuteStep && (
                <button
                  type="button"
                  onClick={(e) => {
                    e.stopPropagation();
                    onExecuteStep(content, linked?.rect);
                  }}
                  title={linked ? 'Click linked UI target on screen' : 'Run step on screen with Clicky'}
                  className="inline-flex items-center gap-1 rounded px-1.5 py-0.5 text-[11px] font-medium text-[#A93A32] hover:bg-[#A93A32]/10 whitespace-nowrap"
                >
                  <Play className="h-3 w-3" />
                  <span>{linked ? 'Click' : 'Run'}</span>
                </button>
              )}
            </div>
          </div>
        );
      } else if (line.trim().startsWith('- ')) {
        blocks.push(
          <div key={i} className="my-0.5 flex items-start gap-2 pl-1.5 text-[14px] leading-relaxed text-[#2A2A30]">
            <span className="mt-2 h-1.5 w-1.5 shrink-0 rounded-full bg-[#A93A32]/75" />
            <span>{renderInlineFormatted(line.trim().slice(2))}</span>
          </div>
        );
      } else if (line.trim() === '') {
        blocks.push(<div key={i} className="h-2" />);
      } else {
        blocks.push(
          <p key={i} className="my-1 text-[14px] leading-relaxed text-[#2A2A30]">
            {renderInlineFormatted(line)}
          </p>
        );
      }

      i++;
    }
    return blocks;
  };

  return (
    <div
      ref={cardRef}
      style={{
        left: notepad.position.x,
        top: notepad.position.y,
        width: notepad.size.w,
        height: notepad.size.h,
      }}
      className="fixed z-35 flex flex-col overflow-hidden rounded-xl border border-[#CBC1C3] bg-[#FAF5F0] text-[#242429] shadow-[0_22px_50px_-14px_rgba(0,0,0,0.62)]"
    >
      {/* HeyClicky Taupe Title Bar */}
      <div
        onMouseDown={startDrag}
        className="relative flex cursor-grab items-center justify-between border-b border-[#CCC2C3] bg-[#DFD7D8] px-3 py-1.5 active:cursor-grabbing"
      >
        <span className="truncate text-[11px] font-medium tracking-tight text-[#6B6465]">
          {notepad.title || 'heyclicky notepad'}
        </span>

        <div className="flex items-center gap-0.5 shrink-0">
          {onStartLinkUi && (
            <button
              type="button"
              onClick={() => onStartLinkUi(notepad.id)}
              title="Pick a control on screen to link as an interactive step"
              className={`inline-flex items-center gap-1 rounded px-1.5 py-0.5 text-[11px] font-medium transition-colors whitespace-nowrap ${
                pickingUi
                  ? 'bg-[#A93A32] text-white'
                  : 'text-[#5C5556] hover:bg-black/8 hover:text-[#242429]'
              }`}
            >
              <Crosshair className="h-3 w-3" />
              <span>{pickingUi ? 'Picking...' : 'Link UI'}</span>
            </button>
          )}
          {onRunAllSteps && (
            <button
              type="button"
              onClick={() => onRunAllSteps(notepad)}
              title="Walk through or execute notepad steps on screen"
              className="inline-flex items-center gap-1 rounded px-1.5 py-0.5 text-[11px] font-medium text-[#5C5556] transition-colors hover:bg-black/8 hover:text-[#242429] whitespace-nowrap"
            >
              <Play className="h-3 w-3 text-[#A93A32]" />
              <span>Run</span>
            </button>
          )}
          <button
            type="button"
            onClick={() => setEditMode((v) => !v)}
            title={editMode ? 'Preview Notepad' : 'Edit Markdown'}
            className="inline-flex items-center gap-1 rounded px-1.5 py-0.5 text-[11px] font-medium text-[#5C5556] transition-colors hover:bg-black/8 hover:text-[#242429] whitespace-nowrap"
          >
            {editMode ? <Eye className="h-3 w-3" /> : <Edit3 className="h-3 w-3" />}
            <span>{editMode ? 'View' : 'Edit'}</span>
          </button>
          <button
            type="button"
            onClick={() => void handleExportMd()}
            disabled={exportStatus.state === 'saving'}
            title="Export .md directly to local file system"
            className={`inline-flex items-center gap-1 rounded px-1.5 py-0.5 text-[11px] font-medium transition-colors whitespace-nowrap ${
              exportStatus.state === 'saved'
                ? 'bg-emerald-700/15 text-emerald-800'
                : 'text-[#5C5556] hover:bg-black/8 hover:text-[#242429]'
            } disabled:opacity-50`}
          >
            {exportStatus.state === 'saved' ? (
              <CheckCircle2 className="h-3 w-3 text-emerald-700" />
            ) : (
              <Download className="h-3 w-3" />
            )}
            <span>
              {exportStatus.state === 'saving'
                ? 'Saving...'
                : exportStatus.state === 'saved'
                ? 'Saved'
                : 'Export'}
            </span>
          </button>
          <button
            type="button"
            onClick={() => onClose(notepad.id)}
            title="Close Notepad"
            className="rounded p-1 text-[#6B6465] transition-colors hover:bg-black/8 hover:text-[#242429]"
          >
            <X className="h-3.5 w-3.5" />
          </button>
        </div>
      </div>

      {/* Multi-Tab Strip (shown cleanly when >1 tab or in Edit mode) */}
      {(notepad.tabs.length > 1 || editMode) && (
        <div className="flex items-center gap-1 overflow-x-auto border-b border-[#DDD2CF] bg-[#EFE8E5] px-2.5 py-1">
          {notepad.tabs.map((tab) => {
            const active = tab.id === activeTab?.id;
            return (
              <div
                key={tab.id}
                className={`group flex items-center gap-1.5 rounded-md px-2 py-0.5 text-[11px] font-medium transition-colors whitespace-nowrap shrink-0 ${
                  active
                    ? 'border border-[#CCC0BC] bg-[#FAF5F0] text-[#242429]'
                    : 'text-[#6B6465] hover:bg-white/60 hover:text-[#242429]'
                }`}
              >
                <button
                  type="button"
                  onClick={() => onChange({ ...notepad, activeTabId: tab.id })}
                  className="max-w-[120px] truncate"
                >
                  {tab.title}
                </button>
                <button
                  type="button"
                  onClick={() => handleCloseTab(tab.id)}
                  className="opacity-60 hover:opacity-100"
                  aria-label={`Close ${tab.title}`}
                >
                  <X className="h-3 w-3" />
                </button>
              </div>
            );
          })}
          <button
            type="button"
            onClick={handleAddTab}
            title="New Tab"
            className="rounded-md p-1 text-[#6B6465] hover:bg-white/70 hover:text-[#242429] shrink-0"
          >
            <Plus className="h-3 w-3" />
          </button>
        </div>
      )}

      {/* Export Feedback Banner */}
      {(exportStatus.state === 'saved' || exportStatus.state === 'error') && exportStatus.message && (
        <div
          role="status"
          className={`flex items-center justify-between gap-2 border-b px-3 py-1.5 text-xs ${
            exportStatus.state === 'saved'
              ? 'border-emerald-200 bg-emerald-50 text-emerald-800'
              : 'border-rose-200 bg-rose-50 text-rose-800'
          }`}
        >
          <div className="flex items-center gap-1.5 min-w-0">
            {exportStatus.state === 'saved' ? (
              <CheckCircle2 className="h-3.5 w-3.5 shrink-0 text-emerald-600" />
            ) : (
              <AlertCircle className="h-3.5 w-3.5 shrink-0 text-rose-600" />
            )}
            <span className="truncate font-medium">{exportStatus.message}</span>
          </div>
          <button
            type="button"
            onClick={() => setExportStatus({ state: 'idle' })}
            className="rounded p-0.5 opacity-70 hover:opacity-100"
            aria-label="Dismiss export status"
          >
            <X className="h-3 w-3" />
          </button>
        </div>
      )}

      {/* Review Draft Metadata Header Strip (when reviewing an outgoing agent action) */}
      {notepad.reviewDraft && (
        <div className="space-y-1.5 border-b border-[#DDD2CF] bg-[#F3ECE6] px-4 py-2.5 text-xs text-[#242429]">
          <div className="flex items-center justify-between gap-2 text-[11px] font-medium text-[#6B6465]">
            <span>
              Action Review ·{' '}
              {notepad.reviewDraft.kind === 'email'
                ? 'Gmail Message'
                : notepad.reviewDraft.kind === 'workspace_files'
                ? 'Workspace File'
                : 'Action Parameters'}
            </span>
          </div>
          {notepad.reviewDraft.kind === 'email' && (
            <div className="grid grid-cols-1 gap-1.5 sm:grid-cols-2">
              <input
                type="text"
                value={notepad.reviewDraft.recipientOrTarget ?? ''}
                onChange={(e) =>
                  onChange({
                    ...notepad,
                    reviewDraft: { ...notepad.reviewDraft!, recipientOrTarget: e.target.value },
                  })
                }
                placeholder="To: recipient@example.com"
                className="rounded border border-[#D4C8C2] bg-white/80 px-2 py-1 text-xs text-[#242429] focus:border-blue-600 focus:outline-none"
              />
              <input
                type="text"
                value={notepad.reviewDraft.subjectOrPath ?? ''}
                onChange={(e) =>
                  onChange({
                    ...notepad,
                    reviewDraft: { ...notepad.reviewDraft!, subjectOrPath: e.target.value },
                  })
                }
                placeholder="Subject"
                className="rounded border border-[#D4C8C2] bg-white/80 px-2 py-1 text-xs text-[#242429] focus:border-blue-600 focus:outline-none"
              />
            </div>
          )}
          {notepad.reviewDraft.kind === 'workspace_files' && (
            <div className="grid grid-cols-2 gap-1.5">
              <input
                type="text"
                value={notepad.reviewDraft.recipientOrTarget ?? ''}
                onChange={(e) =>
                  onChange({
                    ...notepad,
                    reviewDraft: { ...notepad.reviewDraft!, recipientOrTarget: e.target.value },
                  })
                }
                placeholder="Project directory"
                className="rounded border border-[#D4C8C2] bg-white/80 px-2 py-1 font-mono text-[11px] text-[#242429] focus:border-blue-600 focus:outline-none"
              />
              <input
                type="text"
                value={notepad.reviewDraft.subjectOrPath ?? ''}
                onChange={(e) =>
                  onChange({
                    ...notepad,
                    reviewDraft: { ...notepad.reviewDraft!, subjectOrPath: e.target.value },
                  })
                }
                placeholder="File path"
                className="rounded border border-[#D4C8C2] bg-white/80 px-2 py-1 font-mono text-[11px] text-[#242429] focus:border-blue-600 focus:outline-none"
              />
            </div>
          )}
        </div>
      )}

      {/* Warm Ruled Graph-Paper Content Surface */}
      <div className="notepad-graph-paper scrollbar-notepad flex-1 overflow-y-auto px-5 py-4">
        {editMode ? (
          <textarea
            value={activeTab?.markdownContent ?? ''}
            onChange={(e) => updateActiveMarkdown(e.target.value)}
            placeholder="# Title&#10;## Subtitle&#10;&#10;1. Add a step or click Link UI above..."
            className="h-full w-full resize-none bg-transparent font-mono text-[13px] leading-relaxed text-[#242429] focus:outline-none"
            spellCheck={false}
          />
        ) : (
          <div>{renderMarkdownBlocks(activeTab?.markdownContent ?? '')}</div>
        )}
      </div>

      {/* Review Draft Sticky Action Bar */}
      {notepad.reviewDraft && (
        <div className="flex items-center justify-between gap-2 border-t border-[#DDD2CF] bg-[#EFE8E5] px-4 py-2">
          <span className="truncate text-[11px] text-[#5C5556]">
            {notepad.reviewDraft.actionSummary}
          </span>
          <div className="flex items-center gap-1.5 shrink-0">
            <button
              type="button"
              onClick={() => onDiscardReviewDraft?.(notepad)}
              className="inline-flex items-center gap-1 rounded-md border border-[#CCC0BC] bg-white/80 px-2.5 py-1 text-xs font-medium text-[#5C5556] hover:bg-white hover:text-[#242429] whitespace-nowrap"
            >
              <X className="h-3.5 w-3.5" />
              <span>Discard</span>
            </button>
            <button
              type="button"
              onClick={() => onConfirmReviewDraft?.(notepad)}
              className="inline-flex items-center gap-1 rounded-md bg-blue-600 px-3 py-1 text-xs font-medium text-white hover:bg-blue-500 whitespace-nowrap"
            >
              <Check className="h-3.5 w-3.5" />
              <span>Confirm &amp; Execute</span>
            </button>
          </div>
        </div>
      )}

      {/* Corner Resize Handle */}
      <div
        onMouseDown={startResize}
        className="absolute right-0 bottom-0 h-4 w-4 cursor-nwse-resize"
        title="Resize notepad"
      >
        <svg viewBox="0 0 16 16" className="h-4 w-4 text-[#9C908E]">
          <path d="M11 15L15 11M7 15L15 7" stroke="currentColor" strokeWidth="1.5" />
        </svg>
      </div>
    </div>
  );
}
