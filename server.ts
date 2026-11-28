import 'dotenv/config';
import express from 'express';
import fs from 'fs';
import path from 'path';
import { createServer as createViteServer } from 'vite';
import {
  GoogleGenAI,
  Type,
  type Content,
  type FunctionDeclaration,
  type Part,
  type Schema,
} from '@google/genai';

const PORT = 3000;
const WORKSPACE_ROOT = path.resolve(process.cwd(), 'aether_workspace');
const DEFAULT_GEMINI_MODEL = 'gemini-4-hydrogen';
const ALLOWED_GEMINI_MODELS = new Set([
  'gemini-4-hydrogen',
  'gemini-3.1-flash-lite',
]);

function getGeminiClient(): GoogleGenAI | null {
  const apiKey = process.env.GEMINI_API_KEY?.trim();
  if (!apiKey) return null;
  return new GoogleGenAI({
    apiKey,
    httpOptions: {
      headers: {
        'User-Agent': 'aistudio-build',
      },
    },
  });
}

function mapJsonTypeToGenAiType(rawType: unknown): Type {
  switch (String(rawType ?? '').toLowerCase()) {
    case 'string':
      return Type.STRING;
    case 'number':
      return Type.NUMBER;
    case 'integer':
      return Type.INTEGER;
    case 'boolean':
      return Type.BOOLEAN;
    case 'array':
      return Type.ARRAY;
    case 'object':
    default:
      return Type.OBJECT;
  }
}

function convertSchemaToGenAi(raw: Record<string, unknown> | undefined): Schema {
  const mappedType = mapJsonTypeToGenAiType(raw?.type);
  const schema: Schema = { type: mappedType };

  if (typeof raw?.description === 'string') {
    schema.description = raw.description;
  }
  if (Array.isArray(raw?.enum)) {
    schema.enum = raw.enum.map(String);
  }
  if (mappedType === Type.OBJECT) {
    const rawProps = (raw?.properties ?? {}) as Record<string, Record<string, unknown>>;
    const props: Record<string, Schema> = {};
    for (const [k, v] of Object.entries(rawProps)) {
      props[k] = convertSchemaToGenAi(v);
    }
    if (Object.keys(props).length === 0) {
      props.value = { type: Type.STRING };
    }
    schema.properties = props;
    if (Array.isArray(raw?.required)) {
      schema.required = raw.required.map(String);
    }
  } else if (mappedType === Type.ARRAY) {
    const rawItems = raw?.items as Record<string, unknown> | undefined;
    schema.items = convertSchemaToGenAi(rawItems ?? { type: 'string' });
  }
  return schema;
}

function convertOpenAiToolsToGemini(
  tools: Array<Record<string, unknown>> | undefined
): FunctionDeclaration[] {
  if (!Array.isArray(tools)) return [];
  const declarations: FunctionDeclaration[] = [];
  for (const item of tools) {
    const fn = item?.function as
      | { name?: string; description?: string; parameters?: Record<string, unknown> }
      | undefined;
    if (!fn?.name) continue;
    const declaration: FunctionDeclaration = {
      name: fn.name,
      description: fn.description || fn.name,
    };
    if (fn.parameters) {
      declaration.parameters = convertSchemaToGenAi(fn.parameters);
    }
    declarations.push(declaration);
  }
  return declarations;
}

function assertValidHttpUrl(raw: string): URL {
  let parsed: URL;
  try {
    parsed = new URL(raw);
  } catch {
    throw new Error('Invalid endpoint URL');
  }
  if (parsed.protocol !== 'http:' && parsed.protocol !== 'https:') {
    throw new Error('Only http and https protocols are supported');
  }
  return parsed;
}

function sanitizeRelativePath(raw: string): string {
  const normalized = path.posix.normalize(raw.replace(/\\/g, '/')).replace(/^\/+/, '');
  if (!normalized || normalized === '.' || normalized.startsWith('..') || normalized.includes('/../')) {
    throw new Error(`Unsafe relative path rejected: ${raw}`);
  }
  return normalized;
}

async function startServer() {
  const app = express();
  app.use(express.json({ limit: '20mb' }));

  app.get('/api/health', (_req, res) => {
    res.json({ ok: true, service: 'aethercursor-studio' });
  });

  // Server-side Gemini configuration status (never exposes key material)
  app.get('/api/gemini/status', (_req, res) => {
    const configured = Boolean(process.env.GEMINI_API_KEY?.trim());
    res.json({
      configured,
      audioReady: configured,
      defaultModel: DEFAULT_GEMINI_MODEL,
      models: Array.from(ALLOWED_GEMINI_MODELS),
    });
  });

  // Server-side Gemini Audio Transcription (gemini-3.5-transcribe)
  app.post('/api/gemini/transcribe', async (req, res) => {
    const ai = getGeminiClient();
    if (!ai) {
      res.status(400).json({
        error: 'Gemini transcription requires GEMINI_API_KEY in Settings > Secrets.',
      });
      return;
    }

    try {
      const { audioBase64, mimeType, prompt } = req.body as {
        audioBase64?: string;
        mimeType?: string;
        prompt?: string;
      };
      if (!audioBase64 || typeof audioBase64 !== 'string') {
        res.status(400).json({ error: 'audioBase64 is required.' });
        return;
      }

      const cleanMime = (mimeType || 'audio/webm').split(';')[0].trim() || 'audio/webm';
      const response = await ai.models.generateContent({
        model: 'gemini-3.5-transcribe',
        contents: {
          parts: [
            {
              inlineData: {
                mimeType: cleanMime,
                data: audioBase64,
              },
            },
            {
              text:
                prompt?.trim() ||
                'Transcribe this spoken user command or dictation accurately with clean punctuation and preserve any technical or code terms.',
            },
          ],
        },
      });

      res.json({ text: (response.text ?? '').trim() });
    } catch (err) {
      res.status(502).json({
        error: err instanceof Error ? err.message : 'Gemini transcription failed',
      });
    }
  });

  // Server-side Gemini TTS (gemini-3.8-flash-lite-tts returning audio/wav)
  app.post('/api/gemini/tts', async (req, res) => {
    const ai = getGeminiClient();
    if (!ai) {
      res.status(400).json({
        error: 'Gemini speech synthesis requires GEMINI_API_KEY in Settings > Secrets.',
      });
      return;
    }

    try {
      const { text, voiceName, style } = req.body as {
        text?: string;
        voiceName?: string;
        style?: string;
      };
      const cleanText = String(text ?? '').trim().slice(0, 1200);
      if (!cleanText) {
        res.status(400).json({ error: 'Text input is required.' });
        return;
      }

      const allowedVoices = new Set(['Kore', 'Puck', 'Charon', 'Fenrir', 'Zephyr']);
      const chosenVoice = voiceName && allowedVoices.has(voiceName) ? voiceName : 'Kore';

      const response = await ai.models.generateContent({
        model: 'gemini-3.8-flash-lite-tts',
        contents: [
          {
            role: 'user',
            parts: [
              {
                text: cleanText,
                speechMetadata: {
                  style: style?.trim() || 'Clear, natural, concise desktop assistant',
                },
              } as Part,
            ],
          },
        ],
        config: {
          responseModalities: ['AUDIO'],
          speechConfig: {
            voiceConfig: {
              prebuiltVoiceConfig: { voiceName: chosenVoice },
            },
          },
        },
      });

      const base64Audio =
        response.candidates?.[0]?.content?.parts?.[0]?.inlineData?.data;
      if (!base64Audio) {
        res.status(502).json({ error: 'Gemini TTS returned no audio payload.' });
        return;
      }

      const wavBuffer = Buffer.from(base64Audio, 'base64');
      res.setHeader('Content-Type', 'audio/wav');
      res.send(wavBuffer);
    } catch (err) {
      res.status(502).json({
        error: err instanceof Error ? err.message : 'Gemini TTS failed',
      });
    }
  });

  // Server-side Gemini streaming chat & tool-calling route
  app.post('/api/gemini/chat', async (req, res) => {
    const ai = getGeminiClient();
    if (!ai) {
      res.status(400).json({
        error:
          'Built-in Gemini requires GEMINI_API_KEY in Settings > Secrets. You can also select a Local or Custom API-key provider.',
      });
      return;
    }

    try {
      const { model: requestedModel, messages, tools } = req.body as {
        model?: string;
        messages?: Array<{
          role: string;
          content:
            | string
            | Array<{ type: string; text?: string; image_url?: { url?: string } }>;
        }>;
        tools?: Array<Record<string, unknown>>;
      };

      if (!Array.isArray(messages) || messages.length === 0) {
        res.status(400).json({ error: 'Messages array is required.' });
        return;
      }

      const model =
        requestedModel && ALLOWED_GEMINI_MODELS.has(requestedModel)
          ? requestedModel
          : DEFAULT_GEMINI_MODEL;

      const systemParts: string[] = [];
      const contents: Content[] = [];

      for (const msg of messages) {
        if (msg.role === 'system') {
          if (typeof msg.content === 'string' && msg.content.trim()) {
            systemParts.push(msg.content.trim());
          }
          continue;
        }

        const role = msg.role === 'assistant' ? 'model' : 'user';
        const parts: Part[] = [];

        if (typeof msg.content === 'string') {
          if (msg.content) parts.push({ text: msg.content });
        } else if (Array.isArray(msg.content)) {
          for (const block of msg.content) {
            if (block.type === 'text' && block.text) {
              parts.push({ text: block.text });
            } else if (block.type === 'image_url' && block.image_url?.url) {
              const match = /^data:(image\/[a-zA-Z0-9+.-]+);base64,(.+)$/.exec(
                block.image_url.url
              );
              if (match) {
                parts.push({
                  inlineData: {
                    mimeType: match[1],
                    data: match[2],
                  },
                });
              }
            }
          }
        }

        if (parts.length > 0) {
          contents.push({ role, parts });
        }
      }

      if (contents.length === 0) {
        res.status(400).json({ error: 'At least one user message is required.' });
        return;
      }

      const functionDeclarations = convertOpenAiToolsToGemini(tools);
      const stream = await ai.models.generateContentStream({
        model,
        contents,
        config: {
          ...(systemParts.length > 0 ? { systemInstruction: systemParts.join('\n\n') } : {}),
          ...(functionDeclarations.length > 0
            ? { tools: [{ functionDeclarations }] }
            : {}),
        },
      });

      res.setHeader('Content-Type', 'text/event-stream; charset=utf-8');
      res.setHeader('Cache-Control', 'no-cache');
      res.setHeader('Connection', 'keep-alive');

      const seenCallKeys = new Set<string>();
      for await (const chunk of stream) {
        if (chunk.text) {
          res.write(`data: ${JSON.stringify({ deltaText: chunk.text })}\n\n`);
        }
        const fCalls = chunk.functionCalls ?? [];
        for (const fc of fCalls) {
          if (!fc.name) continue;
          const argsJson = JSON.stringify(fc.args ?? {});
          const callId = fc.id || `gem_${Date.now()}_${seenCallKeys.size}`;
          const dedupKey = fc.id ? fc.id : `${fc.name}:${argsJson}`;
          if (seenCallKeys.has(dedupKey)) continue;
          seenCallKeys.add(dedupKey);
          res.write(
            `data: ${JSON.stringify({
              toolCall: {
                id: callId,
                name: fc.name,
                argumentsJson: argsJson,
              },
            })}\n\n`
          );
        }
      }

      res.write(`data: ${JSON.stringify({ done: true })}\n\n`);
      res.end();
    } catch (err) {
      const msg = err instanceof Error ? err.message : 'Gemini request failed';
      if (!res.headersSent) {
        res.status(502).json({ error: msg });
      } else {
        res.write(`data: ${JSON.stringify({ error: msg })}\n\n`);
        res.end();
      }
    }
  });

  // Fetch /v1/models from any OpenAI-compatible endpoint
  app.post('/api/llm/models', async (req, res) => {
    try {
      const { baseUrl, apiKey, customHeaders } = req.body as {
        baseUrl: string;
        apiKey?: string;
        customHeaders?: Record<string, string>;
      };
      const url = assertValidHttpUrl(`${baseUrl.replace(/\/+$/, '')}/models`);
      const headers: Record<string, string> = {
        Accept: 'application/json',
        ...(customHeaders ?? {}),
      };
      if (apiKey?.trim()) {
        headers.Authorization = `Bearer ${apiKey.trim()}`;
      }

      const upstream = await fetch(url.toString(), {
        method: 'GET',
        headers,
        signal: AbortSignal.timeout(8000),
      });

      if (!upstream.ok) {
        const text = await upstream.text().catch(() => '');
        res.status(upstream.status).json({ error: `Upstream HTTP ${upstream.status}: ${text.slice(0, 240)}` });
        return;
      }

      const json = (await upstream.json()) as { data?: Array<{ id?: string }>; models?: Array<{ name?: string; id?: string }> };
      const fromData = Array.isArray(json.data)
        ? json.data.map((m) => m.id).filter((id): id is string => Boolean(id))
        : [];
      const fromModels = Array.isArray(json.models)
        ? json.models.map((m) => m.id ?? m.name).filter((id): id is string => Boolean(id))
        : [];
      const models = Array.from(new Set([...fromData, ...fromModels]));
      res.json({ models });
    } catch (err) {
      res.status(502).json({ error: err instanceof Error ? err.message : 'Model discovery failed' });
    }
  });

  // Stream /v1/chat/completions SSE proxy
  app.post('/api/llm/chat', async (req, res) => {
    try {
      const { baseUrl, apiKey, customHeaders, payload } = req.body as {
        baseUrl: string;
        apiKey?: string;
        customHeaders?: Record<string, string>;
        payload: Record<string, unknown>;
      };
      const url = assertValidHttpUrl(`${baseUrl.replace(/\/+$/, '')}/chat/completions`);
      const headers: Record<string, string> = {
        'Content-Type': 'application/json',
        Accept: 'text/event-stream',
        ...(customHeaders ?? {}),
      };
      if (apiKey?.trim()) {
        headers.Authorization = `Bearer ${apiKey.trim()}`;
      }

      const upstream = await fetch(url.toString(), {
        method: 'POST',
        headers,
        body: JSON.stringify({ ...payload, stream: true }),
      });

      if (!upstream.ok || !upstream.body) {
        const text = await upstream.text().catch(() => '');
        res.status(upstream.status || 502).json({ error: `Provider HTTP ${upstream.status}: ${text.slice(0, 400)}` });
        return;
      }

      res.setHeader('Content-Type', 'text/event-stream; charset=utf-8');
      res.setHeader('Cache-Control', 'no-cache');
      res.setHeader('Connection', 'keep-alive');

      const reader = upstream.body.getReader();
      while (true) {
        const { done, value } = await reader.read();
        if (done) break;
        if (value) {
          res.write(Buffer.from(value));
        }
      }
      res.end();
    } catch (err) {
      if (!res.headersSent) {
        res.status(502).json({ error: err instanceof Error ? err.message : 'Chat stream failed' });
      } else {
        res.end();
      }
    }
  });

  // OpenAI-compatible Audio Transcription proxy
  app.post('/api/audio/transcriptions', async (req, res) => {
    try {
      const { baseUrl, apiKey, model, audioBase64, mimeType } = req.body as {
        baseUrl: string;
        apiKey?: string;
        model: string;
        audioBase64: string;
        mimeType?: string;
      };
      const url = assertValidHttpUrl(`${baseUrl.replace(/\/+$/, '')}/audio/transcriptions`);
      const bytes = Buffer.from(audioBase64, 'base64');
      const form = new FormData();
      const blob = new Blob([bytes], { type: mimeType || 'audio/webm' });
      form.append('file', blob, mimeType?.includes('wav') ? 'voice.wav' : 'voice.webm');
      form.append('model', model || 'whisper-1');

      const headers: Record<string, string> = {};
      if (apiKey?.trim()) {
        headers.Authorization = `Bearer ${apiKey.trim()}`;
      }

      const upstream = await fetch(url.toString(), {
        method: 'POST',
        headers,
        body: form,
      });
      if (!upstream.ok) {
        const text = await upstream.text().catch(() => '');
        res.status(upstream.status).json({ error: `STT HTTP ${upstream.status}: ${text.slice(0, 240)}` });
        return;
      }
      const data = await upstream.json();
      res.json(data);
    } catch (err) {
      res.status(502).json({ error: err instanceof Error ? err.message : 'Transcription failed' });
    }
  });

  // OpenAI-compatible TTS proxy
  app.post('/api/audio/speech', async (req, res) => {
    try {
      const { baseUrl, apiKey, model, voice, input } = req.body as {
        baseUrl: string;
        apiKey?: string;
        model: string;
        voice: string;
        input: string;
      };
      const url = assertValidHttpUrl(`${baseUrl.replace(/\/+$/, '')}/audio/speech`);
      const headers: Record<string, string> = {
        'Content-Type': 'application/json',
      };
      if (apiKey?.trim()) {
        headers.Authorization = `Bearer ${apiKey.trim()}`;
      }

      const upstream = await fetch(url.toString(), {
        method: 'POST',
        headers,
        body: JSON.stringify({
          model: model || 'tts-1',
          voice: voice || 'alloy',
          input,
          response_format: 'mp3',
        }),
      });

      if (!upstream.ok) {
        const text = await upstream.text().catch(() => '');
        res.status(upstream.status).json({ error: `TTS HTTP ${upstream.status}: ${text.slice(0, 240)}` });
        return;
      }

      const arrayBuffer = await upstream.arrayBuffer();
      res.setHeader('Content-Type', 'audio/mpeg');
      res.send(Buffer.from(arrayBuffer));
    } catch (err) {
      res.status(502).json({ error: err instanceof Error ? err.message : 'TTS failed' });
    }
  });

  // Background web search parser
  app.post('/api/web/search', async (req, res) => {
    try {
      const { query } = req.body as { query: string };
      if (!query?.trim()) {
        res.status(400).json({ error: 'Search query required' });
        return;
      }
      const encoded = encodeURIComponent(query.trim());
      const ddgUrl = `https://html.duckduckgo.com/html/?q=${encoded}`;
      const upstream = await fetch(ddgUrl, {
        headers: {
          'User-Agent': 'Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36',
        },
        signal: AbortSignal.timeout(8000),
      });
      const html = await upstream.text();
      const results: Array<{ title: string; url: string; snippet: string }> = [];
      const linkRegex = /<a[^>]*class="result__a"[^>]*href="([^"]+)"[^>]*>([\s\S]*?)<\/a>/gi;
      const snippetRegex = /<a[^>]*class="result__snippet"[^>]*>([\s\S]*?)<\/a>/gi;
      const stripTags = (s: string) =>
        s.replace(/<[^>]+>/g, '').replace(/&amp;/g, '&').replace(/&quot;/g, '"').replace(/&#x27;/g, "'").replace(/\s+/g, ' ').trim();

      const snippets: string[] = [];
      let sMatch: RegExpExecArray | null;
      while ((sMatch = snippetRegex.exec(html)) !== null) {
        snippets.push(stripTags(sMatch[1]));
      }

      let lMatch: RegExpExecArray | null;
      let idx = 0;
      while ((lMatch = linkRegex.exec(html)) !== null && results.length < 6) {
        const title = stripTags(lMatch[2]);
        if (title) {
          results.push({
            title,
            url: lMatch[1],
            snippet: snippets[idx] ?? '',
          });
        }
        idx++;
      }

      res.json({ query, results });
    } catch (err) {
      res.status(502).json({ error: err instanceof Error ? err.message : 'Web search failed' });
    }
  });

  // Safe workspace file creation & inspection for browser preview
  app.get('/api/workspace/files', (_req, res) => {
    try {
      if (!fs.existsSync(WORKSPACE_ROOT)) {
        res.json({ files: [] });
        return;
      }
      const collected: Array<{ path: string; size: number; content: string }> = [];
      const walk = (dir: string) => {
        for (const entry of fs.readdirSync(dir, { withFileTypes: true })) {
          const full = path.join(dir, entry.name);
          if (entry.isDirectory()) {
            walk(full);
          } else {
            const rel = path.relative(WORKSPACE_ROOT, full).replace(/\\/g, '/');
            const content = fs.readFileSync(full, 'utf8');
            collected.push({ path: rel, size: content.length, content });
          }
        }
      };
      walk(WORKSPACE_ROOT);
      res.json({ files: collected });
    } catch (err) {
      res.status(500).json({ error: err instanceof Error ? err.message : 'Workspace read failed' });
    }
  });

  app.post('/api/workspace/files', (req, res) => {
    try {
      const { projectDir, files, confirmedOverwrite } = req.body as {
        projectDir: string;
        files: Array<{ path: string; content: string }>;
        confirmedOverwrite?: boolean;
      };
      const safeProject = sanitizeRelativePath(projectDir);
      const targetDir = path.join(WORKSPACE_ROOT, safeProject);

      const existing: string[] = [];
      for (const f of files) {
        const safeRel = sanitizeRelativePath(f.path);
        const full = path.join(targetDir, safeRel);
        if (fs.existsSync(full)) {
          existing.push(`${safeProject}/${safeRel}`);
        }
      }

      if (existing.length > 0 && !confirmedOverwrite) {
        res.status(409).json({
          requiresApproval: true,
          existing,
          message: `Overwrite existing file(s): ${existing.join(', ')}`,
        });
        return;
      }

      fs.mkdirSync(targetDir, { recursive: true });
      const written: string[] = [];
      for (const f of files) {
        const safeRel = sanitizeRelativePath(f.path);
        const full = path.join(targetDir, safeRel);
        fs.mkdirSync(path.dirname(full), { recursive: true });
        fs.writeFileSync(full, f.content, 'utf8');
        written.push(`${safeProject}/${safeRel}`);
      }

      res.json({ ok: true, projectDir: safeProject, written });
    } catch (err) {
      res.status(400).json({ error: err instanceof Error ? err.message : 'File write failed' });
    }
  });

  if (process.env.NODE_ENV !== 'production') {
    const vite = await createViteServer({
      server: { middlewareMode: true },
      appType: 'spa',
    });
    app.use(vite.middlewares);
  } else {
    const distDir = path.resolve(process.cwd(), 'dist');
    app.use(express.static(distDir));
    app.get('*', (_req, res) => {
      res.sendFile(path.join(distDir, 'index.html'));
    });
  }

  app.listen(PORT, '0.0.0.0', () => {
    console.log(`AetherCursor Studio server listening on http://localhost:${PORT}`);
  });
}

startServer();
