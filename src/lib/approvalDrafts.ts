import type {
  EditableApprovalKind,
  NotepadDocument,
  NotepadReviewDraft,
} from '../types';

export interface ExtractedApprovalDraft {
  editableKind: EditableApprovalKind;
  draftFields: Record<string, string>;
}

export function extractEditableApprovalDraft(
  toolName: string,
  argsJson: string
): ExtractedApprovalDraft {
  let parsed: Record<string, unknown> = {};
  try {
    parsed = JSON.parse(argsJson || '{}') as Record<string, unknown>;
  } catch {
    parsed = {};
  }

  if (toolName === 'gmail_action') {
    return {
      editableKind: 'email',
      draftFields: {
        to: String(parsed.to ?? ''),
        subject: String(parsed.subject ?? ''),
        body: String(parsed.body ?? ''),
      },
    };
  }

  if (toolName === 'create_files_or_code') {
    const files = Array.isArray(parsed.files)
      ? (parsed.files as Array<{ path?: string; content?: string }>)
      : [];
    const primary = files[0];
    return {
      editableKind: 'workspace_files',
      draftFields: {
        project_dir: String(parsed.project_dir ?? 'aether-project'),
        primary_path: String(primary?.path ?? 'notes.md'),
        primary_content: String(primary?.content ?? ''),
      },
    };
  }

  return {
    editableKind: 'parameters',
    draftFields: {
      target_name: String(parsed.target_name ?? parsed.app_name ?? parsed.text ?? ''),
      argsJson: JSON.stringify(parsed, null, 2),
    },
  };
}

export function serializeEditedApprovalArgs(
  toolName: string,
  originalArgsJson: string,
  editableKind: EditableApprovalKind | undefined,
  draftFields: Record<string, string> | undefined
): string {
  if (!editableKind || !draftFields) return originalArgsJson;

  let base: Record<string, unknown> = {};
  try {
    base = JSON.parse(originalArgsJson || '{}') as Record<string, unknown>;
  } catch {
    base = {};
  }

  if (editableKind === 'email' || toolName === 'gmail_action') {
    return JSON.stringify({
      ...base,
      to: draftFields.to ?? base.to ?? '',
      subject: draftFields.subject ?? base.subject ?? '',
      body: draftFields.body ?? base.body ?? '',
    });
  }

  if (editableKind === 'workspace_files' || toolName === 'create_files_or_code') {
    const existingFiles = Array.isArray(base.files)
      ? ([...base.files] as Array<{ path: string; content: string }>)
      : [];
    const primaryPath = draftFields.primary_path?.trim();
    const primaryContent = draftFields.primary_content ?? '';
    if (primaryPath) {
      if (existingFiles.length > 0) {
        existingFiles[0] = { path: primaryPath, content: primaryContent };
      } else {
        existingFiles.push({ path: primaryPath, content: primaryContent });
      }
    }
    return JSON.stringify({
      ...base,
      project_dir: draftFields.project_dir ?? base.project_dir ?? 'aether-project',
      files: existingFiles,
    });
  }

  if (typeof draftFields.argsJson === 'string' && draftFields.argsJson.trim()) {
    try {
      const customParsed = JSON.parse(draftFields.argsJson) as Record<string, unknown>;
      if (typeof draftFields.target_name === 'string' && draftFields.target_name.trim()) {
        if ('target_name' in customParsed) customParsed.target_name = draftFields.target_name;
        else if ('app_name' in customParsed) customParsed.app_name = draftFields.target_name;
        else if ('text' in customParsed) customParsed.text = draftFields.target_name;
      }
      return JSON.stringify(customParsed);
    } catch {
      // Fallback cleanly to base merge
    }
  }

  return JSON.stringify(base);
}

export function buildNotepadReviewContent(params: {
  approvalId: string;
  toolName: string;
  reason: string;
  editableKind: EditableApprovalKind;
  draftFields: Record<string, string>;
}): {
  title: string;
  tabTitle: string;
  markdownContent: string;
  reviewDraft: NotepadReviewDraft;
} {
  const { approvalId, toolName, reason, editableKind, draftFields } = params;

  if (editableKind === 'email') {
    const to = draftFields.to ?? '';
    const subject = draftFields.subject ?? 'Message from HeyClicky';
    const body = draftFields.body ?? '';
    return {
      title: 'Review Email Draft',
      tabTitle: subject.slice(0, 28) || 'Email Draft',
      markdownContent: body,
      reviewDraft: {
        approvalId,
        kind: 'email',
        toolName,
        actionSummary: reason,
        recipientOrTarget: to,
        subjectOrPath: subject,
      },
    };
  }

  if (editableKind === 'workspace_files') {
    const projectDir = draftFields.project_dir ?? 'aether-project';
    const filePath = draftFields.primary_path ?? 'notes.md';
    const content = draftFields.primary_content ?? '';
    return {
      title: `Review File: ${filePath}`,
      tabTitle: filePath.slice(0, 28),
      markdownContent: content,
      reviewDraft: {
        approvalId,
        kind: 'workspace_files',
        toolName,
        actionSummary: reason,
        recipientOrTarget: projectDir,
        subjectOrPath: filePath,
      },
    };
  }

  return {
    title: 'Review Action Parameters',
    tabTitle: toolName,
    markdownContent: draftFields.argsJson ?? '{}',
    reviewDraft: {
      approvalId,
      kind: 'parameters',
      toolName,
      actionSummary: reason,
      recipientOrTarget: draftFields.target_name ?? '',
    },
  };
}

export function extractFieldsFromReviewNotepad(
  notepad: NotepadDocument
): Record<string, string> {
  const activeTab =
    notepad.tabs.find((t) => t.id === notepad.activeTabId) ?? notepad.tabs[0];
  const content = activeTab?.markdownContent ?? '';
  const draft = notepad.reviewDraft;
  if (!draft) return {};

  if (draft.kind === 'email') {
    return {
      to: draft.recipientOrTarget ?? '',
      subject: draft.subjectOrPath ?? '',
      body: content,
    };
  }

  if (draft.kind === 'workspace_files') {
    return {
      project_dir: draft.recipientOrTarget ?? 'aether-project',
      primary_path: draft.subjectOrPath ?? 'notes.md',
      primary_content: content,
    };
  }

  return {
    target_name: draft.recipientOrTarget ?? '',
    argsJson: content,
  };
}
