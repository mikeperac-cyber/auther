using Auther.Contracts;

namespace Auther.Core.Mcp;

public sealed record AppIntegrationDefinition(
    string Id,
    string Name,
    string Category,
    string Description,
    string Transport, // "http" | "stdio" | "browser" | "native"
    string DefaultEndpoint,
    string AccentHex,
    string BadgeText,
    IReadOnlyList<string> Capabilities,
    IReadOnlyList<string>? Args = null) // stdio command arguments when the entry runs a local MCP server
{
    /// <summary>Only HTTP and stdio entries can become MCP servers; "native" and "browser" entries are driven by Auther itself.</summary>
    public bool SupportsMcp => Transport is "http" or "stdio";
}

/// <summary>
/// Curated catalog of 120+ apps & services ready for one-click MCP / OAuth / Chrome Bridge / Native automation
/// across OneBrain voice commands and Autonomous Background Agents.
/// </summary>
public static class IntegrationCatalog
{
    public static IReadOnlyList<string> Categories =>
    [
        "All",
        "Google Workspace",
        "Microsoft 365",
        "Developer & DevOps",
        "Productivity & Notes",
        "Messaging & Social",
        "Design & Media",
        "CRM & Sales",
        "Finance & Commerce",
        "AI & Data",
        "Cloud & Storage",
        "Windows & System"
    ];

    public static IReadOnlyList<AppIntegrationDefinition> All { get; } = BuildCatalog();

    public static IReadOnlyList<AppIntegrationDefinition> Search(string? query, string? category = null)
    {
        IEnumerable<AppIntegrationDefinition> items = All;
        if (!string.IsNullOrWhiteSpace(category) && !category.Equals("All", StringComparison.OrdinalIgnoreCase))
            items = items.Where(a => a.Category.Equals(category, StringComparison.OrdinalIgnoreCase));

        if (!string.IsNullOrWhiteSpace(query))
        {
            var q = query.Trim();
            items = items.Where(a =>
                a.Name.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                a.Category.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                a.Description.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                a.Capabilities.Any(c => c.Contains(q, StringComparison.OrdinalIgnoreCase)));
        }
        return items.ToList();
    }

    /// <summary>
    /// One-click MCP config for a catalog entry. Entries that are not MCP transports (native apps,
    /// Chrome Bridge sites) are reported as unsupported instead of being turned into bogus HTTP servers.
    /// </summary>
    public static McpServerConfig ToMcpServerConfig(AppIntegrationDefinition def)
    {
        if (!def.SupportsMcp)
            throw new NotSupportedException($"'{def.Name}' is driven through {def.Transport} automation and cannot be added as an MCP server.");
        return new McpServerConfig(
            Id: def.Id,
            Name: def.Name,
            Transport: def.Transport,
            EndpointOrCommand: def.DefaultEndpoint,
            Args: McpArgs(def),
            Env: new Dictionary<string, string>(),
            Enabled: true);
    }

    private static IReadOnlyList<string> McpArgs(AppIntegrationDefinition def)
    {
        if (def.Transport != "stdio") return [];
        if (def.Args is { Count: > 0 } args) return args;
        return ["-y", $"@modelcontextprotocol/server-{def.Id}"];
    }

    private static IReadOnlyList<AppIntegrationDefinition> BuildCatalog() =>
    [
        // 1. Google Workspace (12)
        App("gmail", "Gmail", "Google Workspace", "Read, search, draft, label, and send emails.", "http", "https://mcp.google.com/gmail", "#EA4335", "GM", ["read_inbox", "draft_email", "send_email"]),
        App("google-calendar", "Google Calendar", "Google Workspace", "Create events, check free/busy slots, RSVP.", "http", "https://mcp.google.com/calendar", "#4285F4", "GC", ["list_events", "create_event", "reschedule"]),
        App("google-drive", "Google Drive", "Google Workspace", "Search files, manage permissions, organize folders.", "http", "https://mcp.google.com/drive", "#0F9D58", "GD", ["search_files", "read_file", "share"]),
        App("google-docs", "Google Docs", "Google Workspace", "Create, edit, comment, and export documents.", "http", "https://mcp.google.com/docs", "#4285F4", "DC", ["create_doc", "append_text", "comment"]),
        App("google-sheets", "Google Sheets", "Google Workspace", "Query ranges, update cells, compute summaries.", "http", "https://mcp.google.com/sheets", "#0F9D58", "GS", ["read_range", "append_row", "update_cell"]),
        App("google-slides", "Google Slides", "Google Workspace", "Generate decks, update slides, add speaker notes.", "http", "https://mcp.google.com/slides", "#F4B400", "SL", ["create_deck", "add_slide"]),
        App("google-tasks", "Google Tasks", "Google Workspace", "Create, complete, and organize task lists.", "http", "https://mcp.google.com/tasks", "#4285F4", "GT", ["list_tasks", "add_task", "complete"]),
        App("google-meet", "Google Meet", "Google Workspace", "Create meeting links and pull transcripts.", "http", "https://mcp.google.com/meet", "#00897B", "MT", ["create_link", "get_transcript"]),
        App("google-contacts", "Google Contacts", "Google Workspace", "Look up and update contact cards.", "http", "https://mcp.google.com/contacts", "#1A73E8", "CT", ["search_contacts", "upsert_contact"]),
        App("google-keep", "Google Keep", "Google Workspace", "Capture quick notes and checklists.", "browser", "https://keep.google.com", "#FBBC04", "KP", ["create_note", "list_notes"]),
        App("google-analytics", "Google Analytics 4", "Google Workspace", "Run traffic, funnel, and conversion reports.", "http", "https://mcp.google.com/analytics", "#E37400", "GA", ["run_report", "realtime"]),
        App("google-search-console", "Search Console", "Google Workspace", "Inspect indexing, keywords, and CTR.", "http", "https://mcp.google.com/search-console", "#4285F4", "SC", ["query_clicks", "inspect_url"]),

        // 2. Microsoft 365 (10)
        App("outlook", "Outlook Mail", "Microsoft 365", "Read, triage, draft, and reply in Outlook.", "http", "https://mcp.microsoft.com/outlook", "#0078D4", "OL", ["read_mail", "draft", "send"]),
        App("outlook-calendar", "Outlook Calendar", "Microsoft 365", "Schedule Teams meetings and manage calendars.", "http", "https://mcp.microsoft.com/calendar", "#0078D4", "OC", ["list_events", "book_meeting"]),
        App("microsoft-teams", "Microsoft Teams", "Microsoft 365", "Send channel posts, DMs, and summarize threads.", "http", "https://mcp.microsoft.com/teams", "#6264A7", "TM", ["send_message", "search_channels"]),
        App("onedrive", "OneDrive", "Microsoft 365", "Browse, upload, and share OneDrive files.", "http", "https://mcp.microsoft.com/onedrive", "#0364B8", "OD", ["list_files", "upload", "share"]),
        App("sharepoint", "SharePoint", "Microsoft 365", "Search company sites, wikis, and document libraries.", "http", "https://mcp.microsoft.com/sharepoint", "#038387", "SP", ["search_sites", "read_library"]),
        App("excel", "Microsoft Excel", "Microsoft 365", "Read/write workbooks, tables, and formulas.", "native", "excel.exe", "#217346", "XL", ["read_sheet", "write_table", "pivot"]),
        App("word", "Microsoft Word", "Microsoft 365", "Draft, format, and export Word documents.", "native", "winword.exe", "#2B579A", "WD", ["create_doc", "edit_doc"]),
        App("powerpoint", "PowerPoint", "Microsoft 365", "Build and update presentation slides.", "native", "powerpnt.exe", "#D24726", "PP", ["create_slides", "export_pdf"]),
        App("onenote", "OneNote", "Microsoft 365", "Organize notebooks, sections, and pages.", "http", "https://mcp.microsoft.com/onenote", "#7719AA", "ON", ["create_page", "search_notes"]),
        App("microsoft-todo", "Microsoft To Do", "Microsoft 365", "Sync personal and flagged Outlook tasks.", "http", "https://mcp.microsoft.com/todo", "#3B77F5", "TD", ["add_task", "complete_task"]),

        // 3. Developer & DevOps (18)
        App("github", "GitHub", "Developer & DevOps", "Manage repos, PRs, issues, actions, and code search.", "stdio", "npx", "#E6EDF3", "GH", ["list_prs", "create_issue", "search_code"]),
        App("gitlab", "GitLab", "Developer & DevOps", "Pipelines, merge requests, issues, and snippets.", "http", "https://gitlab.com/api/v4/mcp", "#FC6D26", "GL", ["list_mrs", "trigger_ci"]),
        App("bitbucket", "Bitbucket", "Developer & DevOps", "Pull requests, branches, and repository commits.", "http", "https://api.bitbucket.org/mcp", "#0052CC", "BB", ["list_prs", "comment_pr"]),
        App("linear", "Linear", "Developer & DevOps", "Create issues, triage cycles, and update states.", "http", "https://mcp.linear.app/sse", "#5E6AD2", "LN", ["create_issue", "update_status", "search"]),
        App("jira", "Jira", "Developer & DevOps", "Manage epics, sprints, JQL queries, and transitions.", "http", "https://mcp.atlassian.com/jira", "#0052CC", "JR", ["jql_search", "create_ticket", "transition"]),
        App("vercel", "Vercel", "Developer & DevOps", "Inspect deployments, logs, env vars, and domains.", "http", "https://mcp.vercel.com", "#FFFFFF", "VC", ["list_deployments", "get_logs", "redeploy"]),
        App("cloudflare", "Cloudflare", "Developer & DevOps", "Workers, KV, D1, R2, DNS, and observability.", "http", "https://mcp.cloudflare.com", "#F38020", "CF", ["deploy_worker", "query_d1", "dns"]),
        App("netlify", "Netlify", "Developer & DevOps", "Manage sites, builds, forms, and edge functions.", "http", "https://mcp.netlify.com", "#00C7B7", "NL", ["list_deploys", "trigger_build"]),
        App("railway", "Railway", "Developer & DevOps", "Inspect services, variables, logs, and deployments.", "http", "https://mcp.railway.app", "#A855F7", "RW", ["list_services", "get_logs", "redeploy"]),
        App("supabase", "Supabase", "Developer & DevOps", "SQL execution, migrations, auth, and edge functions.", "http", "https://mcp.supabase.com", "#3ECF8E", "SB", ["execute_sql", "list_tables", "deploy_fn"]),
        App("firebase", "Firebase", "Developer & DevOps", "Firestore, Auth, Hosting, and Crashlytics.", "stdio", "npx", "#FFCA28", "FB", ["query_firestore", "deploy"]),
        App("neon", "Neon Postgres", "Developer & DevOps", "Serverless Postgres branching and SQL queries.", "http", "https://mcp.neon.tech", "#00E599", "NE", ["run_sql", "create_branch"]),
        App("docker", "Docker Desktop", "Developer & DevOps", "Manage containers, images, logs, and Compose.", "stdio", "docker", "#2496ED", "DK", ["ps", "logs", "restart"], ["run", "-i", "--rm", "mcp/docker"]),
        App("sentry", "Sentry", "Developer & DevOps", "Triage exceptions, stack traces, and releases.", "http", "https://mcp.sentry.dev", "#6C5FC7", "SN", ["list_issues", "resolve_issue"]),
        App("datadog", "Datadog", "Developer & DevOps", "Query metrics, APM traces, logs, and monitors.", "http", "https://mcp.datadoghq.com", "#632CA6", "DD", ["query_logs", "get_monitors"]),
        App("postman", "Postman", "Developer & DevOps", "Run collections, inspect APIs, and sync specs.", "http", "https://mcp.postman.com", "#FF6C37", "PM", ["run_collection", "get_spec"]),
        App("vscode", "VS Code", "Developer & DevOps", "Open workspaces, run tasks, and inspect diagnostics.", "native", "code", "#007ACC", "VS", ["open_folder", "open_file"]),
        App("cursor-ide", "Cursor IDE", "Developer & DevOps", "Open repositories and coordinate agent tasks.", "native", "cursor", "#22D3EE", "CR", ["open_project", "focus"]),

        // 4. Productivity & Notes (14)
        App("notion", "Notion", "Productivity & Notes", "Search workspace, create pages, and update databases.", "http", "https://mcp.notion.com", "#FFFFFF", "NT", ["search_pages", "create_page", "query_db"]),
        App("obsidian", "Obsidian", "Productivity & Notes", "Read, append, link, and search local Markdown vaults.", "stdio", "npx", "#8B5CF6", "OB", ["search_vault", "write_note", "backlinks"]),
        App("clickup", "ClickUp", "Productivity & Notes", "Manage spaces, lists, tasks, and time tracking.", "http", "https://mcp.clickup.com", "#7B68EE", "CU", ["create_task", "list_tasks"]),
        App("asana", "Asana", "Productivity & Notes", "Create tasks, assign teammates, and track projects.", "http", "https://mcp.asana.com", "#F06A6A", "AS", ["create_task", "update_project"]),
        App("trello", "Trello", "Productivity & Notes", "Move cards across boards, add checklists and labels.", "http", "https://mcp.trello.com", "#0079BF", "TR", ["move_card", "create_card"]),
        App("monday", "monday.com", "Productivity & Notes", "Update board items, statuses, and timelines.", "http", "https://mcp.monday.com", "#FF3D57", "MN", ["list_items", "update_column"]),
        App("airtable", "Airtable", "Productivity & Notes", "Query bases, create records, and sync views.", "http", "https://mcp.airtable.com", "#18BFFF", "AT", ["list_records", "create_record"]),
        App("coda", "Coda", "Productivity & Notes", "Query docs, push rows into tables, trigger buttons.", "http", "https://mcp.coda.io", "#F46A54", "CD", ["insert_row", "read_doc"]),
        App("confluence", "Confluence", "Productivity & Notes", "Read and author internal engineering docs.", "http", "https://mcp.atlassian.com/confluence", "#0052CC", "CF", ["search_pages", "create_page"]),
        App("todoist", "Todoist", "Productivity & Notes", "Add quick tasks, due dates, and filter projects.", "http", "https://mcp.todoist.com", "#E44332", "TD", ["add_task", "complete_task"]),
        App("ticktick", "TickTick", "Productivity & Notes", "Manage tasks, habits, and focus timers.", "browser", "https://ticktick.com", "#4772FA", "TT", ["add_task", "list_today"]),
        App("craft", "Craft Docs", "Productivity & Notes", "Create and organize polished notes.", "browser", "https://docs.craft.do", "#111827", "CR", ["create_doc", "search"]),
        App("roam", "Roam Research", "Productivity & Notes", "Append daily notes and query block graphs.", "browser", "https://roamresearch.com", "#38BDF8", "RM", ["append_daily", "search_blocks"]),
        App("evernote", "Evernote", "Productivity & Notes", "Search notebooks and clip web notes.", "browser", "https://www.evernote.com", "#00A82D", "EN", ["search_notes", "create_note"]),

        // 5. Messaging & Social (14)
        App("slack", "Slack", "Messaging & Social", "Read channels, summarize threads, draft and send messages.", "http", "https://mcp.slack.com", "#E01E5A", "SL", ["search_messages", "post_message", "read_thread"]),
        App("discord", "Discord", "Messaging & Social", "Read servers, post announcements, manage threads.", "stdio", "npx", "#5865F2", "DC", ["read_channel", "send_message"]),
        App("whatsapp", "WhatsApp Web", "Messaging & Social", "Read chats and draft replies via Chrome Bridge.", "browser", "https://web.whatsapp.com", "#25D366", "WA", ["read_chats", "draft_reply"]),
        App("telegram", "Telegram", "Messaging & Social", "Send bot updates and read group messages.", "stdio", "npx", "#26A5E4", "TG", ["send_message", "get_updates"]),
        App("x-twitter", "X (Twitter)", "Messaging & Social", "Research trends, read timelines, draft posts.", "browser", "https://x.com", "#E5E7EB", "X", ["search_posts", "draft_post"]),
        App("linkedin", "LinkedIn", "Messaging & Social", "Research profiles, draft posts, manage inbox.", "browser", "https://www.linkedin.com", "#0A66C2", "IN", ["search_people", "draft_post"]),
        App("reddit", "Reddit", "Messaging & Social", "Search subreddits, summarize threads, track topics.", "browser", "https://www.reddit.com", "#FF4500", "RD", ["search_threads", "read_comments"]),
        App("youtube", "YouTube", "Messaging & Social", "Fetch transcripts, search videos, summarize channels.", "browser", "https://www.youtube.com", "#FF0000", "YT", ["get_transcript", "search_videos"]),
        App("instagram", "Instagram", "Messaging & Social", "Review insights and draft captions via Chrome Bridge.", "browser", "https://www.instagram.com", "#E1306C", "IG", ["read_feed", "draft_caption"]),
        App("tiktok", "TikTok", "Messaging & Social", "Research trending clips and creator analytics.", "browser", "https://www.tiktok.com", "#FE2C55", "TK", ["search_trends", "read_profile"]),
        App("zoom", "Zoom", "Messaging & Social", "Schedule meetings and pull cloud recording notes.", "http", "https://mcp.zoom.us", "#2D8CFF", "ZM", ["create_meeting", "list_recordings"]),
        App("loom", "Loom", "Messaging & Social", "Pull video transcripts and share clips.", "browser", "https://www.loom.com", "#625DF5", "LM", ["get_transcript", "list_videos"]),
        App("intercom", "Intercom", "Messaging & Social", "Triage customer conversations and draft support replies.", "http", "https://mcp.intercom.com", "#286EFA", "IC", ["search_tickets", "draft_reply"]),
        App("zendesk", "Zendesk", "Messaging & Social", "Look up tickets, summarize escalations, update tags.", "http", "https://mcp.zendesk.com", "#03363D", "ZD", ["list_tickets", "add_note"]),

        // 6. Design & Media (12)
        App("figma", "Figma", "Design & Media", "Inspect frames, tokens, comments, and generate specs.", "http", "https://mcp.figma.com", "#A259FF", "FG", ["get_context", "get_comments", "variables"]),
        App("canva", "Canva", "Design & Media", "Create, edit, resize, and export Canva designs.", "http", "https://mcp.canva.com", "#00C4CC", "CV", ["create_design", "export_design"]),
        App("blender", "Blender", "Design & Media", "Control scenes, meshes, and render pipelines.", "native", "blender.exe", "#F5792A", "BL", ["open_scene", "render"]),
        App("davinci-resolve", "DaVinci Resolve", "Design & Media", "Timeline guidance, markers, and color grade assists.", "native", "Resolve.exe", "#38BDF8", "DR", ["focus_app", "guide_timeline"]),
        App("premiere-pro", "Adobe Premiere Pro", "Design & Media", "Editing shortcuts, timeline navigation, and export.", "native", "Adobe Premiere Pro.exe", "#9999FF", "PR", ["focus_app", "shortcut"]),
        App("photoshop", "Adobe Photoshop", "Design & Media", "Layer workflows, actions, and visual guidance.", "native", "Photoshop.exe", "#31A8FF", "PS", ["focus_app", "guide_tools"]),
        App("after-effects", "After Effects", "Design & Media", "Keyframes, expressions, and composition assistance.", "native", "AfterFX.exe", "#9999FF", "AE", ["focus_app", "guide_motion"]),
        App("fl-studio", "FL Studio", "Design & Media", "Mixer routing, piano roll, and synth visual tutorials.", "native", "FL64.exe", "#FF7F11", "FL", ["focus_app", "guide_audio"]),
        App("ableton", "Ableton Live", "Design & Media", "Session view, automation, and rack guidance.", "native", "Ableton Live.exe", "#E5E7EB", "AB", ["focus_app", "guide_audio"]),
        App("obs-studio", "OBS Studio", "Design & Media", "Switch scenes, start/stop recordings, check audio.", "http", "ws://127.0.0.1:4455", "#302E31", "OB", ["switch_scene", "toggle_record"]),
        App("spotify", "Spotify", "Design & Media", "Control playback, search tracks, manage playlists.", "http", "https://mcp.spotify.com", "#1DB954", "SP", ["play_pause", "search_track"]),
        App("excalidraw", "Excalidraw", "Design & Media", "Sketch architecture diagrams and flowcharts.", "browser", "https://excalidraw.com", "#6965DB", "EX", ["open_board", "export_svg"]),

        // 7. CRM & Sales (10)
        App("hubspot", "HubSpot", "CRM & Sales", "Search contacts, update deals, log call notes.", "http", "https://mcp.hubspot.com", "#FF7A59", "HS", ["search_contacts", "update_deal"]),
        App("salesforce", "Salesforce", "CRM & Sales", "Query SOQL opportunities, leads, and accounts.", "http", "https://mcp.salesforce.com", "#00A1E0", "SF", ["query_soql", "update_lead"]),
        App("pipedrive", "Pipedrive", "CRM & Sales", "Track deal stages and schedule follow-up activities.", "http", "https://mcp.pipedrive.com", "#10B981", "PD", ["list_deals", "add_activity"]),
        App("attio", "Attio", "CRM & Sales", "Search records, lists, and relationship intelligence.", "http", "https://mcp.attio.com", "#E5E7EB", "AT", ["query_records", "add_note"]),
        App("apollo", "Apollo.io", "CRM & Sales", "Enrich company/contact data and build lists.", "browser", "https://app.apollo.io", "#EAB308", "AP", ["search_leads", "enrich"]),
        App("calendly", "Calendly", "CRM & Sales", "Check upcoming bookings and copy scheduling links.", "http", "https://mcp.calendly.com", "#006BFF", "CL", ["list_events", "get_link"]),
        App("cal-com", "Cal.com", "CRM & Sales", "Inspect open slots and manage booking types.", "http", "https://mcp.cal.com", "#F3F4F6", "CM", ["list_bookings", "availability"]),
        App("mailchimp", "Mailchimp", "CRM & Sales", "Inspect audiences, campaigns, and open rates.", "http", "https://mcp.mailchimp.com", "#FFE01B", "MC", ["list_campaigns", "stats"]),
        App("resend", "Resend", "CRM & Sales", "Send transactional emails and inspect delivery logs.", "http", "https://mcp.resend.com", "#FFFFFF", "RS", ["send_email", "list_logs"]),
        App("typeform", "Typeform", "CRM & Sales", "Pull form responses and summarize survey trends.", "http", "https://mcp.typeform.com", "#262627", "TF", ["list_responses", "summarize"]),

        // 8. Finance & Commerce (10)
        App("stripe", "Stripe", "Finance & Commerce", "Inspect payments, subscriptions, invoices, and disputes.", "http", "https://mcp.stripe.com", "#635BFF", "ST", ["list_charges", "create_invoice"]),
        App("shopify", "Shopify", "Finance & Commerce", "Track orders, inventory, products, and fulfillment.", "http", "https://mcp.shopify.com", "#96BF48", "SH", ["list_orders", "update_product"]),
        App("quickbooks", "QuickBooks", "Finance & Commerce", "Review P&L, invoices, and expense categorization.", "http", "https://mcp.intuit.com/quickbooks", "#2CA01C", "QB", ["list_invoices", "profit_loss"]),
        App("xero", "Xero", "Finance & Commerce", "Reconcile invoices, bills, and bank summaries.", "http", "https://mcp.xero.com", "#13B5EA", "XR", ["list_invoices", "summary"]),
        App("paypal", "PayPal", "Finance & Commerce", "Inspect transactions and draft invoices.", "http", "https://mcp.paypal.com", "#003087", "PP", ["list_transactions", "invoice"]),
        App("wise", "Wise", "Finance & Commerce", "Check multi-currency balances and exchange rates.", "browser", "https://wise.com", "#9FE870", "WS", ["check_rates", "list_balances"]),
        App("mercury", "Mercury", "Finance & Commerce", "Review treasury balances and recent transactions.", "browser", "https://app.mercury.com", "#6366F1", "MR", ["list_transactions", "balance"]),
        App("docusign", "Docusign", "Finance & Commerce", "Check envelope signing status and send reminders.", "http", "https://mcp.docusign.com", "#4C00FF", "DS", ["list_envelopes", "status"]),
        App("gumroad", "Gumroad", "Finance & Commerce", "Inspect daily product sales and customer licenses.", "browser", "https://app.gumroad.com", "#FF90E8", "GR", ["list_sales", "verify_license"]),
        App("amazon", "Amazon", "Finance & Commerce", "Track deliveries and compare product specs via Browser.", "browser", "https://www.amazon.com", "#FF9900", "AZ", ["track_orders", "compare"]),

        // 9. AI & Data (12)
        App("openai", "OpenAI", "AI & Data", "GPT models, Whisper STT, TTS, and Realtime voice.", "http", "https://api.openai.com/v1", "#10A37F", "OA", ["chat", "stt", "tts"]),
        App("anthropic", "Anthropic Claude", "AI & Data", "Claude frontier reasoning & coding models.", "http", "https://api.anthropic.com/v1", "#D97757", "CL", ["chat", "code"]),
        App("gemini", "Google Gemini", "AI & Data", "Multimodal Gemini vision, Live API, and grounding.", "http", "https://generativelanguage.googleapis.com/v1beta/openai", "#4285F4", "GM", ["vision", "chat"]),
        App("ollama", "Ollama (Local)", "AI & Data", "100% private local LLMs & VLMs on your GPU.", "http", "http://localhost:11434/v1", "#FFFFFF", "OL", ["local_chat", "local_vision"]),
        App("lm-studio", "LM Studio (Local)", "AI & Data", "Local GGUF & MLX model server on localhost:1234.", "http", "http://localhost:1234/v1", "#6366F1", "LM", ["local_chat", "embeddings"]),
        App("openrouter", "OpenRouter", "AI & Data", "Unified gateway to 200+ frontier & open models.", "http", "https://openrouter.ai/api/v1", "#8B5CF6", "OR", ["multi_model", "routing"]),
        App("huggingface", "Hugging Face", "AI & Data", "Search models, datasets, Spaces, and Inference API.", "http", "https://huggingface.co/mcp", "#FFD21E", "HF", ["search_models", "datasets"]),
        App("perplexity", "Perplexity", "AI & Data", "Deep web research with real-time citations.", "http", "https://api.perplexity.ai", "#20B8CD", "PX", ["deep_research", "cite"]),
        App("exa", "Exa Search", "AI & Data", "Neural semantic search across web, papers, and repos.", "http", "https://mcp.exa.ai", "#3B82F6", "EX", ["neural_search", "crawl"]),
        App("snowflake", "Snowflake", "AI & Data", "Execute read-only warehouse SQL queries.", "http", "https://mcp.snowflake.com", "#29B5E8", "SF", ["query_sql", "list_tables"]),
        App("bigquery", "BigQuery", "AI & Data", "Analyze datasets and dry-run SQL jobs.", "stdio", "npx", "#4285F4", "BQ", ["query_sql", "schema"]),
        App("mongodb", "MongoDB Atlas", "AI & Data", "Aggregate collections and inspect schemas.", "stdio", "npx", "#00ED64", "MG", ["find", "aggregate", "schema"]),

        // 10. Cloud & Storage (8)
        App("dropbox", "Dropbox", "Cloud & Storage", "Search folders, read metadata, and create shared links.", "http", "https://mcp.dropbox.com", "#0061FF", "DB", ["search", "list_folder", "share_link"]),
        App("box", "Box", "Cloud & Storage", "Search enterprise documents and summarize folders.", "http", "https://mcp.box.com", "#0061D5", "BX", ["search_files", "read_file"]),
        App("aws", "AWS", "Cloud & Storage", "Inspect S3, Lambda, CloudWatch logs, and EC2.", "stdio", "npx", "#FF9900", "AW", ["s3_list", "logs", "status"]),
        App("gcp", "Google Cloud", "Cloud & Storage", "Cloud Run, GKE, Logging, and Storage buckets.", "stdio", "npx", "#4285F4", "GC", ["logs", "cloud_run", "storage"]),
        App("azure", "Microsoft Azure", "Cloud & Storage", "Inspect resource groups, App Service, and Monitor.", "stdio", "npx", "#0078D4", "AZ", ["list_resources", "diagnostics"]),
        App("zapier", "Zapier MCP", "Cloud & Storage", "Trigger 7,000+ Zapier app automations via MCP.", "http", "https://mcp.zapier.com", "#FF4F00", "ZP", ["discover_actions", "run_zap"]),
        App("n8n", "n8n Workflows", "Cloud & Storage", "Trigger self-hosted n8n workflows and webhooks.", "http", "http://localhost:5678/mcp", "#EA4B71", "N8", ["run_workflow", "list_workflows"]),
        App("make", "Make (Integromat)", "Cloud & Storage", "Trigger Make scenarios and inspect run logs.", "http", "https://mcp.make.com", "#6D00CC", "MK", ["run_scenario", "status"]),

        // 11. Windows & System (8)
        App("windows-filesystem", "Local Filesystem", "Windows & System", "Read, search, organize, and scaffold local folders.", "native", "explorer.exe", "#F59E0B", "FS", ["read", "write", "search"]),
        App("windows-terminal", "Windows Terminal", "Windows & System", "Run PowerShell commands and build scripts.", "native", "wt.exe", "#94A3B8", "WT", ["run_command", "focus"]),
        App("chrome-bridge", "Signed-In Chrome", "Windows & System", "Automate signed-in tabs via Auther MV3 Extension.", "browser", "ws://127.0.0.1:47821/bridge/", "#4285F4", "CH", ["tabs", "snapshot", "screenshot"]),
        App("edge-browser", "Microsoft Edge", "Windows & System", "Open tabs and automate web workflows.", "native", "msedge.exe", "#0078D7", "ED", ["open_url", "focus"]),
        App("auther-notepad", "Auther Ink Notepad", "Windows & System", "Pop out floating Ink & Paper notes and live-write.", "native", "auther:notepad", "#2D5BE3", "IN", ["open_note", "write_note", "export"]),
        App("windows-clipboard", "Clipboard History", "Windows & System", "Read, transform, and paste formatted snippets.", "native", "auther:clipboard", "#38BDF8", "CB", ["read_clip", "write_clip"]),
        App("windows-shortcuts", "Desktop Shortcuts", "Windows & System", "Create smart launcher shortcuts with hotkeys.", "native", "auther:shortcut", "#10B981", "SH", ["create_shortcut"]),
        App("home-assistant", "Home Assistant", "Windows & System", "Control lights, scenes, and smart home automations.", "http", "http://homeassistant.local:8123/mcp", "#18BCF2", "HA", ["toggle_entity", "run_scene"])
    ];

    private static AppIntegrationDefinition App(
        string id, string name, string category, string desc,
        string transport, string endpoint, string accent, string badge, IReadOnlyList<string> caps,
        IReadOnlyList<string>? args = null) =>
        new(id, name, category, desc, transport, endpoint, accent, badge, caps, args);
}
