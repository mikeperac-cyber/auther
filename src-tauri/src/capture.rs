use crate::types::{NormalizedPoint, ScreenContextPayload, UiaElementSummary};
use crate::uia;
use base64::{engine::general_purpose::STANDARD as BASE64, Engine as _};
use image::{imageops::FilterType, DynamicImage};
use std::io::Cursor;
use xcap::Monitor;

pub fn capture_screen_and_uia(max_edge: u32) -> Result<ScreenContextPayload, String> {
    let monitors = Monitor::all().map_err(|e| format!("Monitor enumeration failed: {e}"))?;
    let primary = monitors
        .into_iter()
        .find(|m| m.is_primary())
        .or_else(|| Monitor::all().ok()?.into_iter().next())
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

#[cfg(windows)]
pub fn current_cursor_normalized(
    origin_x: i32,
    origin_y: i32,
    width_px: u32,
    height_px: u32,
) -> NormalizedPoint {
    use windows::Win32::Foundation::POINT;
    use windows::Win32::UI::WindowsAndMessaging::GetCursorPos;
    let mut pt = POINT { x: 0, y: 0 };
    unsafe {
        let _ = GetCursorPos(&mut pt);
    }
    let nx = (((pt.x - origin_x) as f64 / width_px.max(1) as f64) * 1000.0).clamp(0.0, 1000.0);
    let ny = (((pt.y - origin_y) as f64 / height_px.max(1) as f64) * 1000.0).clamp(0.0, 1000.0);
    NormalizedPoint { x: nx, y: ny }
}

#[cfg(not(windows))]
pub fn current_cursor_normalized(
    _origin_x: i32,
    _origin_y: i32,
    _width_px: u32,
    _height_px: u32,
) -> NormalizedPoint {
    NormalizedPoint { x: 500.0, y: 500.0 }
}
