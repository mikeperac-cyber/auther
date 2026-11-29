#![cfg_attr(not(debug_assertions), windows_subsystem = "windows")]

mod audio;
mod capture;
mod coder_tools;
mod foreground;
mod llm_router;
mod os_control;
mod overlay;
mod types;
mod uia;
mod web_tools;

use crate::overlay::OverlayHitState;
use crate::types::{
    AudioConfig, ChatTurnRequest, DiscoveredServer, PixelRect, ProviderProfile, SafetyMode,
    ScreenContextPayload, ToolResult,
};
use std::sync::Arc;
use tauri::{
    menu::{Menu, MenuItem},
    tray::TrayIconBuilder,
    AppHandle, Emitter, Manager, State,
};
use tauri_plugin_global_shortcut::{Code, GlobalShortcutExt, Modifiers, Shortcut, ShortcutState};

#[tauri::command]
fn get_profiles() -> Vec<ProviderProfile> {
    llm_router::load_profiles()
}

#[tauri::command]
fn save_profile(profile: ProviderProfile, api_key: Option<String>) -> Result<(), String> {
    llm_router::save_profile(profile, api_key)
}

#[tauri::command]
fn delete_profile(profile_id: String) -> Result<(), String> {
    llm_router::delete_profile(&profile_id)
}

#[tauri::command]
async fn probe_local_servers() -> Vec<DiscoveredServer> {
    llm_router::probe_local_servers().await
}

#[tauri::command]
async fn fetch_models(profile_id: String) -> Result<Vec<String>, String> {
    let profiles = llm_router::load_profiles();
    let profile = profiles
        .into_iter()
        .find(|p| p.id == profile_id)
        .ok_or_else(|| "Profile not found".to_string())?;
    let api_key = llm_router::get_api_key(&profile.id);
    llm_router::fetch_models(
        &profile.base_url,
        api_key.as_deref(),
        &profile.custom_headers,
    )
    .await
}

#[tauri::command]
fn capture_screen_and_uia(
    state: State<'_, Arc<OverlayHitState>>,
    max_edge: u32,
) -> Result<ScreenContextPayload, String> {
    // Same monitor the overlay sits on, so screenshot coords match the drawing surface.
    let overlay = state.monitor_rect.lock().ok().and_then(|m| *m);
    capture::capture_screen_and_uia(max_edge, overlay)
}

#[tauri::command]
async fn stream_chat_turn(app: AppHandle, request: ChatTurnRequest) -> Result<String, String> {
    llm_router::stream_chat_turn(app, request).await
}

#[tauri::command]
async fn execute_tool_call(
    app: AppHandle,
    tool_name: String,
    args_json: String,
    safety_mode: SafetyMode,
) -> Result<ToolResult, String> {
    if safety_mode == SafetyMode::TutorOnly
        && !matches!(
            tool_name.as_str(),
            "draw_on_screen" | "manage_notepad" | "pin_companion_cursor"
        )
    {
        return Ok(ToolResult {
            ok: false,
            summary: format!("Tutor-Only safety mode blocked OS tool '{tool_name}'"),
            requires_approval: false,
            approval_reason: None,
            data: None,
        });
    }

    match tool_name.as_str() {
        "open_or_focus_app" => os_control::open_or_focus_app(&args_json),
        "click_ui_element" => os_control::click_ui_element(&app, &args_json),
        "type_text_or_hotkey" => os_control::type_text_or_hotkey(&args_json),
        "switch_screen_or_window" => os_control::switch_screen_or_window(&args_json),
        "google_search" => web_tools::google_search(&args_json).await,
        "create_windows_shortcut" => os_control::create_windows_shortcut(&args_json),
        "create_files_or_code" => coder_tools::create_files_or_code(&args_json, &safety_mode),
        _ => Ok(ToolResult {
            ok: true,
            summary: format!("Frontend-handled tool '{tool_name}'"),
            requires_approval: false,
            approval_reason: None,
            data: None,
        }),
    }
}

#[tauri::command]
fn set_escape_hotkey(app: AppHandle, enabled: bool) -> Result<(), String> {
    let gs = app.global_shortcut();
    let esc = Shortcut::new(None, Code::Escape);
    if !enabled {
        if gs.is_registered(esc) {
            gs.unregister(esc).map_err(|e| e.to_string())?;
        }
        return Ok(());
    }
    if gs.is_registered(esc) {
        return Ok(());
    }
    gs.on_shortcut(esc, |app, _s, event| {
        if event.state == ShortcutState::Pressed {
            let _ = app.emit("aether://hotkey-escape", serde_json::json!({}));
        }
    })
    .map_err(|e| e.to_string())
}

#[tauri::command]
fn get_foreground_signature() -> foreground::ForegroundSignature {
    foreground::get_foreground_signature()
}

#[tauri::command]
fn cancel_chat_turn(turn_id: String) -> Result<(), String> {
    llm_router::cancel_turn(turn_id);
    Ok(())
}

#[tauri::command]
fn save_secret(key_id: String, value: String) -> Result<(), String> {
    llm_router::save_secret(&key_id, &value)
}

#[tauri::command]
fn set_overlay_interactive_rects(
    window: tauri::WebviewWindow,
    state: State<'_, Arc<OverlayHitState>>,
    rects: Vec<PixelRect>,
) -> Result<(), String> {
    if let Ok(mut g) = state.css_rects.lock() {
        *g = rects;
    }
    overlay::reproject_rects(&window, &state);
    Ok(())
}

#[tauri::command]
fn interrupt_all(app: AppHandle) -> Result<(), String> {
    let _ = app.emit("aether://hotkey-escape", serde_json::json!({}));
    Ok(())
}

/// Dedicated audio key if set, else the key of any saved Gemini profile (zero-config voice).
fn audio_key(profile_id: &str) -> Option<String> {
    llm_router::get_api_key(profile_id).filter(|k| !k.trim().is_empty()).or_else(|| {
        llm_router::load_profiles()
            .iter()
            .filter(|p| p.base_url.contains("generativelanguage"))
            .find_map(|p| llm_router::get_api_key(&p.id))
    })
}

#[tauri::command]
async fn speak_tts(
    profile_id: String,
    text: String,
    audio_config: AudioConfig,
) -> Result<Option<String>, String> {
    let api_key = audio_key(&profile_id);
    audio::speak_tts(text, audio_config, api_key).await
}

#[tauri::command]
async fn transcribe_audio(
    profile_id: String,
    audio_base64: String,
    audio_config: AudioConfig,
) -> Result<String, String> {
    let api_key = audio_key(&profile_id);
    audio::transcribe_audio(audio_base64, audio_config, api_key).await
}

#[tauri::command]
fn export_notepad_markdown(filename: String, content: String) -> Result<String, String> {
    coder_tools::export_notepad_markdown(&filename, &content)
}

fn main() {
    let hit_state = Arc::new(OverlayHitState::default());

    tauri::Builder::default()
        .manage(hit_state.clone())
        .plugin(tauri_plugin_global_shortcut::Builder::new().build())
        .setup(move |app| {
            let handle = app.handle().clone();
            overlay::configure_overlay_window(&handle, hit_state.clone());

            // Build System Tray Menu
            let i_voice = MenuItem::with_id(app, "activate_voice", "Activate Voice Agent (Alt+Space)", true, None::<&str>)?;
            let i_share = MenuItem::with_id(app, "toggle_screen_share", "Toggle Live Screen Share (Alt+S)", true, None::<&str>)?;
            let i_note = MenuItem::with_id(app, "new_notepad", "Open New Notepad", true, None::<&str>)?;
            let i_settings = MenuItem::with_id(app, "open_settings", "Providers & Settings", true, None::<&str>)?;
            let i_quit = MenuItem::with_id(app, "quit", "Quit", true, None::<&str>)?;
            let tray_menu = Menu::with_items(app, &[&i_voice, &i_share, &i_note, &i_settings, &i_quit])?;

            let _tray = TrayIconBuilder::new()
                .menu(&tray_menu)
                .on_menu_event(|app, event| {
                    let id = event.id.as_ref();
                    if id == "quit" {
                        app.exit(0);
                    } else {
                        let _ = app.emit("aether://tray-action", serde_json::json!({ "action": id }));
                    }
                })
                .build(app)?;

            // Register Global Shortcuts: Alt+Space, Alt+S (Esc only while active: set_escape_hotkey)
            let alt_space = Shortcut::new(Some(Modifiers::ALT), Code::Space);
            let alt_s = Shortcut::new(Some(Modifiers::ALT), Code::KeyS);

            let gs = app.global_shortcut();
            let _ = gs.on_shortcut(alt_space, |app, _s, event| {
                if event.state == ShortcutState::Pressed {
                    overlay::follow_cursor_monitor(app, &app.state::<Arc<OverlayHitState>>());
                    let _ = app.emit("aether://hotkey-wake", serde_json::json!({ "mode": "voice" }));
                }
            });
            let _ = gs.on_shortcut(alt_s, |app, _s, event| {
                if event.state == ShortcutState::Pressed {
                    let _ = app.emit("aether://hotkey-screen-share-toggle", serde_json::json!({}));
                }
            });

            Ok(())
        })
        .invoke_handler(tauri::generate_handler![
            get_profiles,
            save_profile,
            delete_profile,
            probe_local_servers,
            fetch_models,
            capture_screen_and_uia,
            stream_chat_turn,
            cancel_chat_turn,
            get_foreground_signature,
            set_escape_hotkey,
            save_secret,
            execute_tool_call,
            set_overlay_interactive_rects,
            interrupt_all,
            speak_tts,
            transcribe_audio,
            export_notepad_markdown
        ])
        .run(tauri::generate_context!())
        .expect("error while running AetherCursor");
}
