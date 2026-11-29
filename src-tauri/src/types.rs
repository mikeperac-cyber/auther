use serde::{Deserialize, Serialize};
use std::collections::HashMap;

#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct NormalizedPoint {
    pub x: f64,
    pub y: f64,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct NormalizedRect {
    pub x: f64,
    pub y: f64,
    pub w: f64,
    pub h: f64,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct PixelRect {
    pub x: i32,
    pub y: i32,
    pub w: i32,
    pub h: i32,
}

#[derive(Debug, Clone, Serialize, Deserialize, PartialEq, Eq)]
#[serde(rename_all = "snake_case")]
pub enum ProviderKind {
    Gemini,
    Custom,
    Ollama,
    Lmstudio,
    Bionic,
    Llamacpp,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct ProviderCapabilities {
    pub vision: bool,
    pub native_tools: bool,
    pub compact_prompt: bool,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct ProviderProfile {
    pub id: String,
    pub name: String,
    pub kind: ProviderKind,
    pub base_url: String,
    pub custom_headers: HashMap<String, String>,
    pub selected_model: String,
    pub available_models: Vec<String>,
    pub capabilities: ProviderCapabilities,
    pub max_image_edge: u32,
    pub realtime_ws_enabled: bool,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct DiscoveredServer {
    pub kind: ProviderKind,
    pub name: String,
    pub base_url: String,
    pub reachable: bool,
    pub models: Vec<String>,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct AudioConfig {
    pub stt_mode: String,
    pub stt_base_url: String,
    pub stt_model: String,
    pub tts_mode: String,
    pub tts_base_url: String,
    pub tts_model: String,
    pub tts_voice: String,
    pub realtime_ws_enabled: bool,
}

#[derive(Debug, Clone, Serialize, Deserialize, PartialEq, Eq)]
#[serde(rename_all = "snake_case")]
pub enum SafetyMode {
    VoiceAuto,
    ConfirmEvery,
    TutorOnly,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct UiaElementSummary {
    pub id: String,
    pub name: String,
    pub control_type: String,
    pub rect: NormalizedRect,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct ScreenContextPayload {
    pub screenshot_base64: String,
    pub width_px: u32,
    pub height_px: u32,
    pub origin_x: i32,
    pub origin_y: i32,
    pub scale_factor: f64,
    pub active_window_title: String,
    pub cursor_norm: NormalizedPoint,
    pub uia_elements: Vec<UiaElementSummary>,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct ChatMessage {
    pub role: String,
    pub content: String,
    pub image_base64: Option<String>,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct ChatTurnRequest {
    pub turn_id: String,
    pub profile_id: String,
    pub messages: Vec<ChatMessage>,
    pub screen_context: Option<ScreenContextPayload>,
    /// OpenAI tool schema from the frontend (single source of truth).
    #[serde(default)]
    pub tools: Option<serde_json::Value>,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct ParsedToolCall {
    pub id: String,
    pub name: String,
    pub arguments_json: String,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct LlmDeltaEvent {
    pub turn_id: String,
    pub delta_text: Option<String>,
    pub tool_call: Option<ParsedToolCall>,
    pub done: bool,
    pub error: Option<String>,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct ToolResult {
    pub ok: bool,
    pub summary: String,
    pub requires_approval: bool,
    pub approval_reason: Option<String>,
    pub data: Option<serde_json::Value>,
}
