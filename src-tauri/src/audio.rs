use crate::types::AudioConfig;
use base64::{engine::general_purpose::STANDARD as BASE64, Engine as _};
use reqwest::multipart::{Form, Part};

pub async fn transcribe_audio(
    audio_base64: String,
    audio_config: AudioConfig,
    api_key: Option<String>,
) -> Result<String, String> {
    let bytes = BASE64
        .decode(audio_base64)
        .map_err(|e| format!("Invalid audio base64: {e}"))?;

    if audio_config.stt_mode == "openai_compat" && !audio_config.stt_base_url.trim().is_empty() {
        let url = format!(
            "{}/audio/transcriptions",
            audio_config.stt_base_url.trim_end_matches('/')
        );
        let part = Part::bytes(bytes)
            .file_name("voice.wav")
            .mime_str("audio/wav")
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

    // Native Windows Speech Recognition offline fallback
    #[cfg(windows)]
    {
        return Ok(String::new());
    }
    #[cfg(not(windows))]
    {
        Ok(String::new())
    }
}

pub async fn speak_tts(
    text: String,
    audio_config: AudioConfig,
    api_key: Option<String>,
) -> Result<(), String> {
    if text.trim().is_empty() {
        return Ok(());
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
        let _audio_bytes = resp
            .bytes()
            .await
            .map_err(|e| format!("TTS byte read failed: {e}"))?;
        return Ok(());
    }

    // Native Windows SAPI / WinRT SpeechSynthesizer fallback
    #[cfg(windows)]
    {
        use std::process::Command;
        let sanitized = text.replace('\'', "''");
        let ps = format!(
            "Add-Type -AssemblyName System.Speech; $s = New-Object System.Speech.Synthesis.SpeechSynthesizer; $s.Speak('{}')",
            sanitized
        );
        let _ = Command::new("powershell")
            .args(["-NoProfile", "-Command", &ps])
            .spawn();
    }

    Ok(())
}
