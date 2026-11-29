use crate::types::ToolResult;
use serde::Deserialize;
use std::path::PathBuf;
use tauri::{AppHandle, Emitter};

#[derive(Debug, Deserialize)]
pub struct OpenAppArgs {
    pub app_name: String,
    #[serde(default)]
    pub args: Vec<String>,
}

#[derive(Debug, Deserialize)]
pub struct ClickArgs {
    pub target_name: Option<String>,
    pub x: Option<f64>,
    pub y: Option<f64>,
    pub button: Option<String>,
}

#[derive(Debug, Deserialize)]
pub struct TypeOrHotkeyArgs {
    pub text: Option<String>,
    pub keys: Option<Vec<String>>,
}

#[derive(Debug, Deserialize)]
pub struct SwitchWindowArgs {
    pub mode: String,
    pub target: Option<String>,
}

#[derive(Debug, Deserialize)]
pub struct CreateShortcutArgs {
    pub name: String,
    pub target: String,
    pub arguments: Option<String>,
    pub hotkey: Option<String>,
    pub location: String,
}

fn resolve_known_app(app_name: &str) -> String {
    match app_name.trim().to_lowercase().as_str() {
        "chrome" | "google chrome" => "chrome.exe".to_string(),
        "edge" | "msedge" => "msedge.exe".to_string(),
        "code" | "vscode" | "vs code" => "code".to_string(),
        "flstudio" | "fl studio" => "FL64.exe".to_string(),
        "claude" | "claudecode" | "claude code" => "claude".to_string(),
        "explorer" | "file explorer" => "explorer.exe".to_string(),
        "wt" | "terminal" | "windows terminal" => "wt.exe".to_string(),
        "notepad" => "notepad.exe".to_string(),
        "calc" | "calculator" => "calc.exe".to_string(),
        other => other.to_string(),
    }
}

pub fn open_or_focus_app(args_json: &str) -> Result<ToolResult, String> {
    let args: OpenAppArgs =
        serde_json::from_str(args_json).map_err(|e| format!("Invalid open_or_focus_app args: {e}"))?;
    let exe = resolve_known_app(&args.app_name);

    #[cfg(windows)]
    {
        use std::ffi::OsStr;
        use std::os::windows::ffi::OsStrExt;
        use windows::core::PCWSTR;
        use windows::Win32::UI::Shell::ShellExecuteW;
        use windows::Win32::UI::WindowsAndMessaging::SW_SHOWNORMAL;

        let op: Vec<u16> = OsStr::new("open").encode_wide().chain(Some(0)).collect();
        let file: Vec<u16> = OsStr::new(&exe).encode_wide().chain(Some(0)).collect();
        let joined_args = args.args.join(" ");
        let params: Vec<u16> = OsStr::new(&joined_args).encode_wide().chain(Some(0)).collect();

        unsafe {
            let _ = ShellExecuteW(
                None,
                PCWSTR(op.as_ptr()),
                PCWSTR(file.as_ptr()),
                if joined_args.is_empty() {
                    PCWSTR::null()
                } else {
                    PCWSTR(params.as_ptr())
                },
                PCWSTR::null(),
                SW_SHOWNORMAL,
            );
        }
    }

    #[cfg(not(windows))]
    {
        let _ = (&exe, &args.args);
    }

    Ok(ToolResult {
        ok: true,
        summary: format!("Launched or focused {exe}"),
        requires_approval: false,
        approval_reason: None,
        data: Some(serde_json::json!({ "app": exe, "args": args.args })),
    })
}

pub fn click_ui_element(app: &AppHandle, args_json: &str) -> Result<ToolResult, String> {
    let args: ClickArgs =
        serde_json::from_str(args_json).map_err(|e| format!("Invalid click_ui_element args: {e}"))?;
    let button = args.button.unwrap_or_else(|| "left".to_string());
    let nx = args.x.unwrap_or(500.0).clamp(0.0, 1000.0);
    let ny = args.y.unwrap_or(500.0).clamp(0.0, 1000.0);

    // Detach companion cursor to target and emit 220ms target-lock ring flash before executing real OS click
    let _ = app.emit(
        "aether://ai-cursor-move",
        serde_json::json!({
            "x": nx,
            "y": ny,
            "activity": "clicking",
            "label": args.target_name.clone().unwrap_or_else(|| format!("Click ({button})"))
        }),
    );
    let _ = app.emit(
        "aether://cursor-target-flash",
        serde_json::json!({ "x": nx, "y": ny, "button": button }),
    );
    std::thread::sleep(std::time::Duration::from_millis(220));

    #[cfg(windows)]
    {
        use crate::overlay::OverlayHitState;
        use std::sync::Arc;
        use tauri::Manager;
        use windows::Win32::UI::Input::KeyboardAndMouse::{
            SendInput, INPUT, INPUT_0, INPUT_MOUSE, MOUSEEVENTF_LEFTDOWN, MOUSEEVENTF_LEFTUP,
            MOUSEEVENTF_RIGHTDOWN, MOUSEEVENTF_RIGHTUP, MOUSEINPUT,
        };
        use windows::Win32::UI::WindowsAndMessaging::{GetSystemMetrics, SetCursorPos, SM_CXSCREEN, SM_CYSCREEN};

        // Coordinates are relative to the monitor the overlay covers; pixels = origin + n/1000 * size.
        let state = app.state::<Arc<OverlayHitState>>();
        let (ox, oy, w, h) = state.monitor_rect.lock().ok().and_then(|m| *m).unwrap_or((
            0,
            0,
            unsafe { GetSystemMetrics(SM_CXSCREEN) }.max(1) as u32,
            unsafe { GetSystemMetrics(SM_CYSCREEN) }.max(1) as u32,
        ));
        let px = ox + ((nx / 1000.0) * w as f64).round() as i32;
        let py = oy + ((ny / 1000.0) * h as f64).round() as i32;

        // The overlay must be click-through at the target, or the click lands on our own panels.
        if let Ok(mut t) = state.through_until.lock() {
            *t = Some(std::time::Instant::now() + std::time::Duration::from_millis(1500));
        }
        unsafe {
            let _ = SetCursorPos(px, py);
        }
        std::thread::sleep(std::time::Duration::from_millis(80)); // let the hit-test thread flip the window style

        let (down_flag, up_flag) = if button == "right" {
            (MOUSEEVENTF_RIGHTDOWN, MOUSEEVENTF_RIGHTUP)
        } else {
            (MOUSEEVENTF_LEFTDOWN, MOUSEEVENTF_LEFTUP)
        };
        let mk = |flags| INPUT {
            r#type: INPUT_MOUSE,
            Anonymous: INPUT_0 {
                mi: MOUSEINPUT { dx: 0, dy: 0, mouseData: 0, dwFlags: flags, time: 0, dwExtraInfo: 0 },
            },
        };
        let mut inputs = vec![mk(down_flag), mk(up_flag)];
        if button == "double" {
            inputs.extend([mk(down_flag), mk(up_flag)]);
        }
        unsafe {
            SendInput(&inputs, std::mem::size_of::<INPUT>() as i32);
        }
    }

    Ok(ToolResult {
        ok: true,
        summary: format!(
            "Executed {button} click at ({:.0}, {:.0}){}",
            nx,
            ny,
            args.target_name
                .as_ref()
                .map(|t| format!(" on '{t}'"))
                .unwrap_or_default()
        ),
        requires_approval: false,
        approval_reason: None,
        data: Some(serde_json::json!({ "x": nx, "y": ny, "button": button })),
    })
}

pub fn type_text_or_hotkey(args_json: &str) -> Result<ToolResult, String> {
    let args: TypeOrHotkeyArgs = serde_json::from_str(args_json)
        .map_err(|e| format!("Invalid type_text_or_hotkey args: {e}"))?;

    #[cfg(windows)]
    {
        use windows::Win32::UI::Input::KeyboardAndMouse::{
            SendInput, INPUT, INPUT_0, INPUT_KEYBOARD, KEYBDINPUT, KEYEVENTF_KEYUP,
            KEYEVENTF_UNICODE, VIRTUAL_KEY, VK_CONTROL, VK_LWIN, VK_MENU, VK_RETURN, VK_SHIFT,
            VK_TAB,
        };

        if let Some(text) = &args.text {
            let mut inputs = Vec::new();
            for ch in text.encode_utf16() {
                inputs.push(INPUT {
                    r#type: INPUT_KEYBOARD,
                    Anonymous: INPUT_0 {
                        ki: KEYBDINPUT {
                            wVk: VIRTUAL_KEY(0),
                            wScan: ch,
                            dwFlags: KEYEVENTF_UNICODE,
                            time: 0,
                            dwExtraInfo: 0,
                        },
                    },
                });
                inputs.push(INPUT {
                    r#type: INPUT_KEYBOARD,
                    Anonymous: INPUT_0 {
                        ki: KEYBDINPUT {
                            wVk: VIRTUAL_KEY(0),
                            wScan: ch,
                            dwFlags: KEYEVENTF_UNICODE | KEYEVENTF_KEYUP,
                            time: 0,
                            dwExtraInfo: 0,
                        },
                    },
                });
            }
            if !inputs.is_empty() {
                unsafe {
                    SendInput(&inputs, std::mem::size_of::<INPUT>() as i32);
                }
            }
        }

        if let Some(keys) = &args.keys {
            let vks: Vec<VIRTUAL_KEY> = keys
                .iter()
                .filter_map(|k| match k.to_lowercase().as_str() {
                    "ctrl" | "control" => Some(VK_CONTROL),
                    "alt" => Some(VK_MENU),
                    "shift" => Some(VK_SHIFT),
                    "win" | "meta" | "super" => Some(VK_LWIN),
                    "enter" | "return" => Some(VK_RETURN),
                    "tab" => Some(VK_TAB),
                    s if s.len() == 1 => {
                        let b = s.as_bytes()[0].to_ascii_uppercase();
                        Some(VIRTUAL_KEY(b as u16))
                    }
                    _ => None,
                })
                .collect();

            let mut inputs = Vec::new();
            for vk in &vks {
                inputs.push(INPUT {
                    r#type: INPUT_KEYBOARD,
                    Anonymous: INPUT_0 {
                        ki: KEYBDINPUT {
                            wVk: *vk,
                            wScan: 0,
                            dwFlags: Default::default(),
                            time: 0,
                            dwExtraInfo: 0,
                        },
                    },
                });
            }
            for vk in vks.iter().rev() {
                inputs.push(INPUT {
                    r#type: INPUT_KEYBOARD,
                    Anonymous: INPUT_0 {
                        ki: KEYBDINPUT {
                            wVk: *vk,
                            wScan: 0,
                            dwFlags: KEYEVENTF_KEYUP,
                            time: 0,
                            dwExtraInfo: 0,
                        },
                    },
                });
            }
            if !inputs.is_empty() {
                unsafe {
                    SendInput(&inputs, std::mem::size_of::<INPUT>() as i32);
                }
            }
        }
    }

    Ok(ToolResult {
        ok: true,
        summary: format!(
            "Dispatched keyboard input{}",
            args.keys
                .as_ref()
                .map(|k| format!(" [{}]", k.join("+")))
                .unwrap_or_default()
        ),
        requires_approval: false,
        approval_reason: None,
        data: Some(serde_json::json!({ "text": args.text, "keys": args.keys })),
    })
}

pub fn switch_screen_or_window(args_json: &str) -> Result<ToolResult, String> {
    let args: SwitchWindowArgs = serde_json::from_str(args_json)
        .map_err(|e| format!("Invalid switch_screen_or_window args: {e}"))?;

    match args.mode.as_str() {
        "virtual_desktop_next" => {
            let _ = type_text_or_hotkey(r#"{"keys":["Win","Ctrl","Right"]}"#);
        }
        "virtual_desktop_prev" => {
            let _ = type_text_or_hotkey(r#"{"keys":["Win","Ctrl","Left"]}"#);
        }
        "move_monitor" => {
            let _ = type_text_or_hotkey(r#"{"keys":["Win","Shift","Right"]}"#);
        }
        _ => {
            if let Some(target) = &args.target {
                let _ = open_or_focus_app(
                    &serde_json::json!({ "app_name": target }).to_string(),
                );
            }
        }
    }

    Ok(ToolResult {
        ok: true,
        summary: format!("Switched screen/window mode: {}", args.mode),
        requires_approval: false,
        approval_reason: None,
        data: Some(serde_json::json!({ "mode": args.mode, "target": args.target })),
    })
}

pub fn create_windows_shortcut(args_json: &str) -> Result<ToolResult, String> {
    let args: CreateShortcutArgs = serde_json::from_str(args_json)
        .map_err(|e| format!("Invalid create_windows_shortcut args: {e}"))?;

    let safe_name: String = args
        .name
        .chars()
        .filter(|c| c.is_alphanumeric() || *c == ' ' || *c == '-' || *c == '_')
        .collect();
    if safe_name.trim().is_empty() {
        return Err("Shortcut name must contain alphanumeric characters".to_string());
    }

    let base_dir: PathBuf = if args.location == "start_menu" {
        dirs::data_dir()
            .unwrap_or_else(|| PathBuf::from("."))
            .join("Microsoft/Windows/Start Menu/Programs")
    } else {
        dirs::desktop_dir().unwrap_or_else(|| PathBuf::from("."))
    };

    let lnk_path = base_dir.join(format!("{}.lnk", safe_name.trim()));

    #[cfg(windows)]
    {
        use std::process::Command;
        let ps_script = format!(
            "$ws = New-Object -ComObject WScript.Shell; $s = $ws.CreateShortcut('{}'); $s.TargetPath = '{}'; {} {} $s.Save()",
            lnk_path.display().to_string().replace('\'', "''"),
            args.target.replace('\'', "''"),
            args.arguments
                .as_ref()
                .map(|a| format!("$s.Arguments = '{}';", a.replace('\'', "''")))
                .unwrap_or_default(),
            args.hotkey
                .as_ref()
                .map(|h| format!("$s.Hotkey = '{}';", h.replace('\'', "''")))
                .unwrap_or_default()
        );
        let status = Command::new("powershell")
            .args(["-NoProfile", "-Command", &ps_script])
            .status()
            .map_err(|e| format!("Failed to invoke shortcut creation: {e}"))?;
        if !status.success() {
            return Err("PowerShell shortcut creation returned non-zero status".to_string());
        }
    }

    Ok(ToolResult {
        ok: true,
        summary: format!("Created Windows shortcut at {}", lnk_path.display()),
        requires_approval: false,
        approval_reason: None,
        data: Some(serde_json::json!({
            "path": lnk_path.to_string_lossy(),
            "target": args.target,
            "hotkey": args.hotkey
        })),
    })
}
