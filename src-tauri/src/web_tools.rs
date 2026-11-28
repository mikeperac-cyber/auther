use crate::os_control;
use crate::types::ToolResult;
use scraper::{Html, Selector};
use serde::Deserialize;

#[derive(Debug, Deserialize)]
pub struct GoogleSearchArgs {
    pub query: String,
    #[serde(default)]
    pub open_in_chrome: bool,
}

pub async fn google_search(args_json: &str) -> Result<ToolResult, String> {
    let args: GoogleSearchArgs =
        serde_json::from_str(args_json).map_err(|e| format!("Invalid google_search args: {e}"))?;
    let encoded = urlencoding::encode(&args.query);
    let google_url = format!("https://www.google.com/search?q={encoded}");

    if args.open_in_chrome {
        let launch_json = serde_json::json!({
            "app_name": "chrome",
            "args": [google_url]
        })
        .to_string();
        return os_control::open_or_focus_app(&launch_json);
    }

    let client = reqwest::Client::builder()
        .user_agent("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36")
        .timeout(std::time::Duration::from_secs(10))
        .build()
        .map_err(|e| format!("HTTP client error: {e}"))?;

    let ddg_url = format!("https://html.duckduckgo.com/html/?q={encoded}");
    let html_body = client
        .get(&ddg_url)
        .send()
        .await
        .map_err(|e| format!("Search fetch failed: {e}"))?
        .text()
        .await
        .map_err(|e| format!("Search read failed: {e}"))?;

    let doc = Html::parse_document(&html_body);
    let result_sel = Selector::parse(".result").unwrap();
    let title_sel = Selector::parse(".result__a").unwrap();
    let snippet_sel = Selector::parse(".result__snippet").unwrap();

    let mut results = Vec::new();
    for node in doc.select(&result_sel).take(6) {
        let title = node
            .select(&title_sel)
            .next()
            .map(|e| e.text().collect::<Vec<_>>().join(" ").trim().to_string())
            .unwrap_or_default();
        let url = node
            .select(&title_sel)
            .next()
            .and_then(|e| e.value().attr("href"))
            .unwrap_or("")
            .to_string();
        let snippet = node
            .select(&snippet_sel)
            .next()
            .map(|e| e.text().collect::<Vec<_>>().join(" ").trim().to_string())
            .unwrap_or_default();
        if !title.is_empty() {
            results.push(serde_json::json!({
                "title": title,
                "url": url,
                "snippet": snippet
            }));
        }
    }

    Ok(ToolResult {
        ok: true,
        summary: format!("Fetched {} search results for '{}'", results.len(), args.query),
        requires_approval: false,
        approval_reason: None,
        data: Some(serde_json::json!({ "query": args.query, "results": results })),
    })
}
