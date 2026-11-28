use crate::types::{
    ChatTurnRequest, DiscoveredServer, LlmDeltaEvent, ParsedToolCall, ProviderCapabilities,
    ProviderKind, ProviderProfile,
};
use futures_util::StreamExt;
use keyring::Entry;
use std::collections::HashMap;
use std::path::PathBuf;
use tauri::{AppHandle, Emitter};

const KEYRING_SERVICE: &str = "com.aethercursor.providers";

fn config_file_path() -> PathBuf {
    dirs::config_dir()
        .unwrap_or_else(|| PathBuf::from("."))
        .join("AetherCursor")
        .join("profiles.json")
}

pub fn load_profiles() -> Vec<ProviderProfile> {
    let path = config_file_path();
    if let Ok(raw) = std::fs::read_to_string(&path) {
        if let Ok(list) = serde_json::from_str::<Vec<ProviderProfile>>(&raw) {
            if !list.is_empty() {
                return list;
            }
        }
    }
    vec![ProviderProfile {
        id: "ollama-local".to_string(),
        name: "Ollama (Local)".to_string(),
        kind: ProviderKind::Ollama,
        base_url: "http://localhost:11434/v1".to_string(),
        custom_headers: HashMap::new(),
        selected_model: "qwen2.5:7b".to_string(),
        available_models: Vec::new(),
        capabilities: ProviderCapabilities {
            vision: false,
            native_tools: true,
            compact_prompt: true,
        },
        max_image_edge: 1280,
        realtime_ws_enabled: false,
    }]
}

pub fn save_profile(profile: ProviderProfile, api_key: Option<String>) -> Result<(), String> {
    if let Some(key) = api_key {
        let entry = Entry::new(KEYRING_SERVICE, &profile.id)
            .map_err(|e| format!("Keyring init failed: {e}"))?;
        if key.trim().is_empty() {
            let _ = entry.delete_credential();
        } else {
            entry
                .set_password(key.trim())
                .map_err(|e| format!("Keyring save failed: {e}"))?;
        }
    }

    let mut profiles = load_profiles();
    if let Some(idx) = profiles.iter().position(|p| p.id == profile.id) {
        profiles[idx] = profile;
    } else {
        profiles.push(profile);
    }

    let path = config_file_path();
    if let Some(parent) = path.parent() {
        std::fs::create_dir_all(parent).map_err(|e| format!("Config dir failed: {e}"))?;
    }
    let json = serde_json::to_string_pretty(&profiles).map_err(|e| e.to_string())?;
    std::fs::write(path, json).map_err(|e| e.to_string())
}

pub fn delete_profile(profile_id: &str) -> Result<(), String> {
    if let Ok(entry) = Entry::new(KEYRING_SERVICE, profile_id) {
        let _ = entry.delete_credential();
    }
    let profiles: Vec<ProviderProfile> = load_profiles()
        .into_iter()
        .filter(|p| p.id != profile_id)
        .collect();
    let path = config_file_path();
    if let Some(parent) = path.parent() {
        let _ = std::fs::create_dir_all(parent);
    }
    let json = serde_json::to_string_pretty(&profiles).map_err(|e| e.to_string())?;
    std::fs::write(path, json).map_err(|e| e.to_string())
}

pub fn get_api_key(profile_id: &str) -> Option<String> {
    Entry::new(KEYRING_SERVICE, profile_id)
        .ok()
        .and_then(|e| e.get_password().ok())
}

pub async fn fetch_models(base_url: &str, api_key: Option<&str>, headers: &HashMap<String, String>) -> Result<Vec<String>, String> {
    let url = format!("{}/models", base_url.trim_end_matches('/'));
    let client = reqwest::Client::builder()
        .timeout(std::time::Duration::from_secs(6))
        .build()
        .map_err(|e| e.to_string())?;

    let mut req = client.get(&url);
    if let Some(k) = api_key {
        if !k.trim().is_empty() {
            req = req.bearer_auth(k.trim());
        }
    }
    for (hk, hv) in headers {
        req = req.header(hk, hv);
    }

    let resp = req.send().await.map_err(|e| format!("Model discovery failed: {e}"))?;
    if !resp.status().is_success() {
        return Err(format!("HTTP {} from /models", resp.status()));
    }
    let body: serde_json::Value = resp.json().await.map_err(|e| e.to_string())?;
    let mut ids = Vec::new();
    if let Some(arr) = body["data"].as_array() {
        for item in arr {
            if let Some(id) = item["id"].as_str() {
                ids.push(id.to_string());
            }
        }
    }
    Ok(ids)
}

pub async fn probe_local_servers() -> Vec<DiscoveredServer> {
    let candidates = vec![
        (ProviderKind::Lmstudio, "LM Studio", "http://localhost:1234/v1"),
        (ProviderKind::Ollama, "Ollama", "http://localhost:11434/v1"),
        (ProviderKind::Bionic, "Bionic / Local Gateway", "http://localhost:8080/v1"),
        (ProviderKind::Llamacpp, "llama.cpp Server", "http://localhost:8080/v1"),
    ];
    let mut out = Vec::new();
    for (kind, name, url) in candidates {
        let models = fetch_models(url, None, &HashMap::new()).await.unwrap_or_default();
        out.push(DiscoveredServer {
            kind,
            name: name.to_string(),
            base_url: url.to_string(),
            reachable: !models.is_empty(),
            models,
        });
    }
    out
}

pub fn extract_xml_tool_calls(buffer: &mut String) -> Vec<ParsedToolCall> {
    let mut calls = Vec::new();
    loop {
        let Some(start) = buffer.find("<tool_call>") else {
            break;
        };
        let Some(end_rel) = buffer[start..].find("</tool_call>") else {
            break;
        };
        let end = start + end_rel + "</tool_call>".len();
        let inner = buffer[start + "<tool_call>".len()..start + end_rel].trim();
        if let Ok(val) = serde_json::from_str::<serde_json::Value>(inner) {
            if let Some(name) = val["name"].as_str() {
                let args = val
                    .get("arguments")
                    .cloned()
                    .unwrap_or_else(|| serde_json::json!({}));
                calls.push(ParsedToolCall {
                    id: uuid::Uuid::new_v4().to_string(),
                    name: name.to_string(),
                    arguments_json: args.to_string(),
                });
            }
        }
        buffer.replace_range(start..end, "");
    }
    calls
}

pub async fn stream_chat_turn(app: AppHandle, req: ChatTurnRequest) -> Result<String, String> {
    let profiles = load_profiles();
    let profile = profiles
        .into_iter()
        .find(|p| p.id == req.profile_id)
        .ok_or_else(|| "Selected provider profile not found".to_string())?;

    let api_key = get_api_key(&profile.id);
    let url = format!("{}/chat/completions", profile.base_url.trim_end_matches('/'));

    let mut api_messages = Vec::new();
    for m in &req.messages {
        if profile.capabilities.vision {
            if let Some(img) = &m.image_base64 {
                api_messages.push(serde_json::json!({
                    "role": m.role,
                    "content": [
                        { "type": "text", "text": m.content },
                        { "type": "image_url", "image_url": { "url": format!("data:image/jpeg;base64,{img}") } }
                    ]
                }));
                continue;
            }
        }
        api_messages.push(serde_json::json!({
            "role": m.role,
            "content": m.content
        }));
    }

    let mut payload = serde_json::json!({
        "model": profile.selected_model,
        "messages": api_messages,
        "stream": true
    });

    if profile.capabilities.native_tools && !profile.capabilities.compact_prompt {
        payload["tools"] = openai_tool_definitions();
    }

    let client = reqwest::Client::new();
    let mut http_req = client.post(&url).json(&payload);
    if let Some(k) = api_key {
        http_req = http_req.bearer_auth(k);
    }
    for (hk, hv) in &profile.custom_headers {
        http_req = http_req.header(hk, hv);
    }

    let resp = http_req
        .send()
        .await
        .map_err(|e| format!("Chat completion failed: {e}"))?;

    if !resp.status().is_success() {
        let status = resp.status();
        let text = resp.text().await.unwrap_or_default();
        return Err(format!("Provider HTTP {status}: {text}"));
    }

    let mut stream = resp.bytes_stream();
    let mut sse_buf = String::new();
    let mut xml_buf = String::new();
    let mut native_tool_acc: HashMap<usize, (String, String, String)> = HashMap::new();

    while let Some(chunk) = stream.next().await {
        let bytes = chunk.map_err(|e| format!("Stream read error: {e}"))?;
        sse_buf.push_str(&String::from_utf8_lossy(&bytes));

        while let Some(nl) = sse_buf.find('\n') {
            let line = sse_buf[..nl].trim().to_string();
            sse_buf.drain(..=nl);
            if !line.starts_with("data:") {
                continue;
            }
            let data = line.trim_start_matches("data:").trim();
            if data == "[DONE]" {
                for (_, (id, name, args)) in native_tool_acc.drain() {
                    let _ = app.emit(
                        "aether://llm-delta",
                        LlmDeltaEvent {
                            turn_id: req.turn_id.clone(),
                            delta_text: None,
                            tool_call: Some(ParsedToolCall {
                                id,
                                name,
                                arguments_json: args,
                            }),
                            done: false,
                            error: None,
                        },
                    );
                }
                let _ = app.emit(
                    "aether://llm-delta",
                    LlmDeltaEvent {
                        turn_id: req.turn_id.clone(),
                        delta_text: None,
                        tool_call: None,
                        done: true,
                        error: None,
                    },
                );
                return Ok(req.turn_id);
            }

            if let Ok(json) = serde_json::from_str::<serde_json::Value>(data) {
                let delta = &json["choices"][0]["delta"];
                if let Some(txt) = delta["content"].as_str() {
                    xml_buf.push_str(txt);
                    for tc in extract_xml_tool_calls(&mut xml_buf) {
                        let _ = app.emit(
                            "aether://llm-delta",
                            LlmDeltaEvent {
                                turn_id: req.turn_id.clone(),
                                delta_text: None,
                                tool_call: Some(tc),
                                done: false,
                                error: None,
                            },
                        );
                    }
                    let _ = app.emit(
                        "aether://llm-delta",
                        LlmDeltaEvent {
                            turn_id: req.turn_id.clone(),
                            delta_text: Some(txt.to_string()),
                            tool_call: None,
                            done: false,
                            error: None,
                        },
                    );
                }

                if let Some(tcs) = delta["tool_calls"].as_array() {
                    for tc in tcs {
                        let idx = tc["index"].as_u64().unwrap_or(0) as usize;
                        let entry = native_tool_acc
                            .entry(idx)
                            .or_insert_with(|| (uuid::Uuid::new_v4().to_string(), String::new(), String::new()));
                        if let Some(id) = tc["id"].as_str() {
                            entry.0 = id.to_string();
                        }
                        if let Some(name) = tc["function"]["name"].as_str() {
                            entry.1.push_str(name);
                        }
                        if let Some(args) = tc["function"]["arguments"].as_str() {
                            entry.2.push_str(args);
                        }
                    }
                }
            }
        }
    }

    Ok(req.turn_id)
}

fn openai_tool_definitions() -> serde_json::Value {
    serde_json::json!([
        {
            "type": "function",
            "function": {
                "name": "draw_on_screen",
                "description": "Draw pointer, box, arrow, circle annotations in normalized 0-1000 coordinates, or clear.",
                "parameters": {
                    "type": "object",
                    "properties": {
                        "elements": { "type": "array", "items": { "type": "object" } }
                    },
                    "required": ["elements"]
                }
            }
        },
        {
            "type": "function",
            "function": {
                "name": "manage_notepad",
                "description": "Open, update, append, or close a floating Markdown notepad.",
                "parameters": {
                    "type": "object",
                    "properties": {
                        "action": { "type": "string", "enum": ["open", "update", "append", "close"] },
                        "notepad_id": { "type": "string" },
                        "title": { "type": "string" },
                        "markdown_content": { "type": "string" },
                        "append": { "type": "boolean" }
                    },
                    "required": ["action"]
                }
            }
        },
        {
            "type": "function",
            "function": {
                "name": "open_or_focus_app",
                "description": "Open or focus a Windows application.",
                "parameters": {
                    "type": "object",
                    "properties": {
                        "app_name": { "type": "string" },
                        "args": { "type": "array", "items": { "type": "string" } }
                    },
                    "required": ["app_name"]
                }
            }
        },
        {
            "type": "function",
            "function": {
                "name": "click_ui_element",
                "description": "Click an interactive UI element by accessible name or 0-1000 coordinates.",
                "parameters": {
                    "type": "object",
                    "properties": {
                        "target_name": { "type": "string" },
                        "x": { "type": "number" },
                        "y": { "type": "number" },
                        "button": { "type": "string", "enum": ["left", "double", "right"] }
                    }
                }
            }
        },
        {
            "type": "function",
            "function": {
                "name": "type_text_or_hotkey",
                "description": "Type Unicode text or dispatch hotkeys.",
                "parameters": {
                    "type": "object",
                    "properties": {
                        "text": { "type": "string" },
                        "keys": { "type": "array", "items": { "type": "string" } }
                    }
                }
            }
        },
        {
            "type": "function",
            "function": {
                "name": "switch_screen_or_window",
                "description": "Switch active window, move window across monitors, or switch Virtual Desktops.",
                "parameters": {
                    "type": "object",
                    "properties": {
                        "mode": { "type": "string" },
                        "target": { "type": "string" }
                    },
                    "required": ["mode"]
                }
            }
        },
        {
            "type": "function",
            "function": {
                "name": "google_search",
                "description": "Open Google search in Chrome or fetch search results in background.",
                "parameters": {
                    "type": "object",
                    "properties": {
                        "query": { "type": "string" },
                        "open_in_chrome": { "type": "boolean" }
                    },
                    "required": ["query", "open_in_chrome"]
                }
            }
        },
        {
            "type": "function",
            "function": {
                "name": "create_windows_shortcut",
                "description": "Create a Windows .lnk shortcut on Desktop or Start Menu.",
                "parameters": {
                    "type": "object",
                    "properties": {
                        "name": { "type": "string" },
                        "target": { "type": "string" },
                        "arguments": { "type": "string" },
                        "hotkey": { "type": "string" },
                        "location": { "type": "string", "enum": ["desktop", "start_menu"] }
                    },
                    "required": ["name", "target", "location"]
                }
            }
        },
        {
            "type": "function",
            "function": {
                "name": "create_files_or_code",
                "description": "Generate scripts or multi-file code projects in ~/Desktop/AetherWorkspace.",
                "parameters": {
                    "type": "object",
                    "properties": {
                        "project_dir": { "type": "string" },
                        "files": { "type": "array", "items": { "type": "object" } },
                        "open_in_vscode": { "type": "boolean" }
                    },
                    "required": ["project_dir", "files"]
                }
            }
        }
    ])
}
