use serde::Serialize;

#[derive(Serialize, Default)]
#[serde(rename_all = "camelCase")]
pub struct ForegroundSignature {
    pub window_title: String,
    pub focused_name: String,
}

/// Cheap (no pixels) fingerprint of what the user is looking at; polled during guides.
#[cfg(windows)]
pub fn get_foreground_signature() -> ForegroundSignature {
    use windows::Win32::UI::WindowsAndMessaging::{GetForegroundWindow, GetWindowTextW};
    let mut buf = [0u16; 512];
    let len = unsafe { GetWindowTextW(GetForegroundWindow(), &mut buf) };
    let focused_name = uiautomation::UIAutomation::new()
        .and_then(|a| a.get_focused_element())
        .and_then(|e| e.get_name())
        .unwrap_or_default();
    ForegroundSignature {
        window_title: String::from_utf16_lossy(&buf[..len.max(0) as usize]),
        focused_name,
    }
}

#[cfg(not(windows))]
pub fn get_foreground_signature() -> ForegroundSignature {
    ForegroundSignature::default()
}
