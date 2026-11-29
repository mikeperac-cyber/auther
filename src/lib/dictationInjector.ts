/**
 * Focused input detection and safe text injection for HeyClicky's one-key dictation (Alt+D).
 * Handles React-controlled <input>/<textarea> elements, contentEditable regions, and graceful fallbacks.
 */

export interface DictationTargetInfo {
  element: HTMLElement | null;
  label: string;
}

export interface DictationInjectionResult {
  ok: boolean;
  insertedText: string;
  targetLabel: string;
  method: 'dom_input' | 'content_editable' | 'clipboard_fallback';
}

export function isEditableElement(el: EventTarget | null): el is HTMLElement {
  if (!el || typeof HTMLElement === 'undefined' || !(el instanceof HTMLElement)) {
    return false;
  }
  if (el.isContentEditable) return true;
  if (el instanceof HTMLTextAreaElement) {
    return !el.disabled && !el.readOnly;
  }
  if (el instanceof HTMLInputElement) {
    const nonTextTypes = new Set([
      'button',
      'checkbox',
      'color',
      'file',
      'hidden',
      'image',
      'radio',
      'range',
      'reset',
      'submit',
    ]);
    return !el.disabled && !el.readOnly && !nonTextTypes.has((el.type || 'text').toLowerCase());
  }
  return false;
}

export function describeEditableTarget(el: HTMLElement | null): string {
  if (!el) return 'Active Workspace';
  const aria = el.getAttribute('aria-label')?.trim();
  if (aria) return aria.slice(0, 32);
  const placeholder = el.getAttribute('placeholder')?.trim();
  if (placeholder) return placeholder.slice(0, 32);
  if (el.dataset?.dictationLabel) return el.dataset.dictationLabel.slice(0, 32);
  if (el instanceof HTMLTextAreaElement) return 'Text Editor';
  if (el instanceof HTMLInputElement) return 'Input Field';
  if (el.isContentEditable) return 'Rich Text Field';
  return 'Focused Field';
}

/**
 * Normalizes spacing and punctuation for spoken dictation while respecting existing cursor context.
 */
export function cleanDictationTranscript(
  raw: string,
  precedingChar = ''
): string {
  let cleaned = raw
    .replace(/\s+/g, ' ')
    .replace(/\s+([,.;!?])/g, '$1')
    .replace(/\(\s+/g, '(')
    .replace(/\s+\)/g, ')')
    .trim();

  if (!cleaned) return '';

  const needsLeadingSpace =
    precedingChar.length > 0 && !/[\s(\[{'"/-]$/.test(precedingChar);
  const atSentenceStart =
    precedingChar.length === 0 || /[.!?\n]\s*$/.test(precedingChar);

  if (atSentenceStart && /^[a-z]/.test(cleaned)) {
    cleaned = cleaned.charAt(0).toUpperCase() + cleaned.slice(1);
  }

  return `${needsLeadingSpace ? ' ' : ''}${cleaned}`;
}

export function injectTextIntoEditableElement(
  el: HTMLElement | null,
  rawTranscript: string
): DictationInjectionResult {
  const targetLabel = describeEditableTarget(el);
  if (!el) {
    return {
      ok: false,
      insertedText: cleanDictationTranscript(rawTranscript),
      targetLabel,
      method: 'clipboard_fallback',
    };
  }

  if (el instanceof HTMLInputElement || el instanceof HTMLTextAreaElement) {
    const current = el.value ?? '';
    const start = el.selectionStart ?? current.length;
    const end = el.selectionEnd ?? current.length;
    const before = current.slice(0, start);
    const after = current.slice(end);
    const precedingChar = before.slice(-1);
    const insertion = cleanDictationTranscript(rawTranscript, precedingChar);
    if (!insertion) {
      return { ok: false, insertedText: '', targetLabel, method: 'dom_input' };
    }

    const nextValue = `${before}${insertion}${after}`;
    const proto =
      el instanceof HTMLTextAreaElement
        ? HTMLTextAreaElement.prototype
        : HTMLInputElement.prototype;
    const nativeSetter = Object.getOwnPropertyDescriptor(proto, 'value')?.set;

    if (nativeSetter) {
      nativeSetter.call(el, nextValue);
    } else {
      el.value = nextValue;
    }

    el.focus();
    const caretPos = start + insertion.length;
    if (typeof el.setSelectionRange === 'function') {
      try {
        el.setSelectionRange(caretPos, caretPos);
      } catch {
        // Input type may disallow selection range
      }
    }

    el.dispatchEvent(new Event('input', { bubbles: true }));
    el.dispatchEvent(new Event('change', { bubbles: true }));

    return {
      ok: true,
      insertedText: insertion.trim(),
      targetLabel,
      method: 'dom_input',
    };
  }

  if (el.isContentEditable) {
    el.focus();
    const existing = el.textContent ?? '';
    const insertion = cleanDictationTranscript(rawTranscript, existing.slice(-1));
    if (!insertion) {
      return { ok: false, insertedText: '', targetLabel, method: 'content_editable' };
    }
    el.textContent = `${existing}${insertion}`;
    el.dispatchEvent(new Event('input', { bubbles: true }));
    return {
      ok: true,
      insertedText: insertion.trim(),
      targetLabel,
      method: 'content_editable',
    };
  }

  return {
    ok: false,
    insertedText: cleanDictationTranscript(rawTranscript),
    targetLabel,
    method: 'clipboard_fallback',
  };
}
