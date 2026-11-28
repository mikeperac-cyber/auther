import { useEffect, useState } from 'react';
import { AlertTriangle, Check, FileEdit, X } from 'lucide-react';
import type { ApprovalRequest } from '../types';
import {
  extractEditableApprovalDraft,
  serializeEditedApprovalArgs,
} from '../lib/approvalDrafts';

interface ActionApprovalToastProps {
  request: ApprovalRequest | null;
}

export function ActionApprovalToast({ request }: ActionApprovalToastProps) {
  const [fields, setFields] = useState<Record<string, string>>({});

  useEffect(() => {
    if (!request) {
      setFields({});
      return;
    }
    const extracted =
      request.editableKind && request.draftFields
        ? request.draftFields
        : extractEditableApprovalDraft(request.toolName, request.argsJson).draftFields;
    setFields(extracted);
  }, [request]);

  useEffect(() => {
    if (!request) return;
    const extracted =
      request.editableKind ??
      extractEditableApprovalDraft(request.toolName, request.argsJson).editableKind;

    const onKey = (e: KeyboardEvent) => {
      if (e.key === 'Escape') {
        e.preventDefault();
        request.resolve({ approved: false });
        return;
      }
      const target = e.target as HTMLElement | null;
      const inEditableField =
        target?.tagName === 'TEXTAREA' || target?.tagName === 'INPUT';
      if (
        (e.key === 'Enter' && (e.metaKey || e.ctrlKey || !inEditableField))
      ) {
        e.preventDefault();
        const editedArgsJson = serializeEditedApprovalArgs(
          request.toolName,
          request.argsJson,
          extracted,
          fields
        );
        request.resolve({ approved: true, editedArgsJson });
      }
    };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, [fields, request]);

  if (!request) return null;

  const editableKind =
    request.editableKind ??
    extractEditableApprovalDraft(request.toolName, request.argsJson).editableKind;

  const handleApprove = () => {
    const editedArgsJson = serializeEditedApprovalArgs(
      request.toolName,
      request.argsJson,
      editableKind,
      fields
    );
    request.resolve({ approved: true, editedArgsJson });
  };

  const heading =
    editableKind === 'email'
      ? 'Review & Edit Email'
      : request.isOverwrite
      ? 'Confirm File Write'
      : 'Review Action';

  return (
    <div className="fixed top-16 right-6 z-50 w-[min(430px,92vw)] rounded-xl border border-amber-500/40 bg-slate-900/95 p-4 text-slate-100 shadow-2xl backdrop-blur-xl">
      <div className="flex items-start gap-3">
        <div className="mt-0.5 rounded-lg bg-amber-500/15 p-2 text-amber-400 shrink-0">
          <AlertTriangle className="h-4 w-4" />
        </div>
        <div className="min-w-0 flex-1">
          <h4 className="font-display text-sm font-semibold text-white">
            {heading}
          </h4>
          <p className="mt-0.5 text-xs leading-relaxed text-slate-300">
            {request.reason}
          </p>

          {request.targetPoint && (
            <p className="mt-1 font-mono text-[11px] text-slate-400 tabular-nums">
              Target ({Math.round(request.targetPoint.x)}, {Math.round(request.targetPoint.y)})
            </p>
          )}

          {/* Inline Editable Preview Fields */}
          <div className="mt-3 space-y-2 border-t border-slate-800 pt-2.5">
            {editableKind === 'email' && (
              <>
                <label className="block">
                  <span className="text-[11px] font-medium text-slate-400">To</span>
                  <input
                    type="text"
                    value={fields.to ?? ''}
                    onChange={(e) => setFields((p) => ({ ...p, to: e.target.value }))}
                    placeholder="recipient@example.com"
                    className="mt-1 w-full rounded-lg border border-slate-700 bg-slate-950 px-2.5 py-1.5 text-xs text-white focus:border-blue-500 focus:outline-none"
                  />
                </label>
                <label className="block">
                  <span className="text-[11px] font-medium text-slate-400">Subject</span>
                  <input
                    type="text"
                    value={fields.subject ?? ''}
                    onChange={(e) => setFields((p) => ({ ...p, subject: e.target.value }))}
                    className="mt-1 w-full rounded-lg border border-slate-700 bg-slate-950 px-2.5 py-1.5 text-xs text-white focus:border-blue-500 focus:outline-none"
                  />
                </label>
                <label className="block">
                  <span className="text-[11px] font-medium text-slate-400">Body</span>
                  <textarea
                    rows={4}
                    value={fields.body ?? ''}
                    onChange={(e) => setFields((p) => ({ ...p, body: e.target.value }))}
                    className="mt-1 w-full resize-y rounded-lg border border-slate-700 bg-slate-950 px-2.5 py-1.5 text-xs leading-relaxed text-white focus:border-blue-500 focus:outline-none"
                  />
                </label>
              </>
            )}

            {editableKind === 'workspace_files' && (
              <>
                <div className="grid grid-cols-2 gap-2">
                  <label className="block">
                    <span className="text-[11px] font-medium text-slate-400">Directory</span>
                    <input
                      type="text"
                      value={fields.project_dir ?? ''}
                      onChange={(e) => setFields((p) => ({ ...p, project_dir: e.target.value }))}
                      className="mt-1 w-full rounded-lg border border-slate-700 bg-slate-950 px-2 py-1 font-mono text-[11px] text-white focus:border-blue-500 focus:outline-none"
                    />
                  </label>
                  <label className="block">
                    <span className="text-[11px] font-medium text-slate-400">Primary File</span>
                    <input
                      type="text"
                      value={fields.primary_path ?? ''}
                      onChange={(e) => setFields((p) => ({ ...p, primary_path: e.target.value }))}
                      className="mt-1 w-full rounded-lg border border-slate-700 bg-slate-950 px-2 py-1 font-mono text-[11px] text-white focus:border-blue-500 focus:outline-none"
                    />
                  </label>
                </div>
                <label className="block">
                  <span className="text-[11px] font-medium text-slate-400">Content</span>
                  <textarea
                    rows={3}
                    value={fields.primary_content ?? ''}
                    onChange={(e) => setFields((p) => ({ ...p, primary_content: e.target.value }))}
                    className="mt-1 w-full resize-y rounded-lg border border-slate-700 bg-slate-950 px-2.5 py-1.5 font-mono text-[11px] text-white focus:border-blue-500 focus:outline-none"
                  />
                </label>
              </>
            )}

            {editableKind === 'parameters' && (
              <label className="block">
                <span className="text-[11px] font-medium text-slate-400">Action Parameters (JSON)</span>
                <textarea
                  rows={3}
                  value={fields.argsJson ?? request.argsJson}
                  onChange={(e) => setFields((p) => ({ ...p, argsJson: e.target.value }))}
                  className="mt-1 w-full resize-y rounded-lg border border-slate-700 bg-slate-950 px-2.5 py-1.5 font-mono text-[11px] text-white focus:border-blue-500 focus:outline-none"
                />
              </label>
            )}
          </div>

          <div className="mt-3 flex flex-wrap items-center gap-2">
            <button
              type="button"
              onClick={handleApprove}
              className="inline-flex items-center gap-1.5 rounded-lg bg-blue-600 px-3 py-1.5 text-xs font-medium text-white transition-colors hover:bg-blue-500 whitespace-nowrap shrink-0"
            >
              <Check className="h-3.5 w-3.5" />
              <span>Approve &amp; Run</span>
            </button>
            {request.onSendToNotepad && (
              <button
                type="button"
                onClick={() => request.onSendToNotepad?.(fields)}
                className="inline-flex items-center gap-1.5 rounded-lg border border-slate-700 bg-slate-800 px-2.5 py-1.5 text-xs font-medium text-slate-200 transition-colors hover:bg-slate-700 whitespace-nowrap shrink-0"
              >
                <FileEdit className="h-3.5 w-3.5 text-amber-300" />
                <span>Edit in Notepad</span>
              </button>
            )}
            <button
              type="button"
              onClick={() => request.resolve({ approved: false })}
              className="inline-flex items-center gap-1.5 rounded-lg border border-slate-700 bg-slate-800 px-2.5 py-1.5 text-xs font-medium text-slate-200 transition-colors hover:bg-slate-700 whitespace-nowrap shrink-0"
            >
              <X className="h-3.5 w-3.5" />
              <span>Cancel</span>
            </button>
          </div>
        </div>
      </div>
    </div>
  );
}

