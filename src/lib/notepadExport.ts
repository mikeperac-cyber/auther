import { invokeTauri, isTauriRuntime } from './runtimeBridge';

export interface ExportMarkdownResult {
  cancelled?: boolean;
  filename: string;
  locationLabel: string;
}

export function buildMarkdownFilename(title?: string): string {
  const slug = (title || 'aether-note')
    .trim()
    .toLowerCase()
    .replace(/[^a-z0-9_-]+/g, '-')
    .replace(/^-+|-+$/g, '');
  return `${slug || 'aether-note'}.md`;
}

type SaveFilePickerWindow = Window & {
  showSaveFilePicker?: (options?: {
    suggestedName?: string;
    types?: Array<{ description: string; accept: Record<string, string[]> }>;
  }) => Promise<{
    name: string;
    createWritable: () => Promise<{
      write: (data: string) => Promise<void>;
      close: () => Promise<void>;
    }>;
  }>;
};

export async function exportMarkdownToLocalFs(
  title: string | undefined,
  markdownContent: string
): Promise<ExportMarkdownResult> {
  const filename = buildMarkdownFilename(title);

  // 1. Native Tauri desktop runtime: write directly to ~/Desktop/AetherWorkspace/notes/<filename>
  if (isTauriRuntime()) {
    const savedPath = await invokeTauri<string>('export_notepad_markdown', {
      filename,
      content: markdownContent,
    });
    return { filename, locationLabel: savedPath };
  }

  // 2. Browser File System Access API (writes directly to user-chosen local path)
  const win = window as SaveFilePickerWindow;
  if (typeof win.showSaveFilePicker === 'function') {
    try {
      const handle = await win.showSaveFilePicker({
        suggestedName: filename,
        types: [
          {
            description: 'Markdown Document',
            accept: { 'text/markdown': ['.md'] },
          },
        ],
      });
      const writable = await handle.createWritable();
      await writable.write(markdownContent);
      await writable.close();
      return {
        filename: handle.name || filename,
        locationLabel: `Local file "${handle.name || filename}"`,
      };
    } catch (err) {
      const name = (err as { name?: string })?.name;
      if (name === 'AbortError') {
        return { cancelled: true, filename, locationLabel: '' };
      }
      // SecurityError inside cross-origin iframe -> fall through to workspace FS + download
    }
  }

  // 3. Express local workspace disk write + browser download fallback
  const resp = await fetch('/api/workspace/files', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({
      projectDir: 'notes',
      files: [{ path: filename, content: markdownContent }],
      confirmedOverwrite: true,
    }),
  });

  if (!resp.ok) {
    const json = (await resp.json().catch(() => ({}))) as { error?: string };
    throw new Error(json.error || `Export failed (HTTP ${resp.status})`);
  }

  // Also trigger standard browser file download so user gets a local copy in Downloads
  try {
    const blob = new Blob([markdownContent], { type: 'text/markdown;charset=utf-8' });
    const url = URL.createObjectURL(blob);
    const a = document.createElement('a');
    a.href = url;
    a.download = filename;
    a.click();
    URL.revokeObjectURL(url);
  } catch {
    // Non-fatal if download trigger is suppressed
  }

  return {
    filename,
    locationLabel: `aether_workspace/notes/${filename}`,
  };
}
