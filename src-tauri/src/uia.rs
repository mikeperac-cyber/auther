use crate::types::{NormalizedPoint, NormalizedRect, UiaElementSummary};

#[cfg(windows)]
pub fn collect_top_controls(
    origin_x: i32,
    origin_y: i32,
    width_px: u32,
    height_px: u32,
    cursor_norm: &NormalizedPoint,
) -> (String, Vec<UiaElementSummary>) {
    use uiautomation::{UIAutomation, UIElement};

    let automation = match UIAutomation::new() {
        Ok(a) => a,
        Err(_) => return ("Desktop".to_string(), Vec::new()),
    };

    // Walk the foreground window, not the focused leaf (a leaf has no useful descendants).
    let fg = unsafe { windows::Win32::UI::WindowsAndMessaging::GetForegroundWindow() };
    let root: UIElement = match automation
        .element_from_handle(uiautomation::types::Handle::from(fg.0 as isize))
        .or_else(|_| automation.get_root_element())
    {
        Ok(el) => el,
        Err(_) => return ("Desktop".to_string(), Vec::new()),
    };

    let active_title = root.get_name().unwrap_or_else(|_| "Active Window".to_string());
    let walker = automation.create_matcher().from(root).timeout(250);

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
                    | "ListItem" | "TreeItem"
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

    let collected = rank_controls(collected, cursor_norm, 40);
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

/// Nearest-to-cursor first (by rect center), capped for small local models.
pub fn rank_controls(
    mut all: Vec<UiaElementSummary>,
    cursor: &NormalizedPoint,
    limit: usize,
) -> Vec<UiaElementSummary> {
    let dist = |e: &UiaElementSummary| {
        (e.rect.x + e.rect.w * 0.5 - cursor.x).powi(2) + (e.rect.y + e.rect.h * 0.5 - cursor.y).powi(2)
    };
    all.sort_by(|a, b| dist(a).partial_cmp(&dist(b)).unwrap_or(std::cmp::Ordering::Equal));
    all.truncate(limit);
    all
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::types::NormalizedRect;

    #[test]
    fn ranks_nearest_first_and_caps() {
        let els: Vec<_> = (0..50)
            .map(|i| UiaElementSummary {
                id: format!("e{i}"),
                name: String::new(),
                control_type: "Button".into(),
                rect: NormalizedRect { x: i as f64 * 10.0, y: 0.0, w: 10.0, h: 10.0 },
            })
            .collect();
        let out = rank_controls(els, &NormalizedPoint { x: 255.0, y: 5.0 }, 40);
        assert_eq!(out.len(), 40);
        assert_eq!(out[0].id, "e25");
    }
}
