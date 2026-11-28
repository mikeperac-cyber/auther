use crate::os_control;
use crate::types::{SafetyMode, ToolResult};
use serde::Deserialize;
use std::fs;
use std::path::{Component, Path, PathBuf};

#[derive(Debug, Deserialize)]
pub struct GeneratedFile {
    pub path: String,
    pub content: String,
}

#[derive(Debug, Deserialize)]
pub struct CreateFilesArgs {
    pub project_dir: String,
    pub files: Vec<GeneratedFile>,
    #[serde(default)]
    pub open_in_vscode: bool,
    #[serde(default)]
    pub confirmed_overwrite: bool,
}

pub fn sanitize_relative_path(raw: &str) -> Result<PathBuf, String> {
    let p = Path::new(raw);
    let mut clean = PathBuf::new();
    for comp in p.components() {
        match comp {
            Component::Normal(seg) => clean.push(seg),
            Component::CurDir => {}
            Component::ParentDir | Component::RootDir | Component::Prefix(_) => {
                return Err(format!("Unsafe path traversal rejected: {raw}"));
            }
        }
    }
    if clean.as_os_str().is_empty() {
        return Err("Empty relative file path rejected".to_string());
    }
    Ok(clean)
}

pub fn create_files_or_code(args_json: &str, safety_mode: &SafetyMode) -> Result<ToolResult, String> {
    let args: CreateFilesArgs = serde_json::from_str(args_json)
        .map_err(|e| format!("Invalid create_files_or_code args: {e}"))?;

    let workspace_root = dirs::desktop_dir()
        .unwrap_or_else(|| PathBuf::from("."))
        .join("AetherWorkspace");

    let safe_project = sanitize_relative_path(&args.project_dir)?;
    let target_project_dir = workspace_root.join(safe_project);

    // Check if any file already exists to enforce overwrite confirmation in VoiceAuto / ConfirmEvery
    let mut existing_paths = Vec::new();
    for f in &args.files {
        let rel = sanitize_relative_path(&f.path)?;
        let full = target_project_dir.join(rel);
        if full.exists() {
            existing_paths.push(full.to_string_lossy().to_string());
        }
    }

    if !existing_paths.is_empty()
        && !args.confirmed_overwrite
        && *safety_mode != SafetyMode::TutorOnly
    {
        return Ok(ToolResult {
            ok: false,
            summary: format!("Overwrite confirmation required for {} file(s)", existing_paths.len()),
            requires_approval: true,
            approval_reason: Some(format!(
                "Overwrite existing file(s): {}",
                existing_paths.join(", ")
            )),
            data: Some(serde_json::json!({ "existing": existing_paths })),
        });
    }

    fs::create_dir_all(&target_project_dir)
        .map_err(|e| format!("Failed creating workspace dir: {e}"))?;

    let mut written = Vec::new();
    for f in &args.files {
        let rel = sanitize_relative_path(&f.path)?;
        let full = target_project_dir.join(rel);
        if let Some(parent) = full.parent() {
            fs::create_dir_all(parent)
                .map_err(|e| format!("Failed creating parent directories: {e}"))?;
        }
        fs::write(&full, f.content.as_bytes())
            .map_err(|e| format!("Failed writing {}: {e}", full.display()))?;
        written.push(full.to_string_lossy().to_string());
    }

    if args.open_in_vscode {
        let _ = os_control::open_or_focus_app(
            &serde_json::json!({
                "app_name": "code",
                "args": [target_project_dir.to_string_lossy()]
            })
            .to_string(),
        );
    }

    Ok(ToolResult {
        ok: true,
        summary: format!(
            "Created {} file(s) in {}",
            written.len(),
            target_project_dir.display()
        ),
        requires_approval: false,
        approval_reason: None,
        data: Some(serde_json::json!({
            "projectDir": target_project_dir.to_string_lossy(),
            "files": written
        })),
    })
}

pub fn export_notepad_markdown(filename: &str, content: &str) -> Result<String, String> {
    let rel = sanitize_relative_path(filename)?;
    let file_name = rel
        .file_name()
        .and_then(|s| s.to_str())
        .ok_or_else(|| "Invalid markdown filename".to_string())?;
    let final_name = if file_name.to_lowercase().ends_with(".md") {
        file_name.to_string()
    } else {
        format!("{file_name}.md")
    };

    let notes_dir = dirs::desktop_dir()
        .unwrap_or_else(|| PathBuf::from("."))
        .join("AetherWorkspace")
        .join("notes");
    fs::create_dir_all(&notes_dir)
        .map_err(|e| format!("Failed creating notes export directory: {e}"))?;

    let target = notes_dir.join(final_name);
    fs::write(&target, content.as_bytes())
        .map_err(|e| format!("Failed exporting markdown file: {e}"))?;
    Ok(target.to_string_lossy().to_string())
}
