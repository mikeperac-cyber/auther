use crate::types::PixelRect;
use std::sync::{Arc, Mutex};
use std::time::Duration;
use tauri::{AppHandle, Manager};

#[derive(Default)]
pub struct OverlayHitState {
    pub interactive_rects: Mutex<Vec<PixelRect>>,
    pub is_transparent: Mutex<bool>,
    /// Physical rect of the monitor the overlay currently covers.
    pub monitor_rect: Mutex<Option<(i32, i32, u32, u32)>>,
    /// Last rects from the frontend in CSS px, re-projected whenever the overlay moves.
    pub css_rects: Mutex<Vec<PixelRect>>,
    /// While set, the overlay stays click-through even over its own panels (so injected clicks reach other apps).
    pub through_until: Mutex<Option<std::time::Instant>>,
}

pub fn reproject_rects(window: &tauri::WebviewWindow, state: &OverlayHitState) {
    // Rects arrive already multiplied by the webview's devicePixelRatio (which includes
    // zoom/text scaling that window.scale_factor() misses), so only the origin is applied here.
    let scale = 1.0;
    // Client-area origin: a maximized window's outer rect includes an invisible -8px frame.
    let origin = window.inner_position().map(|p| (p.x, p.y)).unwrap_or((0, 0));
    let css = state.css_rects.lock().map(|r| r.clone()).unwrap_or_default();
    if let Ok(mut g) = state.interactive_rects.lock() {
        *g = css.iter().map(|r| to_physical(r, scale, origin)).collect();
        if std::env::var_os("AETHER_DEBUG_HIT").is_some() {
            eprintln!("hit: scale={scale} origin={origin:?} css={css:?} phys={g:?}");
        }
    }
}

/// DOM rects arrive in CSS px relative to the overlay; hit-testing needs physical screen px.
pub fn to_physical(r: &PixelRect, scale: f64, origin: (i32, i32)) -> PixelRect {
    PixelRect {
        x: origin.0 + (r.x as f64 * scale).round() as i32,
        y: origin.1 + (r.y as f64 * scale).round() as i32,
        w: (r.w as f64 * scale).round() as i32,
        h: (r.h as f64 * scale).round() as i32,
    }
}

/// Moves the overlay onto the monitor under the cursor (called on wake).
pub fn follow_cursor_monitor(app: &AppHandle, state: &OverlayHitState) {
    let Some(rect) = crate::capture::monitor_under_cursor() else { return };
    if let Some(w) = app.get_webview_window("overlay") {
        let already_there = w.current_monitor().ok().flatten().is_some_and(|m| {
            let (p, s) = (m.position(), m.size());
            (p.x, p.y, s.width, s.height) == rect
        });
        // Only move when the cursor is on another monitor. A window that exactly covers its monitor is treated
        // by Windows as fullscreen: the taskbar hides and the desktop stops updating, so stay 1px short.
        if !already_there {
            let _ = w.unmaximize(); // maximized windows ignore set_position
            let _ = w.set_position(tauri::PhysicalPosition::new(rect.0, rect.1));
            let _ = w.set_size(tauri::PhysicalSize::new(rect.2, rect.3.saturating_sub(1)));
        }
        reproject_rects(&w, state);
    }
    if let Ok(mut m) = state.monitor_rect.lock() {
        *m = Some(rect);
    }
}

#[cfg(windows)]
pub fn configure_overlay_window(app: &AppHandle, state: Arc<OverlayHitState>) {
    use tauri::Emitter;
    use windows::Win32::Foundation::{HWND, POINT};
    use windows::Win32::UI::WindowsAndMessaging::{
        GetCursorPos, GetForegroundWindow, GetSystemMetrics, GetWindowLongW, GetWindowRect, SetWindowLongW, GWL_EXSTYLE, SM_CXSCREEN,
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
            let debug = std::env::var_os("AETHER_DEBUG_HIT").is_some();
            let mut tick: u64 = 0;
            loop {
                std::thread::sleep(Duration::from_millis(22));
                let mut pt = POINT { x: 0, y: 0 };
                let ok = unsafe { GetCursorPos(&mut pt).is_ok() };
                if !ok {
                    continue;
                }

                if pt.x != last_pt.x || pt.y != last_pt.y {
                    last_pt = pt;
                    let (ox, oy, w, h) = state.monitor_rect.lock().ok().and_then(|m| *m).unwrap_or((
                        0,
                        0,
                        unsafe { GetSystemMetrics(SM_CXSCREEN) }.max(1) as u32,
                        unsafe { GetSystemMetrics(SM_CYSCREEN) }.max(1) as u32,
                    ));
                    let n = crate::capture::to_norm(pt.x, pt.y, (ox, oy), (w, h));
                    let (nx, ny) = (n.x, n.y);
                    let _ = app_handle.emit(
                        "aether://os-cursor-move",
                        serde_json::json!({ "x": nx, "y": ny }),
                    );
                }

                let forced_through = state
                    .through_until
                    .lock()
                    .map(|g| g.map_or(false, |t| std::time::Instant::now() < t))
                    .unwrap_or(false);
                let hit = !forced_through && state
                    .interactive_rects
                    .lock()
                    .map(|rects| {
                        rects.iter().any(|r| {
                            pt.x >= r.x && pt.x <= r.x + r.w && pt.y >= r.y && pt.y <= r.y + r.h
                        })
                    })
                    .unwrap_or(false);

                let want_transparent = !hit;
                tick += 1;
                if debug && tick % 45 == 0 {
                    unsafe {
                        let mut r = windows::Win32::Foundation::RECT::default();
                        let _ = GetWindowRect(hwnd, &mut r);
                        eprintln!(
                            "tick: cursor=({},{}) hit={hit} forced={forced_through} want_transparent={want_transparent} style_transparent={} overlay_is_foreground={} rect=({},{},{},{})",
                            pt.x, pt.y,
                            GetWindowLongW(hwnd, GWL_EXSTYLE) as u32 & WS_EX_TRANSPARENT.0 != 0,
                            GetForegroundWindow() == hwnd,
                            r.left, r.top, r.right, r.bottom
                        );
                    }
                }
                // Read the real style every tick: moving/showing the window can reset it behind our back,
                // which left the overlay swallowing clicks while a cached flag said "transparent".
                unsafe {
                    let ex_style = GetWindowLongW(hwnd, GWL_EXSTYLE) as u32;
                    let is_transparent = ex_style & WS_EX_TRANSPARENT.0 != 0;
                    if is_transparent != want_transparent {
                        let updated = if want_transparent {
                            ex_style | WS_EX_TRANSPARENT.0
                        } else {
                            ex_style & !WS_EX_TRANSPARENT.0
                        };
                        let _ = SetWindowLongW(hwnd, GWL_EXSTYLE, updated as i32);
                    }
                }
                if let Ok(mut g) = state.is_transparent.lock() {
                    *g = want_transparent;
                }
            }
        });
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn css_rect_to_physical_at_150_percent_on_left_monitor() {
        let r = to_physical(&PixelRect { x: 10, y: 20, w: 100, h: 50 }, 1.5, (-2880, 0));
        assert_eq!((r.x, r.y, r.w, r.h), (-2865, 30, 150, 75));
        let same = to_physical(&PixelRect { x: 10, y: 20, w: 100, h: 50 }, 1.0, (0, 0));
        assert_eq!((same.x, same.y, same.w, same.h), (10, 20, 100, 50));
    }
}

#[cfg(not(windows))]
pub fn configure_overlay_window(_app: &AppHandle, _state: Arc<OverlayHitState>) {}
