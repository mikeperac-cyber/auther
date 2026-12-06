using System.Diagnostics;
using Auther.App.Shell;
using Auther.Contracts;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Graphics;
using Windows.UI;

namespace Auther.App.Windows;

public sealed partial class WorkShelfWindow : Window
{
    private readonly App _app;

    public WorkShelfWindow(App app)
    {
        _app = app;
        InitializeComponent();
        TransparentBackdrop.MakeBorderlessCardWindow(this, TitleBarRegion, darkBorder: true);
        var scale = _app.Capture.GetPrimaryDisplay().ScaleFactor;
        AppWindow.Resize(new SizeInt32(TransparentBackdrop.DipToPx(820, scale), TransparentBackdrop.DipToPx(650, scale)));

        EventHandler<AgentJobSnapshot> onJobUpdated = (_, _) => DispatcherQueue.TryEnqueue(RefreshShelf);
        _app.Jobs.JobUpdated += onJobUpdated;
        Closed += (_, _) => _app.Jobs.JobUpdated -= onJobUpdated;
        RefreshShelf();
    }

    public void RefreshShelf()
    {
        SafetyModeBadge.Text = $"Safety: {_app.OneBrain.SafetyMode}";
        var approvals = _app.Jobs.ListPendingApprovals();
        var jobs = _app.Jobs.ListJobs();
        JobCountPill.Text = $"{jobs.Count} {(jobs.Count == 1 ? "job" : "jobs")}";

        RenderApprovals(approvals);
        RenderTemplates();
        RenderRoutines();
        RenderJobs(jobs);
    }

    private void RenderRoutines()
    {
        if (RoutinesContainer is null) return;
        RoutinesContainer.Children.Clear();
        var routines = _app.Database.LoadRoutines();
        if (routines.Count == 0)
        {
            RoutinesContainer.Children.Add(BuildEmptyRow("\uE823", "No recurring routines yet", "Schedule a repeating AI workflow above — Auther coalesces missed runs smoothly when your PC wakes.", Color.FromArgb(255, 147, 197, 253)));
            return;
        }

        foreach (var rt in routines)
        {
            var rowCard = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(255, 24, 24, 29)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(255, 44, 44, 52)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(11),
                Padding = new Thickness(12, 9, 12, 9)
            };
            var grid = new Grid { ColumnSpacing = 10 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var info = new StackPanel { Spacing = 2 };
            info.Children.Add(new TextBlock
            {
                Text = $"{rt.Name}  ·  Every {rt.IntervalMinutes} min",
                Foreground = new SolidColorBrush(Color.FromArgb(255, 242, 242, 247)),
                FontSize = 12.5,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
            });
            info.Children.Add(new TextBlock
            {
                Text = $"{rt.GoalPrompt}  (Next: {rt.NextRunAt.ToLocalTime():t})",
                Foreground = new SolidColorBrush(Color.FromArgb(255, 150, 150, 162)),
                FontSize = 11.5,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            Grid.SetColumn(info, 0);
            grid.Children.Add(info);

            var runNowBtn = new Button
            {
                Content = "Run Now",
                Style = (Style)Application.Current.Resources["GelPillButtonStyle"],
                Padding = new Thickness(10, 4, 10, 4),
                FontSize = 11,
                VerticalAlignment = VerticalAlignment.Center
            };
            runNowBtn.Click += async (_, _) => { try { await RunGoalAsync(rt.GoalPrompt); } catch { } };
            Grid.SetColumn(runNowBtn, 1);
            grid.Children.Add(runNowBtn);

            rowCard.Child = grid;
            RoutinesContainer.Children.Add(rowCard);
        }
    }

    private void OnAddRoutineClicked(object sender, RoutedEventArgs e)
    {
        var name = RoutineNameBox.Text.Trim();
        var goal = RoutineGoalBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(goal)) return;

        var intervalStr = (RoutineIntervalCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "60";
        var mins = int.TryParse(intervalStr, out var m) ? m : 60;
        _app.Routines.CreateRoutine(name, goal, "interval", mins);
        RoutineNameBox.Text = string.Empty;
        RoutineGoalBox.Text = string.Empty;
        RenderRoutines();
    }

    private void RenderApprovals(IReadOnlyList<ApprovalRequest> approvals)
    {
        ApprovalsContainer.Children.Clear();
        if (approvals.Count == 0)
        {
            ApprovalsContainer.Children.Add(BuildEmptyRow("\uE73E", "All caught up", "No approval-gated actions are waiting right now.", Color.FromArgb(255, 134, 239, 172)));
            return;
        }

        foreach (var req in approvals)
        {
            var card = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(255, 24, 24, 29)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(120, 245, 158, 11)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(14, 12, 14, 12)
            };

            var stack = new StackPanel { Spacing = 8 };
            var top = new Grid();
            top.Children.Add(new TextBlock
            {
                Text = req.ToolName,
                Foreground = new SolidColorBrush(Color.FromArgb(255, 252, 211, 77)),
                FontSize = 13.5,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
            });
            top.Children.Add(new TextBlock
            {
                Text = req.JobId is null ? "Voice Action" : $"Job {req.JobId}",
                Foreground = new SolidColorBrush(Color.FromArgb(255, 142, 142, 147)),
                FontSize = 11,
                HorizontalAlignment = HorizontalAlignment.Right
            });
            stack.Children.Add(top);

            stack.Children.Add(new TextBlock
            {
                Text = req.Summary,
                Foreground = new SolidColorBrush(Color.FromArgb(255, 229, 229, 234)),
                FontSize = 12.5,
                TextWrapping = TextWrapping.Wrap
            });

            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 4, 0, 0) };
            var approveBtn = new Button
            {
                Content = "Approve & Resume",
                Style = (Style)Application.Current.Resources["IceGelPillButtonStyle"],
                Padding = new Thickness(14, 5, 14, 5)
            };
            approveBtn.Click += async (_, _) =>
            {
                try
                {
                    await _app.Jobs.ResolveApprovalAsync(new ApprovalDecision(req.Id, ApprovalDecisionKind.Approve), _app.OneBrain.SafetyMode);
                    RefreshShelf();
                }
                catch { }
            };

            var cancelBtn = new Button
            {
                Content = "Cancel",
                Style = (Style)Application.Current.Resources["GelPillButtonStyle"],
                Padding = new Thickness(12, 5, 12, 5)
            };
            cancelBtn.Click += async (_, _) =>
            {
                try
                {
                    await _app.Jobs.ResolveApprovalAsync(new ApprovalDecision(req.Id, ApprovalDecisionKind.Cancel), _app.OneBrain.SafetyMode);
                    RefreshShelf();
                }
                catch { }
            };

            actions.Children.Add(approveBtn);
            actions.Children.Add(cancelBtn);
            stack.Children.Add(actions);

            card.Child = stack;
            ApprovalsContainer.Children.Add(card);
        }
    }

    private void RenderJobs(IReadOnlyList<AgentJobSnapshot> jobs)
    {
        JobsContainer.Children.Clear();
        if (jobs.Count == 0)
        {
            JobsContainer.Children.Add(BuildEmptyRow("\uE99A", "No background jobs yet", "Type a goal above or pick a quick recipe to launch an autonomous job with its own workspace.", Color.FromArgb(255, 147, 197, 253)));
            return;
        }

        foreach (var job in jobs.Take(20))
        {
            var (pillBg, pillFg) = job.Status switch
            {
                AgentJobStatus.Completed => (Color.FromArgb(42, 34, 197, 94), Color.FromArgb(255, 134, 239, 172)),
                AgentJobStatus.WaitingForApproval => (Color.FromArgb(45, 245, 158, 11), Color.FromArgb(255, 252, 211, 77)),
                AgentJobStatus.Failed or AgentJobStatus.Cancelled => (Color.FromArgb(45, 239, 68, 68), Color.FromArgb(255, 252, 165, 165)),
                _ => (Color.FromArgb(42, 59, 130, 246), Color.FromArgb(255, 147, 197, 253))
            };

            var card = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(255, 24, 24, 29)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(255, 44, 44, 52)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(14, 12, 14, 12)
            };

            var stack = new StackPanel { Spacing = 6 };
            var header = new Grid();
            header.Children.Add(new TextBlock
            {
                Text = job.Title,
                Foreground = new SolidColorBrush(Color.FromArgb(255, 245, 245, 247)),
                FontSize = 13.5,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
            });

            var statusPill = new Border
            {
                HorizontalAlignment = HorizontalAlignment.Right,
                Background = new SolidColorBrush(pillBg),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(8, 2, 8, 2),
                Child = new TextBlock
                {
                    Text = job.Status.ToString().ToUpperInvariant(),
                    Foreground = new SolidColorBrush(pillFg),
                    FontSize = 10,
                    FontWeight = Microsoft.UI.Text.FontWeights.Bold
                }
            };
            header.Children.Add(statusPill);
            stack.Children.Add(header);

            stack.Children.Add(new TextBlock
            {
                Text = job.Summary ?? job.Goal,
                Foreground = new SolidColorBrush(Color.FromArgb(255, 165, 165, 175)),
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                MaxLines = 3
            });

            var footer = new Grid { Margin = new Thickness(0, 4, 0, 0) };
            footer.Children.Add(new TextBlock
            {
                Text = $"{job.UpdatedAt.ToLocalTime():t} · {job.OutputFiles.Count} output file(s)",
                Foreground = new SolidColorBrush(Color.FromArgb(255, 110, 110, 122)),
                FontSize = 11,
                VerticalAlignment = VerticalAlignment.Center
            });

            var openWsBtn = new Button
            {
                Content = "Open Workspace",
                HorizontalAlignment = HorizontalAlignment.Right,
                Style = (Style)Application.Current.Resources["GelPillButtonStyle"],
                Padding = new Thickness(10, 3, 10, 3),
                FontSize = 11
            };
            openWsBtn.Click += (_, _) =>
            {
                if (Directory.Exists(job.WorkspacePath))
                    Process.Start(new ProcessStartInfo("explorer.exe", job.WorkspacePath) { UseShellExecute = true });
            };
            var footerButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right };
            if (job.Status == AgentJobStatus.Completed)
            {
                var saveBtn = new Button
                {
                    Content = "Save as agent",
                    Style = (Style)Application.Current.Resources["GelPillButtonStyle"],
                    Padding = new Thickness(10, 3, 10, 3),
                    FontSize = 11
                };
                saveBtn.Click += (_, _) =>
                {
                    var blurb = job.Summary ?? job.Goal;
                    _app.Database.SaveAgentTemplate(new AgentTemplate(Guid.NewGuid().ToString("N")[..8], job.Title,
                        blurb.Length > 90 ? blurb[..90] + "…" : blurb, job.Goal));
                    RefreshShelf();
                };
                footerButtons.Children.Add(saveBtn);
            }
            openWsBtn.HorizontalAlignment = HorizontalAlignment.Left;
            footerButtons.Children.Add(openWsBtn);
            footer.Children.Add(footerButtons);
            stack.Children.Add(footer);

            card.Child = stack;
            JobsContainer.Children.Add(card);
        }
    }

    private void RenderTemplates()
    {
        TemplatesContainer.Children.Clear();
        var templates = _app.Database.LoadAgentTemplates();
        TemplatesSection.Visibility = templates.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var t in templates)
        {
            var start = new Button { Content = "Start now", Style = (Style)Application.Current.Resources["IceGelPillButtonStyle"], Padding = new Thickness(10, 3, 10, 3), FontSize = 11 };
            start.Click += async (_, _) => { try { await RunGoalAsync(t.Goal, t.Name); } catch { } };
            var remove = new Button { Content = "Remove", Style = (Style)Application.Current.Resources["GelPillButtonStyle"], Padding = new Thickness(10, 3, 10, 3), FontSize = 11 };
            remove.Click += (_, _) => { _app.Database.DeleteAgentTemplate(t.Id); RefreshShelf(); };
            TemplatesContainer.Children.Add(new Border
            {
                Width = 220,
                Background = new SolidColorBrush(Color.FromArgb(255, 24, 24, 29)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(255, 44, 44, 52)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(12, 10, 12, 10),
                Child = new StackPanel
                {
                    Spacing = 6,
                    Children =
                    {
                        new TextBlock { Text = t.Name, Foreground = new SolidColorBrush(Color.FromArgb(255, 245, 245, 247)), FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis },
                        new TextBlock { Text = t.Blurb, Foreground = new SolidColorBrush(Color.FromArgb(255, 165, 165, 175)), FontSize = 11.5, TextWrapping = TextWrapping.Wrap, MaxLines = 2, Height = 32 },
                        new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { start, remove } }
                    }
                }
            });
        }
    }

    private static UIElement BuildEmptyRow(string glyph, string title, string subtitle, Color accent)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Padding = new Thickness(4, 6, 4, 6) };
        row.Children.Add(new Border
        {
            Width = 34,
            Height = 34,
            CornerRadius = new CornerRadius(10),
            Background = new SolidColorBrush(Color.FromArgb(30, accent.R, accent.G, accent.B)),
            Child = new FontIcon { Glyph = glyph, FontSize = 15, Foreground = new SolidColorBrush(accent) }
        });
        var text = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = title, Foreground = new SolidColorBrush(Color.FromArgb(255, 240, 240, 245)), FontSize = 13.5, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        text.Children.Add(new TextBlock { Text = subtitle, Foreground = new SolidColorBrush(Color.FromArgb(255, 142, 142, 147)), FontSize = 12, TextWrapping = TextWrapping.Wrap });
        row.Children.Add(text);
        return row;
    }

    private void OnDotGridSizeChanged(object sender, SizeChangedEventArgs e) =>
        DotGridHelper.Render(DotGridCanvas, e.NewSize.Width, e.NewSize.Height);

    private async void OnLaunchJobClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            var goal = NewJobGoalBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(goal)) return;
            NewJobGoalBox.Text = string.Empty;
            await RunGoalAsync(goal);
        }
        catch { }
    }

    private async void OnRecipeClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            if (sender is Button btn && btn.Tag is string goal)
                await RunGoalAsync(goal);
        }
        catch { }
    }

    private async Task RunGoalAsync(string goal, string? title = null)
    {
        LaunchJobButton.IsEnabled = false;
        try
        {
            title ??= goal.Length > 40 ? goal[..40] + "…" : goal;
            _ = _app.OneBrain.SpeakNaturallyAsync($"Starting background job: {title}", _app.ActiveProfile);
            var job = await _app.Jobs.StartJobAsync(_app.ActiveProfile, title, goal, _app.OneBrain.SafetyMode);
            RefreshShelf();
            if (job.Status == AgentJobStatus.WaitingForApproval)
                _ = _app.OneBrain.SpeakNaturallyAsync("I paused your background job because I need your approval.", _app.ActiveProfile);
            else if (job.Status == AgentJobStatus.Completed)
                _ = _app.OneBrain.SpeakNaturallyAsync($"Done. {job.Summary}", _app.ActiveProfile);
        }
        finally
        {
            LaunchJobButton.IsEnabled = true;
        }
    }

    private void OnOpenJobsRootClicked(object sender, RoutedEventArgs e)
    {
        if (Directory.Exists(_app.Workspaces.JobsRoot))
            Process.Start(new ProcessStartInfo("explorer.exe", _app.Workspaces.JobsRoot) { UseShellExecute = true });
    }

    private void OnRefreshClicked(object sender, RoutedEventArgs e) => RefreshShelf();
    private void OnCloseClicked(object sender, RoutedEventArgs e) => Close();
}
