import { initializeApp, getApps } from 'firebase/app';
import {
  getAuth,
  GoogleAuthProvider,
  onAuthStateChanged,
  signInWithPopup,
  type User,
} from 'firebase/auth';
import firebaseConfig from '../../firebase-applet-config.json';
import type { GmailMessageSummary } from '../types';

export const GMAIL_SCOPES = [
  'https://www.googleapis.com/auth/gmail.readonly',
  'https://www.googleapis.com/auth/gmail.compose',
];

const app = getApps().length > 0 ? getApps()[0] : initializeApp(firebaseConfig);
const auth = getAuth(app);

const provider = new GoogleAuthProvider();
for (const scope of GMAIL_SCOPES) {
  provider.addScope(scope);
}

// In-memory token cache only (never persisted to localStorage/sessionStorage)
let isSigningIn = false;
let cachedAccessToken: string | null = null;

export function initGmailAuth(
  onAuthSuccess?: (user: User, token: string) => void,
  onAuthFailure?: () => void
) {
  return onAuthStateChanged(auth, (user) => {
    if (user && cachedAccessToken) {
      onAuthSuccess?.(user, cachedAccessToken);
    } else if (!isSigningIn) {
      if (!user) cachedAccessToken = null;
      onAuthFailure?.();
    }
  });
}

export async function signInWithGmail(): Promise<{ user: User; accessToken: string }> {
  isSigningIn = true;
  try {
    const result = await signInWithPopup(auth, provider);
    const credential = GoogleAuthProvider.credentialFromResult(result);
    if (!credential?.accessToken) {
      throw new Error('Google OAuth access token was not returned.');
    }
    cachedAccessToken = credential.accessToken;
    return { user: result.user, accessToken: cachedAccessToken };
  } finally {
    isSigningIn = false;
  }
}

export async function signOutGmail(): Promise<void> {
  cachedAccessToken = null;
  await auth.signOut();
}

export function getGmailAccessToken(): string | null {
  return cachedAccessToken;
}

export async function listRecentGmailMessages(
  maxResults = 5,
  query = ''
): Promise<GmailMessageSummary[]> {
  const token = cachedAccessToken;
  if (!token) {
    throw new Error('Gmail is not connected. Sign in with Google first.');
  }

  const params = new URLSearchParams({ maxResults: String(maxResults) });
  if (query.trim()) params.set('q', query.trim());

  const listResp = await fetch(
    `https://gmail.googleapis.com/gmail/v1/users/me/messages?${params.toString()}`,
    { headers: { Authorization: `Bearer ${token}` } }
  );
  if (!listResp.ok) {
    throw new Error(`Gmail list error HTTP ${listResp.status}`);
  }
  const listJson = (await listResp.json()) as {
    messages?: Array<{ id: string }>;
  };
  const ids = (listJson.messages ?? []).slice(0, maxResults);

  const detailed = await Promise.all(
    ids.map(async (m): Promise<GmailMessageSummary> => {
      const msgResp = await fetch(
        `https://gmail.googleapis.com/gmail/v1/users/me/messages/${m.id}?format=metadata&metadataHeaders=Subject&metadataHeaders=From`,
        { headers: { Authorization: `Bearer ${token}` } }
      );
      if (!msgResp.ok) {
        return { id: m.id, subject: '(Message)', from: '', snippet: '' };
      }
      const msgJson = (await msgResp.json()) as {
        snippet?: string;
        payload?: { headers?: Array<{ name: string; value: string }> };
      };
      const headers = msgJson.payload?.headers ?? [];
      const subject =
        headers.find((h) => h.name.toLowerCase() === 'subject')?.value ?? '(No subject)';
      const from =
        headers.find((h) => h.name.toLowerCase() === 'from')?.value ?? 'Unknown';
      return {
        id: m.id,
        subject,
        from,
        snippet: msgJson.snippet ?? '',
      };
    })
  );
  return detailed;
}

function encodeBase64Url(str: string): string {
  const bytes = new TextEncoder().encode(str);
  let binary = '';
  for (let i = 0; i < bytes.length; i++) binary += String.fromCharCode(bytes[i]);
  return btoa(binary).replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/, '');
}

export async function createOrSendGmail(params: {
  mode: 'draft' | 'send';
  to: string;
  subject: string;
  body: string;
}): Promise<{ id: string; mode: 'draft' | 'send' }> {
  const token = cachedAccessToken;
  if (!token) {
    throw new Error('Gmail is not connected. Sign in with Google first.');
  }
  const rawMime = [
    `To: ${params.to}`,
    `Subject: ${params.subject}`,
    'Content-Type: text/plain; charset="UTF-8"',
    '',
    params.body,
  ].join('\r\n');
  const raw = encodeBase64Url(rawMime);

  const endpoint =
    params.mode === 'send'
      ? 'https://gmail.googleapis.com/gmail/v1/users/me/messages/send'
      : 'https://gmail.googleapis.com/gmail/v1/users/me/drafts';

  const payload =
    params.mode === 'send' ? { raw } : { message: { raw } };

  const resp = await fetch(endpoint, {
    method: 'POST',
    headers: {
      Authorization: `Bearer ${token}`,
      'Content-Type': 'application/json',
    },
    body: JSON.stringify(payload),
  });
  if (!resp.ok) {
    const text = await resp.text().catch(() => '');
    throw new Error(`Gmail ${params.mode} failed (HTTP ${resp.status}): ${text.slice(0, 160)}`);
  }
  const json = (await resp.json()) as { id?: string };
  return { id: json.id ?? 'ok', mode: params.mode };
}
