use crate::types::AudioConfig;
use base64::{engine::general_purpose::STANDARD as BASE64, Engine as _};
use reqwest::multipart::{Form, Part};

pub const STT_NOT_CONFIGURED: &str = "Speech-to-text isn't set up. Add a Google Gemini key in Settings → Providers (Connect & test), or choose an OpenAI-compatible STT in Settings → Voice.";

pub async fn transcribe_audio(
    audio_base64: String,
    audio_config: AudioConfig,
    api_key: Option<String>,
) -> Result<String, String> {
    // Gemini mode (and the default "native", which WebView2 can't do) transcribes WAV via Gemini chat.
    if audio_config.stt_mode != "openai_compat" {
        let key = api_key.filter(|k| !k.trim().is_empty()).ok_or(STT_NOT_CONFIGURED)?;
        let body = serde_json::json!({
            "model": "gemini-3.5-flash-lite",
            "messages": [{"role": "user", "content": [
                {"type": "text", "text": "Transcribe this audio verbatim. Output only the transcript, or nothing if there is no speech."},
                {"type": "input_audio", "input_audio": {"data": audio_base64, "format": "wav"}}
            ]}]
        });
        let resp = reqwest::Client::new()
            .post("https://generativelanguage.googleapis.com/v1beta/openai/chat/completions")
            .bearer_auth(key.trim())
            .json(&body)
            .send()
            .await
            .map_err(|e| format!("STT request failed: {e}"))?;
        if !resp.status().is_success() {
            return Err(format!("STT HTTP {}", resp.status()));
        }
        let json: serde_json::Value = resp.json().await.map_err(|e| format!("STT response parse failed: {e}"))?;
        return Ok(json["choices"][0]["message"]["content"].as_str().unwrap_or("").trim().to_string());
    }

    let bytes = BASE64
        .decode(audio_base64)
        .map_err(|e| format!("Invalid audio base64: {e}"))?;

    if audio_config.stt_mode == "openai_compat" && !audio_config.stt_base_url.trim().is_empty() {
        let url = format!(
            "{}/audio/transcriptions",
            audio_config.stt_base_url.trim_end_matches('/')
        );
        let part = Part::bytes(bytes)
            .file_name("voice.webm") // MediaRecorder output
            .mime_str("audio/webm")
            .map_err(|e| format!("Multipart error: {e}"))?;

        let form = Form::new()
            .part("file", part)
            .text("model", audio_config.stt_model);

        let client = reqwest::Client::new();
        let mut req = client.post(url).multipart(form);
        if let Some(key) = api_key {
            if !key.trim().is_empty() {
                req = req.bearer_auth(key);
            }
        }
        let resp = req
            .send()
            .await
            .map_err(|e| format!("STT request failed: {e}"))?;
        if !resp.status().is_success() {
            return Err(format!("STT HTTP {}", resp.status()));
        }
        let json: serde_json::Value = resp
            .json()
            .await
            .map_err(|e| format!("STT response parse failed: {e}"))?;
        return Ok(json["text"].as_str().unwrap_or("").to_string());
    }

    Err(STT_NOT_CONFIGURED.to_string())
}

pub async fn speak_tts(
    text: String,
    audio_config: AudioConfig,
    api_key: Option<String>,
) -> Result<Option<String>, String> {
    if text.trim().is_empty() {
        return Ok(None);
    }

    // Default voice: Gemini TTS when a Gemini key exists; otherwise None so the WebView speaks.
    if audio_config.tts_mode != "openai_compat" {
        let Some(key) = api_key.filter(|k| !k.trim().is_empty()) else { return Ok(None) };
        let body = serde_json::json!({
            "contents": [{"parts": [{"text": text}]}],
            "generationConfig": {"responseModalities": ["AUDIO"],
                "speechConfig": {"voiceConfig": {"prebuiltVoiceConfig": {"voiceName": "Kore"}}}}
        });
        let resp = reqwest::Client::new()
            .post("https://generativelanguage.googleapis.com/v1beta/models/gemini-3.8-flash-tts:generateContent")
            .header("x-goog-api-key", key.trim())
            .json(&body)
            .send()
            .await
            .map_err(|e| format!("TTS request failed: {e}"))?;
        if !resp.status().is_success() {
            return Err(format!("TTS HTTP {}", resp.status()));
        }
        let json: serde_json::Value = resp.json().await.map_err(|e| format!("TTS parse failed: {e}"))?;
        let part = &json["candidates"][0]["content"]["parts"][0]["inlineData"];
        let data = part["data"].as_str().ok_or("TTS returned no audio")?;
        if part["mimeType"].as_str().unwrap_or("").contains("wav") {
            return Ok(Some(data.to_string()));
        }
        // Raw 24 kHz mono PCM16: wrap in a WAV header.
        let pcm = BASE64.decode(data).map_err(|e| format!("TTS audio decode failed: {e}"))?;
        let mut wav = Vec::with_capacity(44 + pcm.len());
        wav.extend_from_slice(b"RIFF");
        wav.extend_from_slice(&(36 + pcm.len() as u32).to_le_bytes());
        wav.extend_from_slice(b"WAVEfmt ");
        for v in [16u32, 0x0001_0001, 24000, 48000, 0x0010_0002, 0] {
            wav.extend_from_slice(&v.to_le_bytes());
        }
        wav.truncate(36);
        wav.extend_from_slice(b"data");
        wav.extend_from_slice(&(pcm.len() as u32).to_le_bytes());
        wav.extend_from_slice(&pcm);
        return Ok(Some(BASE64.encode(wav)));
    }

    if audio_config.tts_mode == "openai_compat" && !audio_config.tts_base_url.trim().is_empty() {
        let url = format!(
            "{}/audio/speech",
            audio_config.tts_base_url.trim_end_matches('/')
        );
        let client = reqwest::Client::new();
        let mut req = client.post(url).json(&serde_json::json!({
            "model": audio_config.tts_model,
            "input": text,
            "voice": audio_config.tts_voice,
            "response_format": "mp3"
        }));
        if let Some(key) = api_key {
            if !key.trim().is_empty() {
                req = req.bearer_auth(key);
            }
        }
        let resp = req
            .send()
            .await
            .map_err(|e| format!("TTS request failed: {e}"))?;
        if !resp.status().is_success() {
            return Err(format!("TTS HTTP {}", resp.status()));
        }
        let audio_bytes = resp
            .bytes()
            .await
            .map_err(|e| format!("TTS byte read failed: {e}"))?;
        return Ok(Some(BASE64.encode(audio_bytes)));
    }

    // Other modes speak via the WebView's speechSynthesis, which Esc can cancel.
    Ok(None)
}

#[cfg(test)]
mod tests {
    use super::*;

    fn cfg(stt: &str, tts: &str) -> AudioConfig {
        serde_json::from_value(serde_json::json!({
            "sttMode": stt, "sttBaseUrl": "", "sttModel": "", "ttsMode": tts,
            "ttsBaseUrl": "", "ttsModel": "", "ttsVoice": "", "realtimeWsEnabled": false
        }))
        .unwrap()
    }

    #[tokio::test]
    async fn stt_not_configured_is_an_error() {
        let r = transcribe_audio(String::new(), cfg("gemini", "native"), None).await;
        assert_eq!(r, Err(STT_NOT_CONFIGURED.to_string()));
    }

    #[tokio::test]
    async fn non_http_tts_returns_none() {
        assert_eq!(speak_tts("hi".into(), cfg("native", "native"), None).await, Ok(None));
    }
}
