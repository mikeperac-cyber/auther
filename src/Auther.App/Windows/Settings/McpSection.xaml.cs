using Auther.App.Shell;
using Auther.Contracts;
using Auther.Core.Mcp;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace Auther.App.Windows.Settings;

public sealed partial class McpSection : UserControl
{
    private readonly App _app;

    public McpSection(App app)
    {
        _app = app;
        InitializeComponent();
        IntegrationCategoryCombo.ItemsSource = IntegrationCatalog.Categories;
        IntegrationCategoryCombo.SelectedIndex = 0;
        RenderIntegrationsList();
    }

    private void OnIntegrationFilterChanged(object sender, TextChangedEventArgs e) => RenderIntegrationsList();

    private void OnIntegrationCategoryChanged(object sender, SelectionChangedEventArgs e) => RenderIntegrationsList();

    private void RenderIntegrationsList()
    {
        var query = IntegrationSearchBox?.Text;
        var category = IntegrationCategoryCombo?.SelectedItem as string;
        var matches = IntegrationCatalog.Search(query, category);
        var connectedIds = _app.Database.LoadMcpServers().Where(s => s.Enabled).Select(s => s.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var rendered = matches.Take(60).ToList();
        IntegrationCountText.Text = rendered.Count < matches.Count
            ? $"Showing {rendered.Count} of {matches.Count} matches — search to narrow ({IntegrationCatalog.All.Count} apps total)"
            : $"Showing {matches.Count} of {IntegrationCatalog.All.Count} apps";
        ConnectedAppsBadge.Text = $"{connectedIds.Count} connected";
        IntegrationsHostPanel.Children.Clear();

        foreach (var item in rendered)
        {
            var isConnected = connectedIds.Contains(item.Id);

            var card = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(255, 31, 31, 36)),
                BorderBrush = new SolidColorBrush(isConnected ? Color.FromArgb(255, 34, 197, 94) : Color.FromArgb(255, 44, 44, 52)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(12, 10, 12, 10)
            };

            var row = new Grid { ColumnSpacing = 12 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var badge = new Border
            {
                Width = 34,
                Height = 34,
                CornerRadius = new CornerRadius(9),
                Background = UiColors.Brush(item.AccentHex, 42),
                BorderBrush = UiColors.Brush(item.AccentHex, 110),
                BorderThickness = new Thickness(1),
                Child = new TextBlock
                {
                    Text = item.BadgeText,
                    Foreground = UiColors.Brush(item.AccentHex),
                    FontSize = 11.5,
                    FontWeight = Microsoft.UI.Text.FontWeights.Bold,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            Grid.SetColumn(badge, 0);
            row.Children.Add(badge);

            var info = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            var titleRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            titleRow.Children.Add(new TextBlock
            {
                Text = item.Name,
                Foreground = new SolidColorBrush(Color.FromArgb(255, 245, 245, 247)),
                FontSize = 13,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
            });
            titleRow.Children.Add(new TextBlock
            {
                Text = $"· {item.Category} ({item.Transport.ToUpperInvariant()})",
                Foreground = new SolidColorBrush(Color.FromArgb(255, 130, 130, 142)),
                FontSize = 11,
                VerticalAlignment = VerticalAlignment.Center
            });
            info.Children.Add(titleRow);
            info.Children.Add(new TextBlock
            {
                Text = item.Description,
                Foreground = new SolidColorBrush(Color.FromArgb(255, 154, 154, 165)),
                FontSize = 11.5,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            Grid.SetColumn(info, 1);
            row.Children.Add(info);

            var actionBtn = new Button
            {
                Content = isConnected ? "Connected ✓" : "Connect",
                Padding = new Thickness(12, 5, 12, 5),
                CornerRadius = new CornerRadius(12),
                FontSize = 11.5,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Background = new SolidColorBrush(isConnected ? Color.FromArgb(40, 34, 197, 94) : Color.FromArgb(35, 144, 184, 255)),
                Foreground = new SolidColorBrush(isConnected ? Color.FromArgb(255, 134, 239, 172) : Color.FromArgb(255, 215, 229, 255)),
                BorderBrush = new SolidColorBrush(isConnected ? Color.FromArgb(120, 34, 197, 94) : Color.FromArgb(90, 144, 184, 255)),
                BorderThickness = new Thickness(1),
                VerticalAlignment = VerticalAlignment.Center
            };
            actionBtn.Click += async (_, _) =>
            {
                try
                {
                    // Native/browser entries are not MCP servers; the catalog refuses to synthesise a
                    // bogus config for them, so explain instead of doing nothing.
                    if (!item.SupportsMcp)
                    {
                        McpStatusText.Text = item.Transport.Equals("browser", StringComparison.OrdinalIgnoreCase)
                            ? $"{item.Name} uses the Chrome Bridge (not an MCP server); connect the Auther Chrome extension instead."
                            : $"{item.Name} runs as a native Auther integration and cannot be added as an MCP server.";
                        return;
                    }
                    if (isConnected)
                    {
                        _app.Database.SaveMcpServer(IntegrationCatalog.ToMcpServerConfig(item) with { Enabled = false });
                        await _app.Mcp.RefreshToolsAsync();
                        McpStatusText.Text = $"Disconnected {item.Name}.";
                        RenderIntegrationsList();
                        return;
                    }

                    var cfg = IntegrationCatalog.ToMcpServerConfig(item) with { Enabled = true };
                    _app.Database.SaveMcpServer(cfg);
                    // Only paint "Connected" after the server actually answered tools/list.
                    await _app.Mcp.RefreshToolsAsync();
                    var error = _app.Mcp.GetLastError(cfg.Id);
                    if (!string.IsNullOrWhiteSpace(error))
                    {
                        _app.Database.SaveMcpServer(cfg with { Enabled = false });
                        await _app.Mcp.RefreshToolsAsync();
                        McpStatusText.Text = $"Could not connect {item.Name}: {error}";
                    }
                    else
                    {
                        var count = _app.Mcp.GetCachedTools().Count(t =>
                            string.Equals(t.ServerId, cfg.Id, StringComparison.OrdinalIgnoreCase));
                        McpStatusText.Text = $"Connected {item.Name} — {count} tool(s) discovered for Voice & Background Agents.";
                    }
                    RenderIntegrationsList();
                }
                catch (Exception ex)
                {
                    McpStatusText.Text = $"Could not connect {item.Name}: {ex.Message}";
                }
            };
            Grid.SetColumn(actionBtn, 2);
            row.Children.Add(actionBtn);

            card.Child = row;
            IntegrationsHostPanel.Children.Add(card);
        }
    }

    private async void OnAddMcpClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            var name = McpNameBox.Text.Trim();
            var endpoint = McpEndpointBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(endpoint)) return;

            var transport = endpoint.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? "http" : "stdio";
            var cfg = new McpServerConfig(
                Id: name.ToLowerInvariant().Replace(" ", "-"),
                Name: name,
                Transport: transport,
                EndpointOrCommand: endpoint,
                Args: [],
                Env: new Dictionary<string, string>(),
                Enabled: true);
            _app.Database.SaveMcpServer(cfg);
            var tools = await _app.Mcp.RefreshToolsAsync();
            var error = _app.Mcp.GetLastError(cfg.Id);
            if (!string.IsNullOrWhiteSpace(error))
            {
                // Don't leave a broken server enabled to be retried by background refreshes.
                _app.Database.SaveMcpServer(cfg with { Enabled = false });
                await _app.Mcp.RefreshToolsAsync();
                McpStatusText.Text = $"MCP error for '{name}': {error}";
            }
            else
            {
                McpStatusText.Text = $"Connected '{name}' ({transport}). Cached MCP tools: {tools.Count}.";
            }
            RenderIntegrationsList();
        }
        catch (Exception ex) { McpStatusText.Text = $"MCP error: {ex.Message}"; }
    }
}
