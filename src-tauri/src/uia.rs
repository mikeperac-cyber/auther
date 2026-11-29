use crate::types::{NormalizedPoint, NormalizedRect, UiaElementSummary};

#[cfg(windows)]
pub fn collect_top_controls(
    origin_x: i32,
    origin_y: i32,
    width_px: u32,
    height_px: u32,
    cursor_norm: &NormalizedPoint,
) -> (String, Vec<UiaElementSummary>) {
    use uiautomation::types::TreeScope;
    use uiautomation::{UIAutomation, UIElement};

    let automation = match UIAutomation::new() {
        Ok(a) => a,
        Err(_) => return ("Desktop".to_string(), Vec::new()),
    };

    let focused: Option<UIElement> = automation
        .get_focused_element()
        .ok()
        .or_else(|| automation.get_root_element().ok());

    let root = match focused {
        Some(el) => el,
        None => return ("Desktop".to_string(), Vec::new()),
    };

    let active_title = root.get_name().unwrap_or_else(|_| "Active Window".to_string());
    let walker = match automation.create_matcher() {
        Ok(m) => m.from(root).timeout(250),
        Err(_) => return (active_title, Vec::new()),
    };

    let mut collected = Vec::new();
    if let Ok(elements) = walker.find_all() {
        for (idx, el) in elements.into_iter().enumerate() {
            let name = el.get_name().unwrap_or_default().trim().to_string();
            let ctype = el
                .get_control_type()
                .map(|c| format!("{:?}", c))
                .unwrap_or_else(|_| "Control".to_string());

            let is_interactive = matches!(
                ctype.as_str(),
                "Button" | "Edit" | "Hyperlink" | "MenuItem" | "TabItem" | "CheckBox" | "ComboBox"
            );
            if name.is_empty() && !is_interactive {
                continue;
            }
            if let Ok(rect) = el.get_bounding_rectangle() {
                let rw = rect.get_width() as f64;
                let rh = rect.get_height() as f64;
                if rw <= 2.0 || rh <= 2.0 {
                    continue;
                }
                let nx = (((rect.get_left() - origin_x) as f64 / width_px.max(1) as f64) * 1000.0)
                    .clamp(0.0, 1000.0);
                let ny = (((rect.get_top() - origin_y) as f64 / height_px.max(1) as f64) * 1000.0)
                    .clamp(0.0, 1000.0);
                let nw = ((rw / width_px.max(1) as f64) * 1000.0).clamp(1.0, 1000.0);
                let nh = ((rh / height_px.max(1) as f64) * 1000.0).clamp(1.0, 1000.0);

                collected.push(UiaElementSummary {
                    id: format!("uia_{idx}"),
                    name: if name.is_empty() { ctype.clone() } else { name },
                    control_type: ctype,
                    rect: NormalizedRect {
                        x: nx,
                        y: ny,
                        w: nw,
                        h: nh,
                    },
                });
            }
        }
    }

    // Sort by proximity to cursor and cap at 40 interactive controls for fast local LLM inference
    collected.sort_by(|a, b| {
        let ax = a.rect.x + a.rect.w * 0.5;
        let ay = a.rect.y + a.rect.h * 0.5;
        let bx = b.rect.x + b.rect.w * 0.5;
        let by = b.rect.y + b.rect.h * 0.5;
        let da = (ax - cursor_norm.x).powi(2) + (ay - cursor_norm.y).powi(2);
        let db = (bx - cursor_norm.x).powi(2) + (by - cursor_norm.y).powi(2);
        da.partial_cmp(&db).unwrap_or(std::cmp::Ordering::Equal)
    });
    collected.truncate(40);

    (active_title, collected)
}

#[cfg(not(windows))]
pub fn collect_top_controls(
    _origin_x: i32,
    _origin_y: i32,
    _width_px: u32,
    _height_px: u32,
    _cursor_norm: &NormalizedPoint,
) -> (String, Vec<UiaElementSummary>) {
    ("Desktop".to_string(), Vec::new())
}
