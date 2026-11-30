use crate::types::{NormalizedPoint, ScreenContextPayload, UiaElementSummary};
use crate::uia;
use base64::{engine::general_purpose::STANDARD as BASE64, Engine as _};
use image::{imageops::FilterType, DynamicImage};
use std::io::Cursor;
use xcap::Monitor;

pub fn capture_screen_and_uia(max_edge: u32, overlay: Option<(i32, i32, u32, u32)>) -> Result<ScreenContextPayload, String> {
    let monitors = Monitor::all().map_err(|e| format!("Monitor enumeration failed: {e}"))?;
    let rects: Vec<_> = monitors.iter().map(|m| (m.x(), m.y(), m.width(), m.height())).collect();
    let primary = monitors
        .into_iter()
        .nth(overlay.and_then(|o| rects.iter().position(|r| *r == o)).unwrap_or_else(|| pick_monitor(cursor_px(), &rects)))
        .ok_or_else(|| "No monitors detected".to_string())?;

    let origin_x = primary.x();
    let origin_y = primary.y();
    let width_px = primary.width();
    let height_px = primary.height();
    let scale_factor = primary.scale_factor() as f64;

    let rgba = primary
        .capture_image()
        .map_err(|e| format!("Screen capture failed: {e}"))?;

    let dyn_img = DynamicImage::ImageRgba8(rgba);
    let clamped_edge = max_edge.clamp(512, 2048);
    let resized = if dyn_img.width() > clamped_edge || dyn_img.height() > clamped_edge {
        dyn_img.resize(clamped_edge, clamped_edge, FilterType::Triangle)
    } else {
        dyn_img
    };

    let mut jpeg_bytes = Vec::new();
    let mut cursor = Cursor::new(&mut jpeg_bytes);
    resized
        .to_rgb8()
        .write_to(&mut cursor, image::ImageFormat::Jpeg)
        .map_err(|e| format!("JPEG encoding failed: {e}"))?;

    let screenshot_base64 = BASE64.encode(&jpeg_bytes);
    let cursor_norm = current_cursor_normalized(origin_x, origin_y, width_px, height_px);
    let (active_window_title, uia_elements): (String, Vec<UiaElementSummary>) =
        uia::collect_top_controls(origin_x, origin_y, width_px, height_px, &cursor_norm);

    Ok(ScreenContextPayload {
        screenshot_base64,
        width_px,
        height_px,
        origin_x,
        origin_y,
        scale_factor,
        active_window_title,
        cursor_norm,
        uia_elements,
    })
}

/// Index of the monitor containing the cursor; 0 when it is off every monitor.
pub fn pick_monitor(cursor: (i32, i32), monitors: &[(i32, i32, u32, u32)]) -> usize {
    monitors
        .iter()
        .position(|&(x, y, w, h)| {
            cursor.0 >= x && cursor.0 < x + w as i32 && cursor.1 >= y && cursor.1 < y + h as i32
        })
        .unwrap_or(0)
}

pub fn to_norm(px: i32, py: i32, origin: (i32, i32), size: (u32, u32)) -> NormalizedPoint {
    NormalizedPoint {
        x: (((px - origin.0) as f64 / size.0.max(1) as f64) * 1000.0).clamp(0.0, 1000.0),
        y: (((py - origin.1) as f64 / size.1.max(1) as f64) * 1000.0).clamp(0.0, 1000.0),
    }
}

/// Monitor rect (physical px) under the cursor, for placing the overlay.
pub fn monitor_under_cursor() -> Option<(i32, i32, u32, u32)> {
    let rects: Vec<_> = Monitor::all()
        .ok()?
        .iter()
        .map(|m| (m.x(), m.y(), m.width(), m.height()))
        .collect();
    rects.get(pick_monitor(cursor_px(), &rects)).copied()
}

#[cfg(windows)]
pub fn cursor_px() -> (i32, i32) {
    use windows::Win32::Foundation::POINT;
    use windows::Win32::UI::WindowsAndMessaging::GetCursorPos;
    let mut pt = POINT { x: 0, y: 0 };
    unsafe {
        let _ = GetCursorPos(&mut pt);
    }
    (pt.x, pt.y)
}

#[cfg(not(windows))]
pub fn cursor_px() -> (i32, i32) {
    (0, 0)
}

pub fn current_cursor_normalized(origin_x: i32, origin_y: i32, width_px: u32, height_px: u32) -> NormalizedPoint {
    let (x, y) = cursor_px();
    to_norm(x, y, (origin_x, origin_y), (width_px, height_px))
}

#[cfg(test)]
mod tests {
    use super::*;

    const MONS: [(i32, i32, u32, u32); 2] = [(0, 0, 1920, 1080), (-2880, 0, 2880, 1620)];

    #[test]
    fn picks_monitor_left_of_primary() {
        assert_eq!(pick_monitor((-100, 500), &MONS), 1);
        assert_eq!(pick_monitor((5000, 5000), &MONS), 0);
    }

    #[test]
    fn normalizes_negative_origin_and_clamps() {
        let p = to_norm(-1440, 810, (-2880, 0), (2880, 1620));
        assert_eq!((p.x, p.y), (500.0, 500.0));
        assert_eq!(to_norm(9999, 0, (-2880, 0), (2880, 1620)).x, 1000.0);
    }
}

