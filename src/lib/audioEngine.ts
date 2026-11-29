import type { AudioConfig } from '../types';
import { invokeTauri, isTauriRuntime } from './runtimeBridge';

let currentAudioCtx: AudioContext | null = null;
let currentAudioElement: HTMLAudioElement | null = null;
let currentSpeechCleanup: (() => void) | null = null;

function getAudioContext(): AudioContext | null {
  if (typeof window === 'undefined') return null;
  if (!currentAudioCtx) {
    const Ctor =
      window.AudioContext ||
      (window as unknown as { webkitAudioContext?: typeof AudioContext }).webkitAudioContext;
    if (Ctor) {
      currentAudioCtx = new Ctor();
    }
  }
  if (currentAudioCtx && currentAudioCtx.state === 'suspended') {
    void currentAudioCtx.resume();
  }
  return currentAudioCtx;
}

function playToneSequence(
  tones: Array<{ freq: number; start: number; dur: number; peak?: number; type?: OscillatorType }>
): void {
  try {
    const ctx = getAudioContext();
    if (!ctx) return;
    const now = ctx.currentTime;
    for (const t of tones) {
      const osc = ctx.createOscillator();
      const gain = ctx.createGain();
      osc.type = t.type ?? 'sine';
      osc.frequency.setValueAtTime(t.freq, now + t.start);
      gain.gain.setValueAtTime(0.001, now + t.start);
      gain.gain.exponentialRampToValueAtTime(t.peak ?? 0.075, now + t.start + 0.015);
      gain.gain.exponentialRampToValueAtTime(0.0001, now + t.start + t.dur);
      osc.connect(gain);
      gain.connect(ctx.destination);
      osc.start(now + t.start);
      osc.stop(now + t.start + t.dur + 0.02);
    }
  } catch {
    // Audio playback blocked or unavailable in headless env
  }
}

/**
 * Crisp two-tone WebAudio activation chime played immediately on Alt+Space wake.
 */
export function playActivationChime(): void {
  playToneSequence([
    { freq: 587.33, start: 0, dur: 0.09, peak: 0.08 },
    { freq: 880.0, start: 0.065, dur: 0.14, peak: 0.08 },
  ]);
}

/**
 * Tactile shutter-click chime played when hold-to-talk grabs an instant screen snapshot.
 */
export function playCaptureShutterChime(): void {
  playToneSequence([
    { freq: 1046.5, start: 0, dur: 0.045, peak: 0.06, type: 'triangle' },
    { freq: 1318.5, start: 0.035, dur: 0.06, peak: 0.045, type: 'sine' },
  ]);
}

/**
 * Subtle warm confirmation ping played when voice dictation inserts text into an input.
 */
export function playDictationChime(): void {
  playToneSequence([
    { freq: 659.25, start: 0, dur: 0.07, peak: 0.06 },
    { freq: 987.77, start: 0.055, dur: 0.11, peak: 0.065 },
  ]);
}

let speechRun = 0; // bumped on stop so a queued multi-chunk reply doesn't resume

/** Groups sentences into ≤ ~200 char chunks (max 4) so the first one can start playing quickly. */
export function splitForTts(text: string): string[] {
  const sentences = text.match(/[^.!?\n]+[.!?]*\s*/g) ?? [text];
  const chunks: string[] = [];
  for (const s of sentences) {
    const last = chunks.length - 1;
    if (last >= 0 && (chunks[last].length + s.length < 200 || chunks.length >= 4)) chunks[last] += s;
    else chunks.push(s);
  }
  return chunks.map((c) => c.trim()).filter(Boolean);
}

export interface SpeechStream {
  push: (text: string) => void;
  /** Resolves true if natural audio played (or was stopped by the user); false means "speak it with the system voice". */
  end: () => Promise<boolean>;
}

/** Natural voice via Rust (Gemini TTS). Text can arrive while the model is still streaming; each finished sentence group is fetched at once and played in order. */
export function createSpeechStream(config: AudioConfig, callbacks?: SpeakTextCallbacks): SpeechStream {
  stopAllSpeech();
  const run = speechRun;
  const queue: Promise<string | null>[] = [];
  let buf = '';
  let sent = 0;
  let ended = false;
  let wake: (() => void) | null = null;

  const enqueue = (text: string) => {
    if (!text.trim() || sent > 1200) return;
    sent += text.length;
    queue.push(invokeTauri<string | null>('speak_tts', { profileId: 'audio:tts', text: text.trim(), audioConfig: config }).catch(() => null));
    wake?.();
  };
  const cut = (final: boolean) => {
    for (;;) {
      const min = queue.length === 0 ? 24 : 160; // short first chunk so audio starts early
      const ends = [...buf.matchAll(/[.!?\n](?=\s|$)/g)].map((m) => m.index! + 1);
      const at = ends.find((i) => i >= min);
      if (at === undefined) break;
      enqueue(buf.slice(0, at));
      buf = buf.slice(at);
    }
    if (final) {
      enqueue(buf);
      buf = '';
    }
  };

  const played = (async () => {
    let started = false;
    for (let i = 0; ; i++) {
      while (i >= queue.length) {
        if (ended) {
          if (started) callbacks?.onEnd?.();
          return started;
        }
        await new Promise<void>((r) => (wake = r));
      }
      const b64 = await queue[i];
      if (run !== speechRun) return true; // stopped by the user
      if (!b64) {
        if (!started) return false;
        continue;
      }
      const bytes = Uint8Array.from(atob(b64), (c) => c.charCodeAt(0));
      const ok = await playAudioBlob(new Blob([bytes], { type: 'audio/wav' }), {
        onStart: () => {
          if (!started) callbacks?.onStart?.();
          started = true;
        },
      });
      if (!ok && !started) return false;
      if (run !== speechRun) return true;
    }
  })();

  return {
    push: (text) => {
      buf += text;
      cut(false);
    },
    end: () => {
      ended = true;
      cut(true);
      wake?.();
      return played;
    },
  };
}

async function speakNatural(text: string, config: AudioConfig, callbacks?: SpeakTextCallbacks): Promise<boolean> {
  const stream = createSpeechStream(config, callbacks);
  stream.push(text.slice(0, 1200));
  return stream.end();
}

export function stopAllSpeech(): void {
  speechRun++;
  if (currentSpeechCleanup) {
    const fn = currentSpeechCleanup;
    currentSpeechCleanup = null;
    fn();
  }
  if (typeof window !== 'undefined' && 'speechSynthesis' in window) {
    window.speechSynthesis.cancel();
  }
  if (currentAudioElement) {
    currentAudioElement.pause();
    currentAudioElement.src = '';
    currentAudioElement = null;
  }
}

export interface SpeakTextCallbacks {
  onStart?: () => void;
  onEnd?: () => void;
}

function playAudioBlob(
  blob: Blob,
  callbacks?: SpeakTextCallbacks
): Promise<boolean> {
  return new Promise((resolve) => {
    const url = URL.createObjectURL(blob);
    const audio = new Audio(url);
    currentAudioElement = audio;
    let settled = false;

    const finish = (ok: boolean) => {
      if (settled) return;
      settled = true;
      URL.revokeObjectURL(url);
      if (currentAudioElement === audio) {
        currentAudioElement = null;
      }
      callbacks?.onEnd?.();
      resolve(ok);
    };

    currentSpeechCleanup = () => {
      if (!settled) {
        settled = true;
        URL.revokeObjectURL(url);
        callbacks?.onEnd?.();
        resolve(true);
      }
    };

    audio.onplay = () => {
      callbacks?.onStart?.();
    };
    audio.onended = () => finish(true);
    audio.onerror = () => finish(false);

    audio
      .play()
      .then(() => {
        callbacks?.onStart?.();
      })
      .catch(() => {
        finish(false);
      });
  });
}

export async function speakText(
  text: string,
  config: AudioConfig,
  callbacks?: SpeakTextCallbacks
): Promise<void> {
  const clean = text.replace(/<tool_call>[\s\S]*?<\/tool_call>/g, '').trim();
  if (!clean) {
    callbacks?.onEnd?.();
    return;
  }
  stopAllSpeech();

  if (isTauriRuntime() && config.ttsMode !== 'openai_compat' && (await speakNatural(clean, config, callbacks))) return;

  if (isTauriRuntime() && config.ttsMode === 'openai_compat' && config.ttsBaseUrl.trim()) {
    try {
      const b64 = await invokeTauri<string | null>('speak_tts', {
        profileId: 'audio:tts',
        text: clean.slice(0, 1200),
        audioConfig: config,
      });
      if (b64) {
        const bytes = Uint8Array.from(atob(b64), (c) => c.charCodeAt(0));
        if (await playAudioBlob(new Blob([bytes], { type: 'audio/mpeg' }), callbacks)) return;
      }
    } catch {
      // Fall back to Web Speech below
    }
  } else if (!isTauriRuntime() && config.ttsMode === 'gemini') {
    try {
      const resp = await fetch('/api/gemini/tts', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({
          text: clean.slice(0, 1200),
          voice: config.geminiVoice || 'Kore',
        }),
      });
      if (resp.ok) {
        const blob = await resp.blob();
        const played = await playAudioBlob(blob, callbacks);
        if (played) return;
      }
    } catch {
      // Fallback cleanly to Web Speech API
    }
  }

  if (!isTauriRuntime() && config.ttsMode === 'openai_compat' && config.ttsBaseUrl.trim()) {
    try {
      const resp = await fetch('/api/audio/speech', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({
          baseUrl: config.ttsBaseUrl.trim(),
          apiKey: config.ttsApiKey,
          model: config.ttsModel || 'tts-1',
          voice: config.ttsVoice || 'alloy',
          input: clean.slice(0, 1200),
        }),
      });
      if (resp.ok) {
        const blob = await resp.blob();
        const played = await playAudioBlob(blob, callbacks);
        if (played) return;
      }
    } catch {
      // Fallback cleanly to Web Speech API
    }
  }

  if (typeof window !== 'undefined' && 'speechSynthesis' in window) {
    await new Promise<void>((resolve) => {
      const utter = new SpeechSynthesisUtterance(clean.slice(0, 1000));
      utter.rate = 1.05;
      let finished = false;
      const done = () => {
        if (finished) return;
        finished = true;
        clearTimeout(safetyTimer);
        currentSpeechCleanup = null;
        callbacks?.onEnd?.();
        resolve();
      };
      const safetyTimer = window.setTimeout(done, Math.max(4000, clean.length * 75));
      currentSpeechCleanup = done;
      utter.onstart = () => callbacks?.onStart?.();
      utter.onend = done;
      utter.onerror = done;
      callbacks?.onStart?.();
      window.speechSynthesis.speak(utter);
    });
    return;
  }

  callbacks?.onEnd?.();
}

export interface VadCaptureHandle {
  stop: (opts?: { discard?: boolean }) => void;
  finish: () => void;
}

async function blobToBase64(blob: Blob): Promise<string> {
  const buf = await blob.arrayBuffer();
  const bytes = new Uint8Array(buf);
  let binary = '';
  for (let i = 0; i < bytes.length; i++) {
    binary += String.fromCharCode(bytes[i]);
  }
  return btoa(binary);
}

/**
 * Starts microphone monitoring with RMS energy VAD end-of-speech detection
 * (or manual hold-to-talk mode) plus Web Speech interim captions, Gemini STT,
 * or OpenAI-compatible Whisper upload.
 */
/** Decodes recorded audio and re-encodes it as 16 kHz mono PCM16 WAV (base64) — the format Gemini accepts. */
async function toWavBase64(blob: Blob): Promise<string> {
  const decoded = await new AudioContext().decodeAudioData(await blob.arrayBuffer());
  const len = Math.ceil(decoded.duration * 16000);
  const off = new OfflineAudioContext(1, len, 16000);
  const src = off.createBufferSource();
  src.buffer = decoded;
  src.connect(off.destination);
  src.start();
  const pcm = (await off.startRendering()).getChannelData(0);
  const buf = new DataView(new ArrayBuffer(44 + pcm.length * 2));
  const str = (o: number, t: string) => [...t].forEach((c, i) => buf.setUint8(o + i, c.charCodeAt(0)));
  str(0, 'RIFF'); buf.setUint32(4, 36 + pcm.length * 2, true); str(8, 'WAVEfmt ');
  buf.setUint32(16, 16, true); buf.setUint16(20, 1, true); buf.setUint16(22, 1, true);
  buf.setUint32(24, 16000, true); buf.setUint32(28, 32000, true); buf.setUint16(32, 2, true); buf.setUint16(34, 16, true);
  str(36, 'data'); buf.setUint32(40, pcm.length * 2, true);
  pcm.forEach((v, i) => buf.setInt16(44 + i * 2, Math.max(-1, Math.min(1, v)) * 0x7fff, true));
  return blobToBase64(new Blob([buf.buffer], { type: 'audio/wav' }));
}

export async function startVoiceCapture(options: {
  audioConfig: AudioConfig;
  manualHoldMode?: boolean;
  onLevel: (level: number) => void;
  onTranscript: (text: string, isFinal: boolean) => void;
  onError: (message: string) => void;
  onDone: () => void;
  onProcessing?: () => void;
}): Promise<VadCaptureHandle> {
  const {
    audioConfig,
    manualHoldMode = false,
    onLevel,
    onTranscript,
    onError,
    onDone,
    onProcessing,
  } = options;

  let stopped = false;
  let discarded = false;
  let doneNotified = false;
  let stream: MediaStream | null = null;
  let rafId = 0;
  let recorder: MediaRecorder | null = null;
  const chunks: Blob[] = [];
  let latestWebSpeechText = '';

  // Native always records and lets Rust transcribe (or explain that STT isn't set up).
  const usesBackendStt =
    isTauriRuntime() ||
    audioConfig.sttMode === 'gemini' ||
    (audioConfig.sttMode === 'openai_compat' && Boolean(audioConfig.sttBaseUrl.trim()));

  type SpeechRecCtor = new () => {
    continuous: boolean;
    interimResults: boolean;
    lang: string;
    onresult: ((ev: { results: ArrayLike<ArrayLike<{ transcript: string }> & { isFinal: boolean }> }) => void) | null;
    onerror: ((ev: { error: string }) => void) | null;
    onend: (() => void) | null;
    start: () => void;
    stop: () => void;
  };
  const win = window as unknown as {
    SpeechRecognition?: SpeechRecCtor;
    webkitSpeechRecognition?: SpeechRecCtor;
  };
  const SpeechRec = win.SpeechRecognition || win.webkitSpeechRecognition;
  let recognition: InstanceType<SpeechRecCtor> | null = null;

  const notifyDone = () => {
    if (doneNotified) return;
    doneNotified = true;
    onDone();
  };

  const cleanup = (opts?: { discard?: boolean }) => {
    if (stopped) return;
    stopped = true;
    discarded = Boolean(opts?.discard);
    cancelAnimationFrame(rafId);

    if (recognition) {
      try {
        recognition.onresult = null;
        recognition.onend = null;
        recognition.stop();
      } catch {
        // ignore
      }
    }

    const recorderActive = Boolean(recorder && recorder.state !== 'inactive');
    if (recorder && recorderActive) {
      try {
        recorder.stop();
      } catch {
        if (stream) {
          stream.getTracks().forEach((t) => t.stop());
        }
        onLevel(0);
        notifyDone();
      }
      onLevel(0);
      return;
    }

    if (!discarded && !usesBackendStt && latestWebSpeechText.trim()) {
      onTranscript(latestWebSpeechText.trim(), true);
    }

    if (stream) {
      stream.getTracks().forEach((t) => t.stop());
    }
    onLevel(0);
    notifyDone();
  };

  try {
    if (navigator.mediaDevices?.getUserMedia) {
      stream = await navigator.mediaDevices.getUserMedia({ audio: true });
      const ctx = getAudioContext();
      if (ctx) {
        const src = ctx.createMediaStreamSource(stream);
        const analyser = ctx.createAnalyser();
        analyser.fftSize = 256;
        src.connect(analyser);
        const data = new Uint8Array(analyser.frequencyBinCount);

        let hadSpeech = false;
        let silenceStart = 0;
        const startedAt = performance.now();
        let floor = 0; // ambient level, so quiet mics and noisy rooms both trigger
        let floorN = 0;

        const tick = () => {
          if (stopped) return;
          analyser.getByteFrequencyData(data);
          let sum = 0;
          for (let i = 0; i < data.length; i++) sum += data[i];
          const avg = sum / data.length / 255;
          onLevel(Math.min(1, avg * 2.5));

          const elapsed = performance.now() - startedAt;
          if (elapsed < 400) {
            floor = (floor * floorN + avg) / ++floorN;
          }
          if (!manualHoldMode && elapsed > 8000 && !hadSpeech) {
            onError("I didn't hear anything — check your microphone in Windows Settings → Privacy → Microphone.");
            cleanup({ discard: true });
            return;
          }
          if (!manualHoldMode && elapsed > 30000) {
            cleanup();
            return;
          }
          if (!manualHoldMode && elapsed >= 400) {
            const threshold = Math.max(0.03, floor * 2 + 0.02);
            if (avg > threshold) {
              hadSpeech = true;
              silenceStart = 0;
            } else if (hadSpeech) {
              if (!silenceStart) silenceStart = performance.now();
              if (performance.now() - silenceStart > 1400) {
                cleanup();
                return;
              }
            }
          }
          rafId = requestAnimationFrame(tick);
        };
        rafId = requestAnimationFrame(tick);
      }

      if (usesBackendStt && typeof MediaRecorder !== 'undefined') {
        recorder = new MediaRecorder(stream);
        recorder.ondataavailable = (ev) => {
          if (ev.data.size > 0) chunks.push(ev.data);
        };
        recorder.onstop = async () => {
          if (stream) {
            stream.getTracks().forEach((t) => t.stop());
          }
          try {
            if (!discarded && chunks.length > 0) {
              const blob = new Blob(chunks, { type: recorder?.mimeType || 'audio/webm' });
              if (blob.size >= 400) {
                onProcessing?.();
                if (isTauriRuntime()) {
                  const text = await invokeTauri<string>('transcribe_audio', {
                    profileId: 'audio:stt',
                    audioBase64: audioConfig.sttMode === 'openai_compat' ? await blobToBase64(blob) : await toWavBase64(blob),
                    audioConfig,
                  });
                  if (text.trim()) onTranscript(text.trim(), true);
                  return;
                }
                const audioBase64 = await blobToBase64(blob);
                if (audioConfig.sttMode === 'gemini') {
                  const resp = await fetch('/api/gemini/transcribe', {
                    method: 'POST',
                    headers: { 'Content-Type': 'application/json' },
                    body: JSON.stringify({
                      audioBase64,
                      mimeType: blob.type || 'audio/webm',
                    }),
                  });
                  if (resp.ok) {
                    const json = (await resp.json()) as { text?: string };
                    if (json.text?.trim()) {
                      onTranscript(json.text.trim(), true);
                      return;
                    }
                  }
                } else if (audioConfig.sttMode === 'openai_compat' && audioConfig.sttBaseUrl.trim()) {
                  const resp = await fetch('/api/audio/transcriptions', {
                    method: 'POST',
                    headers: { 'Content-Type': 'application/json' },
                    body: JSON.stringify({
                      baseUrl: audioConfig.sttBaseUrl.trim(),
                      apiKey: audioConfig.sttApiKey,
                      model: audioConfig.sttModel || 'whisper-1',
                      audioBase64,
                      mimeType: blob.type,
                    }),
                  });
                  if (resp.ok) {
                    const json = (await resp.json()) as { text?: string };
                    if (json.text?.trim()) {
                      onTranscript(json.text.trim(), true);
                      return;
                    }
                  }
                }
              }
            }

            if (!discarded && latestWebSpeechText.trim()) {
              onTranscript(latestWebSpeechText.trim(), true);
            }
          } catch (e) {
            if (!discarded && latestWebSpeechText.trim()) {
              onTranscript(latestWebSpeechText.trim(), true);
            } else {
              onError(e instanceof Error ? e.message : 'Transcription failed');
            }
          } finally {
            notifyDone();
          }
        };
        recorder.start(250);
      }
    }

    if (SpeechRec && (audioConfig.sttMode === 'native' || usesBackendStt)) {
      recognition = new SpeechRec();
      recognition.continuous = true;
      recognition.interimResults = true;
      recognition.lang = 'en-US';
      recognition.onresult = (ev) => {
        let combined = '';
        let final = false;
        for (let i = 0; i < ev.results.length; i++) {
          combined += ev.results[i][0].transcript;
          if (ev.results[i].isFinal) final = true;
        }
        const trimmed = combined.trim();
        if (trimmed) {
          latestWebSpeechText = trimmed;
          // In backend STT or hold mode, keep WebSpeech streaming as interim cursor captions
          // so backend STT or keyup finalizes cleanly without double-submitting.
          const emitFinal = !usesBackendStt && !manualHoldMode && final;
          onTranscript(trimmed, emitFinal);
        }
      };
      recognition.onerror = (ev) => {
        if (!usesBackendStt && ev.error !== 'aborted' && ev.error !== 'no-speech') {
          onError(`Speech recognition error: ${ev.error}`);
        }
      };
      recognition.onend = () => {
        if (!manualHoldMode && !usesBackendStt) {
          cleanup();
        }
      };
      recognition.start();
    } else if (!stream) {
      onError('Microphone access unavailable; type your command directly.');
      cleanup({ discard: true });
    }
  } catch (err) {
    onError(err instanceof Error ? err.message : 'Microphone permission denied');
    cleanup({ discard: true });
  }

  return {
    stop: (opts) => cleanup(opts),
    finish: () => cleanup({ discard: false }),
  };
}
