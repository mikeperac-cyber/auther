use crate::types::PixelRect;
use std::sync::{Arc, Mutex};
use std::time::Duration;
use tauri::{AppHandle, Manager};

#[derive(Default)]
pub struct OverlayHitState {
    pub interactive_rects: Mutex<Vec<PixelRect>>,
    pub is_transparent: Mutex<bool>,
}

pub fn update_interactive_rects(state: &Arc<OverlayHitState>, rects: Vec<PixelRect>) {
    if let Ok(mut guard) = state.interactive_rects.lock() {
        *guard = rects;
    }
}

#[cfg(windows)]
pub fn configure_overlay_window(app: &AppHandle, state: Arc<OverlayHitState>) {
    use tauri::Emitter;
    use windows::Win32::Foundation::{HWND, POINT};
    use windows::Win32::UI::WindowsAndMessaging::{
        GetCursorPos, GetSystemMetrics, GetWindowLongW, SetWindowLongW, GWL_EXSTYLE, SM_CXSCREEN,
        SM_CYSCREEN, WS_EX_LAYERED, WS_EX_TOOLWINDOW, WS_EX_TRANSPARENT,
    };

    if let Some(window) = app.get_webview_window("overlay") {
        let raw_hwnd = match window.hwnd() {
            Ok(h) => h.0 as isize,
            Err(_) => return,
        };
        unsafe {
            let hwnd = HWND(raw_hwnd as *mut core::ffi::c_void);
            let ex_style = GetWindowLongW(hwnd, GWL_EXSTYLE) as u32;
            let new_style =
                ex_style | WS_EX_LAYERED.0 | WS_EX_TRANSPARENT.0 | WS_EX_TOOLWINDOW.0;
            let _ = SetWindowLongW(hwnd, GWL_EXSTYLE, new_style as i32);
        }

        if let Ok(mut t) = state.is_transparent.lock() {
            *t = true;
        }

        let app_handle = app.clone();
        // ~45Hz dynamic hit-test + global OS cursor streaming so the companion cursor follows across any window
        std::thread::spawn(move || {
            // HWND isn't Send; rebuild it inside the thread from the raw handle.
            let hwnd = HWND(raw_hwnd as *mut core::ffi::c_void);
            let mut last_pt = POINT { x: -1, y: -1 };
            loop {
                std::thread::sleep(Duration::from_millis(22));
                let mut pt = POINT { x: 0, y: 0 };
                let ok = unsafe { GetCursorPos(&mut pt).is_ok() };
                if !ok {
                    continue;
                }

                if pt.x != last_pt.x || pt.y != last_pt.y {
                    last_pt = pt;
                    let screen_w = unsafe { GetSystemMetrics(SM_CXSCREEN) }.max(1) as f64;
                    let screen_h = unsafe { GetSystemMetrics(SM_CYSCREEN) }.max(1) as f64;
                    let nx = ((pt.x as f64 / screen_w) * 1000.0).clamp(0.0, 1000.0);
                    let ny = ((pt.y as f64 / screen_h) * 1000.0).clamp(0.0, 1000.0);
                    let _ = app_handle.emit(
                        "aether://os-cursor-move",
                        serde_json::json!({ "x": nx, "y": ny }),
                    );
                }

                let hit = state
                    .interactive_rects
                    .lock()
                    .map(|rects| {
                        rects.iter().any(|r| {
                            pt.x >= r.x && pt.x <= r.x + r.w && pt.y >= r.y && pt.y <= r.y + r.h
                        })
                    })
                    .unwrap_or(false);

                let want_transparent = !hit;
                let currently_transparent = state
                    .is_transparent
                    .lock()
                    .map(|g| *g)
                    .unwrap_or(true);

                if want_transparent != currently_transparent {
                    unsafe {
                        let ex_style = GetWindowLongW(hwnd, GWL_EXSTYLE) as u32;
                        let updated = if want_transparent {
                            ex_style | WS_EX_TRANSPARENT.0
                        } else {
                            ex_style & !WS_EX_TRANSPARENT.0
                        };
                        let _ = SetWindowLongW(hwnd, GWL_EXSTYLE, updated as i32);
                    }
                    if let Ok(mut g) = state.is_transparent.lock() {
                        *g = want_transparent;
                    }
                }
            }
        });
    }
}

#[cfg(not(windows))]
pub fn configure_overlay_window(_app: &AppHandle, _state: Arc<OverlayHitState>) {}
