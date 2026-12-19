using System.Net.WebSockets;
using System.Reflection;
using System.ComponentModel;
using System.Text;
using System.Text.Json;
using Auther.Contracts;
using Auther.Core.Browser;
using Auther.Core.Dictation;
using Auther.Core.OneBrain;
using Auther.Core.Safety;
using Auther.Core.Storage;
using Auther.Drawing3D;
using Auther.Platform;
using Xunit;

namespace Auther.Tests;

/// <summary>Regression tests for issues found in the deep code review.</summary>
public sealed class ReviewFixesTests
{
    [Fact]
    public async Task Click_MissingNamedTargetFailsWithoutInputOrSuccessFeedback()
    {
        var display = new DisplayInfo("CLICK-A", 0, 0, 1920, 1080, 1.0, true);
        using var fixture = new ClickFixture(_ => new FakeScreenReader(
            _ => Snapshot(display, ("Unrelated item", new NormalizedRect(300, 400, 100, 30))),
            Snapshot(display)));
        var cursorActions = new List<(NormalizedPoint Target, string Label, DisplayInfo Display)>();
        fixture.Tools.CursorActionRequested += (_, action) => cursorActions.Add(action);

        var result = await RunClickAsync(fixture.Tools, """{"target_name":"Missing control","x":500,"y":500}""");

        Assert.False(result.Success);
        Assert.Contains("Missing control", result.Output, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, fixture.Input.ClickAttemptCount);
        Assert.Empty(fixture.Input.Clicks);
        Assert.Empty(fixture.Overlay.ClickFlashes);
        Assert.Empty(cursorActions);
    }

    [Fact]
    public async Task Click_IncompleteCoordinatePairFailsWithoutInput()
    {
        using var fixture = new ClickFixture();

        var result = await RunClickAsync(fixture.Tools, """{"x":250}""");

        Assert.False(result.Success);
        Assert.Contains("both", result.Output, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, fixture.Input.ClickAttemptCount);
        Assert.Empty(fixture.Overlay.ClickFlashes);
    }

    [Fact]
    public async Task Click_ZeroCoordinatePairIsValidAndClicksExactlyOnce()
    {
        using var fixture = new ClickFixture();
        var cursorActions = new List<(NormalizedPoint Target, string Label, DisplayInfo Display)>();
        fixture.Tools.CursorActionRequested += (_, action) => cursorActions.Add(action);

        var result = await RunClickAsync(fixture.Tools, """{"x":0,"y":0}""");

        Assert.True(result.Success, result.Output);
        var click = Assert.Single(fixture.Input.Clicks);
        Assert.Equal(new NormalizedPoint(0, 0), click.Target);
        Assert.Equal(fixture.Capture.ActiveDisplay, click.Display);
        Assert.Equal(1, fixture.Input.ClickAttemptCount);
        Assert.Equal(fixture.Capture.ActiveDisplay, Assert.Single(fixture.Overlay.ClickFlashes).Display);
        Assert.Equal(fixture.Capture.ActiveDisplay, Assert.Single(cursorActions).Display);
    }

    [Fact]
    public async Task Click_UiaNamedTargetUsesActiveDisplayWithoutReadingOcr()
    {
        var display = new DisplayInfo("UIA-CLICK", 1920, 0, 2560, 1440, 1.5, false);
        var save = new UiaElementInfo("Save", "Button", "save-button",
            new NormalizedRect(300, 400, 100, 40), true, true);
        using var fixture = new ClickFixture(
            _ => new FakeScreenReader(_ => Snapshot(display), Snapshot(display)),
            controlsForDisplay: _ => [save]);
        fixture.Capture.ActiveDisplay = display;

        var result = await RunClickAsync(fixture.Tools, """{"target_name":"Save"}""");

        Assert.True(result.Success, result.Output);
        var click = Assert.Single(fixture.Input.Clicks);
        Assert.Equal(new NormalizedPoint(350, 420), click.Target);
        Assert.Equal(display, click.Display);
        var reader = Assert.IsType<FakeScreenReader>(fixture.ScreenReader);
        Assert.Equal(0, reader.ReadCount);
        Assert.Equal(0, reader.FreshReadCount);
        Assert.Equal(1, fixture.Uia.GetInteractiveControlsCount);
    }

    [Fact]
    public async Task Click_OcrNamedTargetUsesFreshSnapshotDisplayWhenActiveDisplayChanges()
    {
        var activeBefore = new DisplayInfo("ACTIVE-BEFORE-OCR", 0, 0, 1920, 1080, 1.0, true);
        var snapshotDisplay = new DisplayInfo("OCR-SNAPSHOT", 1920, 0, 2560, 1440, 1.5, false);
        var activeAfter = new DisplayInfo("ACTIVE-AFTER-OCR", -2560, 0, 2560, 1440, 1.5, false);
        using var fixture = new ClickFixture(capture => new FakeScreenReader(
            _ => Snapshot(snapshotDisplay, ("Submit order", new NormalizedRect(600, 250, 140, 36))),
            Snapshot(snapshotDisplay),
            () => capture.ActiveDisplay = activeAfter));
        fixture.Capture.ActiveDisplay = activeBefore;

        var result = await RunClickAsync(fixture.Tools, """{"target_name":" submit   order "}""");

        Assert.True(result.Success, result.Output);
        var click = Assert.Single(fixture.Input.Clicks);
        Assert.Equal(new NormalizedPoint(670, 268), click.Target);
        Assert.Equal(snapshotDisplay, click.Display);
        Assert.Equal(activeAfter, fixture.Capture.ActiveDisplay);
        Assert.Equal(snapshotDisplay, Assert.Single(fixture.Overlay.ClickFlashes).Display);
        var reader = Assert.IsType<FakeScreenReader>(fixture.ScreenReader);
        Assert.Equal(1, reader.FreshReadCount);
        Assert.Equal(0, reader.FindBoundsCount);
    }

    [Fact]
    public async Task Click_AmbiguousUiaNamesDoNotChooseTheFirstControl()
    {
        var display = new DisplayInfo("AMBIGUOUS-UIA", 0, 0, 1920, 1080, 1.0, true);
        var controls = new[]
        {
            new UiaElementInfo("Save as", "Button", "save-as", new NormalizedRect(100, 100, 80, 30), true, true),
            new UiaElementInfo("Save copy", "Button", "save-copy", new NormalizedRect(300, 100, 80, 30), true, true)
        };
        using var fixture = new ClickFixture(
            _ => new FakeScreenReader(_ => Snapshot(display, ("Unrelated item", new NormalizedRect(500, 500, 80, 30))), Snapshot(display)),
            controlsForDisplay: _ => controls);

        var result = await RunClickAsync(fixture.Tools, """{"target_name":"Save"}""");

        Assert.False(result.Success);
        Assert.Contains("uniquely resolve", result.Output, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, fixture.Uia.GetInteractiveControlsCount);
        Assert.Equal(0, fixture.Input.ClickAttemptCount);
        Assert.Empty(fixture.Overlay.ClickFlashes);
    }

    [Fact]
    public async Task Click_OcrDuplicateWholeLinesFailWithoutChoosingFirstLine()
    {
        var display = new DisplayInfo("AMBIGUOUS-OCR", 0, 0, 1920, 1080, 1.0, true);
        using var fixture = new ClickFixture(_ => new FakeScreenReader(
            _ => Snapshot(display,
                ("Publish", new NormalizedRect(100, 100, 120, 30)),
                (" publish ", new NormalizedRect(300, 100, 120, 30))),
            Snapshot(display)));

        var result = await RunClickAsync(fixture.Tools, """{"target_name":"Publish"}""");

        Assert.False(result.Success);
        Assert.Contains("uniquely resolve", result.Output, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, fixture.Input.ClickAttemptCount);
        Assert.Empty(fixture.Overlay.ClickFlashes);
    }

    [Fact]
    public async Task Click_OcrContainedPhraseDoesNotClickTheWholeLineCenter()
    {
        var display = new DisplayInfo("OCR-CONTAINED-PHRASE", 0, 0, 1920, 1080, 1.0, true);
        using var fixture = new ClickFixture(_ => new FakeScreenReader(
            _ => Snapshot(display, ("Submit order", new NormalizedRect(600, 250, 140, 36))),
            Snapshot(display)));

        var result = await RunClickAsync(fixture.Tools, """{"target_name":"Submit"}""");

        Assert.False(result.Success);
        Assert.Contains("whole OCR line", result.Output, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, fixture.Input.ClickAttemptCount);
        Assert.Empty(fixture.Overlay.ClickFlashes);
    }

    [Fact]
    public async Task Click_OcrRepeatedPhraseOnSameLineDoesNotChooseLineCenter()
    {
        var display = new DisplayInfo("OCR-REPEATED-PHRASE", 0, 0, 1920, 1080, 1.0, true);
        using var fixture = new ClickFixture(_ => new FakeScreenReader(
            _ => Snapshot(display, ("Submit order, then submit", new NormalizedRect(600, 250, 220, 36))),
            Snapshot(display)));

        var result = await RunClickAsync(fixture.Tools, """{"target_name":"Submit"}""");

        Assert.False(result.Success);
        Assert.Equal(0, fixture.Input.ClickAttemptCount);
        Assert.Empty(fixture.Overlay.ClickFlashes);
    }

    [Fact]
    public async Task Click_OcrDoesNotResolveFromOneSharedTokenAndDrawingMatcherRemainsFuzzy()
    {
        var display = new DisplayInfo("TOKEN-OVERLAP", 0, 0, 1920, 1080, 1.0, true);
        var snapshot = Snapshot(display, ("Save", new NormalizedRect(300, 400, 80, 30)));
        using var fixture = new ClickFixture(_ => new FakeScreenReader(_ => snapshot, snapshot));

        var result = await RunClickAsync(fixture.Tools, """{"target_name":"Cancel save"}""");

        Assert.False(result.Success);
        Assert.Equal(0, fixture.Input.ClickAttemptCount);
        Assert.Empty(fixture.Overlay.ClickFlashes);
        Assert.NotNull(WindowsScreenReaderService.MatchQueryInSnapshot(snapshot, "Cancel save"));
    }

    [Fact]
    public void UiaPhysicalBoundsOutsideOrCrossingRequestedDisplayAreRejectedBeforeNormalization()
    {
        var display = new DisplayInfo("LEFT", 0, 0, 1920, 1080, 1.0, true);

        Assert.True(CoordinateMath.TryPixelRectToNormInDisplay(
            new PixelRect(100, 200, 80, 40), display, out var normalized));
        Assert.Equal(52.083, normalized.X, 3);
        Assert.Equal(185.185, normalized.Y, 3);
        Assert.Equal(41.667, normalized.W, 3);
        Assert.Equal(37.037, normalized.H, 3);
        Assert.False(CoordinateMath.TryPixelRectToNormInDisplay(new PixelRect(1920, 100, 80, 40), display, out _));
        Assert.False(CoordinateMath.TryPixelRectToNormInDisplay(new PixelRect(1900, 100, 80, 40), display, out _));
        Assert.False(CoordinateMath.TryPixelRectToNormInDisplay(new PixelRect(-20, 100, 80, 40), display, out _));
    }

    [Fact]
    public void Win32ClickPartialPairAttemptsOnlyBestEffortReleaseAndPropagatesOriginalFailure()
    {
        var releaseEvents = new List<uint>();

        var exception = Assert.Throws<Win32Exception>(() => Win32InputService.EnsureClickPairInserted(
            inserted: 1,
            requested: 2,
            releaseFlag: 0x0004,
            releaseOnly: flag => { releaseEvents.Add(flag); return false; },
            nativeError: 5));

        Assert.Equal(5, exception.NativeErrorCode);
        Assert.Equal([0x0004u], releaseEvents);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(2, true)]
    public void Win32ClickCompleteOrUndeliveredPairNeverSendsReleaseOnlyEvent(uint inserted, bool succeeds)
    {
        var releaseEvents = new List<uint>();
        Action call = () => Win32InputService.EnsureClickPairInserted(
            inserted,
            requested: 2,
            releaseFlag: 0x0004,
            releaseOnly: flag => { releaseEvents.Add(flag); return true; },
            nativeError: 5);

        if (succeeds) call();
        else Assert.Throws<Win32Exception>(call);

        Assert.Empty(releaseEvents);
    }

    [Fact]
    public async Task Click_NonFiniteCoordinatesFailWithoutInput()
    {
        using var fixture = new ClickFixture();

        var result = await RunClickAsync(fixture.Tools, """{"x":1e999,"y":0}""");

        Assert.False(result.Success);
        Assert.Contains("finite", result.Output, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, fixture.Input.ClickAttemptCount);
        Assert.Empty(fixture.Overlay.ClickFlashes);
    }

    [Fact]
    public async Task Click_NativeInputExceptionReturnsFailureWithoutSuccessFeedback()
    {
        using var fixture = new ClickFixture();
        fixture.Input.ClickException = new InvalidOperationException("SendInput failed");
        var cursorActions = new List<(NormalizedPoint Target, string Label, DisplayInfo Display)>();
        fixture.Tools.CursorActionRequested += (_, action) => cursorActions.Add(action);

        var result = await RunClickAsync(fixture.Tools, """{"x":25,"y":75}""");

        Assert.False(result.Success);
        Assert.Contains("SendInput failed", result.Output, StringComparison.Ordinal);
        Assert.Equal(1, fixture.Input.ClickAttemptCount);
        Assert.Empty(fixture.Input.Clicks);
        Assert.Empty(fixture.Overlay.ClickFlashes);
        Assert.Empty(cursorActions);
    }

    [Fact]
    public async Task Click_SafetyModesBlockOrRequireApprovalWithoutInput()
    {
        using var fixture = new ClickFixture();
        var request = new ToolCallRequest(
            Guid.NewGuid().ToString("N"), CanonicalTools.ClickUiElement, """{"x":100,"y":100}""");

        var tutorResult = await fixture.Tools.ExecuteAsync(request, SafetyMode.TutorOnly);
        var approvalResult = await fixture.Tools.ExecuteAsync(request, SafetyMode.ConfirmEvery);

        Assert.False(tutorResult.Success);
        Assert.True(tutorResult.WasBlockedBySafety);
        Assert.False(approvalResult.Success);
        Assert.True(approvalResult.PendingApproval);
        Assert.Equal(0, fixture.Input.ClickAttemptCount);
        Assert.Empty(fixture.Overlay.ClickFlashes);
    }

    [Theory]
    [InlineData("https://example.com\r\nIconFile=\\\\host\\share\\x.ico")]
    [InlineData("file:///C:/Windows/System32/cmd.exe")]
    [InlineData("javascript:alert(1)")]
    public async Task Shortcut_RejectsInjectedOrNonWebTargetsWithoutWriting(string target)
    {
        using var fixture = new ClickFixture();
        var name = $"AutherTest-{Guid.NewGuid():N}";
        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        var result = await RunToolAsync(fixture.Tools, CanonicalTools.CreateWindowsShortcut,
            JsonSerializer.Serialize(new { name, target }));
        Assert.False(result.Success);
        Assert.False(File.Exists(Path.Combine(desktop, $"{name}.url")));
    }

    private static Task<ToolExecutionResult> RunToolAsync(DesktopToolExecutor tools, string tool, string argumentsJson) =>
        tools.ExecuteAsync(new ToolCallRequest(Guid.NewGuid().ToString("N"), tool, argumentsJson),
            SafetyMode.VoiceAuto, preApproved: true);

    [Fact]
    public async Task Click_CoordinatesUseTurnDisplayOverCurrentActive()
    {
        using var fixture = new ClickFixture();
        var seen = new DisplayInfo("SEEN", 0, 0, 1920, 1080, 1.5, true);
        fixture.Tools.TurnDisplay = seen;
        fixture.Capture.ActiveDisplay = new DisplayInfo("MOVED-TO", 1920, 0, 2560, 1440, 1.0, false);

        var result = await RunClickAsync(fixture.Tools, """{"x":100,"y":100}""");

        Assert.True(result.Success);
        Assert.Equal(seen, Assert.Single(fixture.Input.Clicks).Display);
    }

    [Fact]
    public async Task Drag_UsesTurnDisplayOverCurrentActive()
    {
        using var fixture = new ClickFixture();
        var seen = new DisplayInfo("SEEN", 0, 0, 1920, 1080, 1.5, true);
        fixture.Tools.TurnDisplay = seen;
        fixture.Capture.ActiveDisplay = new DisplayInfo("MOVED-TO", 1920, 0, 2560, 1440, 1.0, false);

        await RunToolAsync(fixture.Tools, CanonicalTools.DragAndDrop, """{"from_x":1,"from_y":2,"to_x":3,"to_y":4}""");

        Assert.Equal(seen, Assert.Single(fixture.Input.Drags).Display);
    }

    [Fact]
    public async Task Drag_MissingCoordinate_FailsWithoutInput()
    {
        using var fixture = new ClickFixture();
        var result = await RunToolAsync(fixture.Tools, CanonicalTools.DragAndDrop, """{"from_x":100,"to_x":200,"to_y":200}""");
        Assert.False(result.Success);
        Assert.Empty(fixture.Input.Drags);
    }

    [Fact]
    public async Task Drag_AllCoordinates_DragsOnceOnActiveDisplay()
    {
        using var fixture = new ClickFixture();
        var active = new DisplayInfo("SECOND", 1920, 0, 2560, 1440, 1.5, false);
        fixture.Capture.ActiveDisplay = active;
        var result = await RunToolAsync(fixture.Tools, CanonicalTools.DragAndDrop,
            """{"from_x":100,"from_y":150,"to_x":200,"to_y":250}""");
        Assert.True(result.Success);
        var drag = Assert.Single(fixture.Input.Drags);
        Assert.Equal(new NormalizedPoint(100, 150), drag.From);
        Assert.Equal(new NormalizedPoint(200, 250), drag.To);
        Assert.Equal(active, drag.Display);
    }

    [Fact]
    public async Task Hotkey_UnknownKey_FailsNamingTheKey()
    {
        using var fixture = new ClickFixture();
        var result = await RunToolAsync(fixture.Tools, CanonicalTools.TypeTextOrHotkey, """{"keys":["ctrl","shiftt"]}""");
        Assert.False(result.Success);
        Assert.Contains("shiftt", result.Output, StringComparison.Ordinal);
        Assert.Empty(fixture.Input.Hotkeys);
    }

    [Fact]
    public async Task TypeText_InputThrows_ReportsFailure()
    {
        using var fixture = new ClickFixture();
        fixture.Input.TypeException = new Win32Exception(5, "SendInput inserted 0 of 4 keyboard events");
        var result = await RunToolAsync(fixture.Tools, CanonicalTools.TypeTextOrHotkey, """{"text":"hi"}""");
        Assert.False(result.Success);
        Assert.Contains("SendInput inserted 0 of 4", result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Hotkey_InputThrows_ReportsFailure()
    {
        using var fixture = new ClickFixture();
        fixture.Input.HotkeyException = new Win32Exception(5, "SendInput inserted 1 of 4 keyboard events");
        var result = await RunToolAsync(fixture.Tools, CanonicalTools.TypeTextOrHotkey, """{"keys":["ctrl","s"]}""");
        Assert.False(result.Success);
        Assert.Contains("SendInput inserted 1 of 4", result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void KeyboardPartialInsert_ReleasesHeldKeysAndThrows()
    {
        var released = new List<ushort>();
        var ex = Assert.Throws<Win32Exception>(() => Win32InputService.EnsureKeyboardInserted(
            1, 4, [0x11, 0x53], vk => { released.Add(vk); return true; }, 5));
        Assert.Equal(5, ex.NativeErrorCode);
        Assert.Equal([(ushort)0x11, (ushort)0x53], released);
    }

    [Fact]
    public void KeyboardCompleteInsert_NeitherReleasesNorThrows()
    {
        var released = new List<ushort>();
        Win32InputService.EnsureKeyboardInserted(4, 4, [0x11, 0x53], vk => { released.Add(vk); return true; }, 5);
        Assert.Empty(released);
    }

    [Theory]
    [InlineData("f5", 0x74)]
    [InlineData("home", 0x24)]
    [InlineData("pagedown", 0x22)]
    [InlineData("ctrl", 0x11)]
    [InlineData("shiftt", 0)]
    public void MapKeyToVk_MapsKnownKeysAndRejectsUnknown(string key, int vk) =>
        Assert.Equal((ushort)vk, Win32InputService.MapKeyToVk(key));

    private static Task<ToolExecutionResult> RunClickAsync(DesktopToolExecutor tools, string argumentsJson) =>
        tools.ExecuteAsync(new ToolCallRequest(
            Guid.NewGuid().ToString("N"), CanonicalTools.ClickUiElement, argumentsJson),
            SafetyMode.VoiceAuto, preApproved: true);

    private sealed class ClickFixture : IDisposable
    {
        private readonly string _directory = Path.Combine(Path.GetTempPath(), $"auther-click-{Guid.NewGuid():N}");
        private readonly AutherDatabase _database;
        private readonly DaVinciStudioRenderer _studio;

        public FakeCapture Capture { get; } = new();
        public FakeUia Uia { get; }
        public FakeInput Input { get; } = new();
        public FakeOverlay Overlay { get; } = new();
        public IScreenReaderService? ScreenReader { get; }
        public DesktopToolExecutor Tools { get; }

        public ClickFixture(
            Func<FakeCapture, IScreenReaderService?>? screenReaderFactory = null,
            Func<DisplayInfo, IReadOnlyList<UiaElementInfo>>? controlsForDisplay = null)
        {
            Directory.CreateDirectory(_directory);
            _database = new AutherDatabase(Path.Combine(_directory, "auther.db"));
            _studio = new DaVinciStudioRenderer();
            Uia = new FakeUia { ControlsForDisplay = controlsForDisplay };
            ScreenReader = screenReaderFactory?.Invoke(Capture);
            Tools = new DesktopToolExecutor(
                Capture, Uia, Input, Overlay, _studio,
                new SafetyPolicyEngine(), new FakeMcp(), new FakeBrowser(), _database, ScreenReader);
        }

        public void Dispose()
        {
            _studio.Dispose();
            _database.Dispose();
            if (Directory.Exists(_directory)) Directory.Delete(_directory, true);
        }
    }

    [Fact]
    public async Task NotepadDispatch_FailsWhenNoWindowHandlerIsConnected()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"auther-notepad-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            using var db = new AutherDatabase(Path.Combine(tempDir, "auther.db"));
            using var studio = new DaVinciStudioRenderer();
            var tools = new DesktopToolExecutor(
                new FakeCapture(), new FakeUia(), new FakeInput(), new FakeOverlay(),
                studio, new SafetyPolicyEngine(), new FakeMcp(), new FakeBrowser(), db);

            var result = await RunNotepadAsync(tools, "open", "Test note", "first body");

            Assert.False(result.Success);
            Assert.Contains("handler", result.Output, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public async Task NotepadDispatch_WaitsForWindowApplyAndPreservesSequentialAppend()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"auther-notepad-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            using var db = new AutherDatabase(Path.Combine(tempDir, "auther.db"));
            using var studio = new DaVinciStudioRenderer();
            var tools = new DesktopToolExecutor(
                new FakeCapture(), new FakeUia(), new FakeInput(), new FakeOverlay(),
                studio, new SafetyPolicyEngine(), new FakeMcp(), new FakeBrowser(), db);
            var applied = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var calls = new List<(string Action, string Title, string Markdown, bool Append)>();
            SetNotepadHandler(tools, async (action, title, markdown, append) =>
            {
                calls.Add((action, title, markdown, append));
                if (calls.Count == 1) await applied.Task;
            });

            var firstTask = RunNotepadAsync(tools, "open", "Lesson", "first body");
            Assert.False(firstTask.IsCompleted);
            applied.SetResult();
            Assert.True((await firstTask).Success);

            var second = await RunNotepadAsync(tools, "append", "Lesson", "second body");

            Assert.True(second.Success);
            Assert.Equal(2, calls.Count);
            Assert.Equal(("open", "Lesson", "first body", false), calls[0]);
            Assert.Equal(("append", "Lesson", "second body", true), calls[1]);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public async Task NotepadDispatch_ReportsFaultedWindowHandlerAsFailure()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"auther-notepad-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            using var db = new AutherDatabase(Path.Combine(tempDir, "auther.db"));
            using var studio = new DaVinciStudioRenderer();
            var tools = new DesktopToolExecutor(
                new FakeCapture(), new FakeUia(), new FakeInput(), new FakeOverlay(),
                studio, new SafetyPolicyEngine(), new FakeMcp(), new FakeBrowser(), db);
            SetNotepadHandler(tools, (_, _, _, _) => Task.FromException(new InvalidOperationException("UI apply failed")));

            var result = await RunNotepadAsync(tools, "open", "Test note", "body");

            Assert.False(result.Success);
            Assert.Contains("UI apply failed", result.Output, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public async Task Notepad_MissingTitle_PassesEmptyTitleToHandler()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"auther-notepad-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            using var db = new AutherDatabase(Path.Combine(tempDir, "auther.db"));
            using var studio = new DaVinciStudioRenderer();
            var tools = new DesktopToolExecutor(
                new FakeCapture(), new FakeUia(), new FakeInput(), new FakeOverlay(),
                studio, new SafetyPolicyEngine(), new FakeMcp(), new FakeBrowser(), db);
            string? seenTitle = null;
            SetNotepadHandler(tools, (_, title, _, _) => { seenTitle = title; return Task.CompletedTask; });

            var result = await tools.ExecuteAsync(new ToolCallRequest(
                "n1", CanonicalTools.ManageNotepad, """{"action":"append","markdown_content":"x"}"""),
                SafetyMode.VoiceAuto, preApproved: true);

            Assert.True(result.Success);
            Assert.Equal(string.Empty, seenTitle);
            Assert.Contains("Ink Note", result.Output, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Theory]
    [InlineData("notepad")]
    [InlineData("pop out a notepad")]
    [InlineData("open ink note")]
    public void InstantNotepad_WithoutBody_OpensWithoutContent(string prompt)
    {
        Assert.True(OneBrainSession.TryMatchInstantCommand(prompt, out var call, out _));
        using var args = JsonDocument.Parse(call.ArgumentsJson);
        Assert.Equal("open", args.RootElement.GetProperty("action").GetString());
        Assert.Equal(string.Empty, args.RootElement.GetProperty("markdown_content").GetString());
    }

    [Fact]
    public void InstantNotepad_WithBody_StillWritesBody()
    {
        Assert.True(OneBrainSession.TryMatchInstantCommand("note buy milk", out var call, out _));
        using var args = JsonDocument.Parse(call.ArgumentsJson);
        Assert.Equal("buy milk", args.RootElement.GetProperty("markdown_content").GetString());
        // Adding a note must not wipe or rename what the user already has.
        Assert.True(args.RootElement.GetProperty("append").GetBoolean());
        Assert.Equal(string.Empty, args.RootElement.GetProperty("title").GetString());
    }

    private static Task<ToolExecutionResult> RunNotepadAsync(
        DesktopToolExecutor tools, string action, string title, string markdown, bool append = false) =>
        tools.ExecuteAsync(new ToolCallRequest(
            Guid.NewGuid().ToString("N"), CanonicalTools.ManageNotepad,
            JsonSerializer.Serialize(new { action, title, markdown_content = markdown, append })),
            SafetyMode.VoiceAuto, preApproved: true);

    private static void SetNotepadHandler(
        DesktopToolExecutor tools, Func<string, string, string, bool, Task> handler)
    {
        tools.NotepadCommand = handler;
    }

    [Fact]
    public async Task Draw_ResolvesTwoNamedHighlightsFromOneFreshSnapshotAndUsesItsDisplay()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"auther-draw-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            using var db = new AutherDatabase(Path.Combine(tempDir, "auther.db"));
            using var studio = new DaVinciStudioRenderer();
            var capturedDisplay = new DisplayInfo("CAPTURED", 0, 0, 1920, 1080, 1.0, true);
            var activeAfterCapture = new DisplayInfo("ACTIVE-AFTER", 1920, 0, 2560, 1440, 1.5, false);
            var capture = new FakeCapture
            {
                ActiveDisplay = new DisplayInfo("ACTIVE-BEFORE", 0, 0, 1920, 1080, 1.0, true)
            };
            var uia = new FakeUia();
            var overlay = new FakeOverlay();
            var reader = new FakeScreenReader(
                _ => Snapshot(capturedDisplay,
                    ("Email address", new NormalizedRect(100, 120, 220, 35)),
                    ("Password", new NormalizedRect(220, 220, 180, 35))),
                Snapshot(new DisplayInfo("STALE", 0, 0, 1920, 1080, 1.0, true)),
                () => capture.ActiveDisplay = activeAfterCapture);
            var tools = new DesktopToolExecutor(
                capture, uia, new FakeInput(), overlay, studio,
                new SafetyPolicyEngine(), new FakeMcp(), new FakeBrowser(), db, reader);

            var result = await RunDrawAsync(tools, new
            {
                elements = new[]
                {
                    new { type = "highlight", target_text = "Email address" },
                    new { type = "highlight", target_text = "Password" }
                }
            });

            Assert.True(result.Success, result.Output);
            Assert.Equal(1, reader.FreshReadCount);
            Assert.Equal(0, reader.FindBoundsCount);
            Assert.Equal(0, uia.GetInteractiveControlsCount);
            Assert.Equal(activeAfterCapture.DeviceName, capture.ActiveDisplay.DeviceName);
            Assert.Equal(2, overlay.LastShownElements.Count);
            Assert.All(overlay.LastShownElements, el => Assert.Equal(capturedDisplay.DeviceName, el.DisplayName));
            Assert.Equal(100, overlay.LastShownElements[0].X);
            Assert.Equal(220, overlay.LastShownElements[1].X);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public async Task Draw_MixedNamedAndCoordinateElementsShareSnapshotDisplayInEitherOrder()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"auther-draw-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            using var db = new AutherDatabase(Path.Combine(tempDir, "auther.db"));
            using var studio = new DaVinciStudioRenderer();
            var capturedDisplay = new DisplayInfo("CAPTURED", 0, 0, 1920, 1080, 1.0, true);
            var capture = new FakeCapture
            {
                ActiveDisplay = new DisplayInfo("ACTIVE-BEFORE", 0, 0, 1920, 1080, 1.0, true)
            };
            var snappedControl = new UiaElementInfo(
                "Save", "Button", "save", new NormalizedRect(390, 390, 20, 20), true, true);
            var uia = new FakeUia
            {
                ControlsForDisplay = d => d.DeviceName == capturedDisplay.DeviceName ? [snappedControl] : []
            };
            var overlay = new FakeOverlay();
            var reader = new FakeScreenReader(
                _ => Snapshot(capturedDisplay, ("Save changes", new NormalizedRect(600, 200, 160, 35))),
                Snapshot(new DisplayInfo("STALE", 0, 0, 1920, 1080, 1.0, true)),
                () => capture.ActiveDisplay = new DisplayInfo("ACTIVE-AFTER", 1920, 0, 2560, 1440, 1.5, false));
            var tools = new DesktopToolExecutor(
                capture, uia, new FakeInput(), overlay, studio,
                new SafetyPolicyEngine(), new FakeMcp(), new FakeBrowser(), db, reader);

            var coordinateFirst = await RunDrawAsync(tools, new
            {
                elements = new object[]
                {
                    new { type = "circle", x = 385, y = 390, radius = 24 },
                    new { type = "highlight", target_text = "Save changes" }
                }
            });

            Assert.True(coordinateFirst.Success, coordinateFirst.Output);
            var firstMarks = overlay.LastShownElements;
            Assert.Equal(capturedDisplay.DeviceName, firstMarks.Single(e => e.Kind == DrawElementKind.Circle).DisplayName);
            Assert.Equal((400d, 400d),
                (firstMarks.Single(e => e.Kind == DrawElementKind.Circle).X,
                    firstMarks.Single(e => e.Kind == DrawElementKind.Circle).Y));
            Assert.Equal(capturedDisplay.DeviceName, firstMarks.Single(e => e.Kind == DrawElementKind.Wash).DisplayName);
            Assert.Equal(capturedDisplay.DeviceName, uia.RequestedDisplays[0].DeviceName);

            var namedFirst = await RunDrawAsync(tools, new
            {
                elements = new object[]
                {
                    new { type = "highlight", target_text = "Save changes" },
                    new { type = "circle", x = 385, y = 390, radius = 24 }
                }
            });

            Assert.True(namedFirst.Success, namedFirst.Output);
            var secondMarks = overlay.LastShownElements;
            Assert.Equal(capturedDisplay.DeviceName, secondMarks.Single(e => e.Kind == DrawElementKind.Circle).DisplayName);
            Assert.Equal((400d, 400d),
                (secondMarks.Single(e => e.Kind == DrawElementKind.Circle).X,
                    secondMarks.Single(e => e.Kind == DrawElementKind.Circle).Y));
            Assert.Equal(capturedDisplay.DeviceName, secondMarks.Single(e => e.Kind == DrawElementKind.Wash).DisplayName);
            Assert.Equal(capturedDisplay.DeviceName, uia.RequestedDisplays[1].DeviceName);
            Assert.Equal(2, reader.FreshReadCount);
            Assert.Equal(2, uia.GetInteractiveControlsCount);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public async Task Draw_UnmatchedLabelFailsWithoutPublishingAnyMarksInItsGroup()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"auther-draw-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            using var db = new AutherDatabase(Path.Combine(tempDir, "auther.db"));
            using var studio = new DaVinciStudioRenderer();
            var display = new DisplayInfo("DRAW", 0, 0, 1920, 1080, 1.0, true);
            var reader = new FakeScreenReader(
                _ => Snapshot(display, ("Save changes", new NormalizedRect(300, 400, 160, 35))),
                Snapshot(display));
            var overlay = new FakeOverlay();
            var tools = new DesktopToolExecutor(
                new FakeCapture(), new FakeUia(), new FakeInput(), overlay, studio,
                new SafetyPolicyEngine(), new FakeMcp(), new FakeBrowser(), db, reader);

            var result = await RunDrawAsync(tools, new
            {
                elements = new[]
                {
                    new { type = "highlight", target_text = "Save changes" },
                    new { type = "highlight", target_text = "Missing label" }
                }
            });

            Assert.False(result.Success);
            Assert.Contains("Missing label", result.Output, StringComparison.OrdinalIgnoreCase);
            Assert.Empty(overlay.LastShownElements);
            Assert.Empty(overlay.AppendedGroups);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public async Task Draw_ClearOnlyDoesNotReadScreenOrFetchUiaControls()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"auther-draw-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            using var db = new AutherDatabase(Path.Combine(tempDir, "auther.db"));
            using var studio = new DaVinciStudioRenderer();
            var reader = new FakeScreenReader(
                _ => Snapshot(new DisplayInfo("DRAW", 0, 0, 1920, 1080, 1.0, true)),
                Snapshot(new DisplayInfo("DRAW", 0, 0, 1920, 1080, 1.0, true)));
            var uia = new FakeUia();
            var overlay = new FakeOverlay();
            var tools = new DesktopToolExecutor(
                new FakeCapture(), uia, new FakeInput(), overlay, studio,
                new SafetyPolicyEngine(), new FakeMcp(), new FakeBrowser(), db, reader);

            var result = await RunDrawAsync(tools, new { elements = new[] { new { type = "clear" } } });

            Assert.True(result.Success, result.Output);
            Assert.Equal(0, reader.FreshReadCount);
            Assert.Equal(0, reader.FindBoundsCount);
            Assert.Equal(0, uia.GetInteractiveControlsCount);
            Assert.Equal(1, overlay.ClearCount);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public async Task Draw_PreservesCoordinatesAndShapeSizesAndFetchesUiaOnlyForPointSnapping()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"auther-draw-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            using var db = new AutherDatabase(Path.Combine(tempDir, "auther.db"));
            using var studio = new DaVinciStudioRenderer();
            var display = new DisplayInfo("COORDINATES", 0, 0, 1920, 1080, 1.0, true);
            var capture = new FakeCapture { ActiveDisplay = display };
            var reader = new FakeScreenReader(_ => Snapshot(display), Snapshot(display));
            var uia = new FakeUia();
            var overlay = new FakeOverlay();
            var tools = new DesktopToolExecutor(
                capture, uia, new FakeInput(), overlay, studio,
                new SafetyPolicyEngine(), new FakeMcp(), new FakeBrowser(), db, reader);

            var result = await RunDrawAsync(tools, new
            {
                elements = new object[]
                {
                    new { type = "circle", x = 720, y = 360, radius = 38 },
                    new { type = "box", x = 30, y = 60, w = 250, h = 140 }
                }
            });

            Assert.True(result.Success, result.Output);
            Assert.Equal(0, reader.FreshReadCount);
            Assert.Equal(1, uia.GetInteractiveControlsCount);
            Assert.Equal(2, overlay.LastShownElements.Count);
            Assert.Equal((720d, 360d, 38d),
                (overlay.LastShownElements[0].X, overlay.LastShownElements[0].Y, overlay.LastShownElements[0].Radius));
            Assert.Equal((30d, 60d, 250d, 140d),
                (overlay.LastShownElements[1].X, overlay.LastShownElements[1].Y, overlay.LastShownElements[1].W, overlay.LastShownElements[1].H));
            Assert.All(overlay.LastShownElements, el => Assert.Equal(display.DeviceName, el.DisplayName));
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public async Task Draw_UsesOneFreshSnapshotForEachNarratedStep()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"auther-draw-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            using var db = new AutherDatabase(Path.Combine(tempDir, "auther.db"));
            using var studio = new DaVinciStudioRenderer();
            var firstDisplay = new DisplayInfo("STEP-ONE", 0, 0, 1920, 1080, 1.0, true);
            var secondDisplay = new DisplayInfo("STEP-TWO", 1920, 0, 2560, 1440, 1.5, false);
            var reader = new FakeScreenReader(
                read => read == 1
                    ? Snapshot(firstDisplay, ("First target", new NormalizedRect(110, 120, 200, 35)))
                    : Snapshot(secondDisplay, ("Second target", new NormalizedRect(330, 340, 210, 35))),
                Snapshot(new DisplayInfo("STALE", 0, 0, 1920, 1080, 1.0, true)));
            var overlay = new FakeOverlay();
            var tools = new DesktopToolExecutor(
                new FakeCapture(), new FakeUia(), new FakeInput(), overlay, studio,
                new SafetyPolicyEngine(), new FakeMcp(), new FakeBrowser(), db, reader);

            var result = await RunDrawAsync(tools, new
            {
                steps = new[]
                {
                    new { say = "First step", elements = new[] { new { type = "highlight", target_text = "First target" } } },
                    new { say = "Second step", elements = new[] { new { type = "highlight", target_text = "Second target" } } }
                }
            });

            Assert.True(result.Success, result.Output);
            Assert.Equal(2, reader.FreshReadCount);
            Assert.Equal(0, reader.FindBoundsCount);
            Assert.Equal(2, overlay.AppendedGroups.Count);
            Assert.Equal(firstDisplay.DeviceName, overlay.AppendedGroups[0][0].DisplayName);
            Assert.Equal(secondDisplay.DeviceName, overlay.AppendedGroups[1][0].DisplayName);
            Assert.Equal(110, overlay.AppendedGroups[0][0].X);
            Assert.Equal(330, overlay.AppendedGroups[1][0].X);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    private static ScreenReadingSnapshot Snapshot(
        DisplayInfo display, params (string Text, NormalizedRect Bounds)[] lines) =>
        new(new ForegroundSignature(nint.Zero, "Test", "test", ""),
            string.Join("\n", lines.Select(line => line.Text)),
            lines.Select(line => new ScreenTextLine(line.Text, line.Bounds)).ToArray(),
            display, DateTimeOffset.UtcNow);

    private static Task<ToolExecutionResult> RunDrawAsync(DesktopToolExecutor tools, object arguments) =>
        tools.ExecuteAsync(new ToolCallRequest(
            Guid.NewGuid().ToString("N"), CanonicalTools.DrawOnScreen, JsonSerializer.Serialize(arguments)),
            SafetyMode.VoiceAuto, preApproved: true);

    [Fact]
    public void ToolSchema_ExposesEveryCanonicalTool()
    {
        var schemaJson = OneBrainSession.BuildToolsSchemaJson();
        using var doc = JsonDocument.Parse(schemaJson);
        var exposed = doc.RootElement.EnumerateArray()
            .Select(t => t.GetProperty("function").GetProperty("name").GetString())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var canonical = typeof(CanonicalTools)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .Select(f => (string)f.GetRawConstantValue()!)
            .ToList();

        Assert.NotEmpty(canonical);
        var missing = canonical.Where(c => !exposed.Contains(c)).ToList();
        Assert.True(missing.Count == 0, $"Tools missing from LLM schema: {string.Join(", ", missing)}");
    }

    [Fact]
    public void SafetyPath_RejectsTraversalAndRootedPaths()
    {
        var root = Path.Combine(Path.GetTempPath(), "auther-root");
        Assert.True(SafetyPath.TryResolveContained(root, "sub/dir/file.txt", out var ok));
        Assert.EndsWith("file.txt", ok);
        Assert.False(SafetyPath.TryResolveContained(root, "../escape.txt", out _));
        Assert.False(SafetyPath.TryResolveContained(root, "a/../../escape.txt", out _));
        Assert.False(SafetyPath.TryResolveContained(root, "C:\\Windows\\evil.dll", out _));
        Assert.False(SafetyPath.TryResolveContained(root, "/etc/passwd", out _));
        Assert.False(SafetyPath.TryResolveContained(root, "", out _));
        Assert.False(SafetyPath.TryResolveContained(root, ".", out _));
    }

    [Fact]
    public async Task CreateFiles_RejectsTraversalButWritesContainedFiles()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"auther-files-{Guid.NewGuid():N}");
        var dbPath = Path.Combine(tempDir, "auther.db");
        Directory.CreateDirectory(tempDir);
        try
        {
            using var db = new AutherDatabase(dbPath);
            using var studio = new DaVinciStudioRenderer();
            var tools = new DesktopToolExecutor(
                new FakeCapture(), new FakeUia(), new FakeInput(), new FakeOverlay(),
                studio, new SafetyPolicyEngine { AllowedWriteRoots = [tempDir] }, new FakeMcp(), new FakeBrowser(), db);
            // The test's temp folder stands in for Auther's job workspace root (policy and executor must agree).
            tools.AllowedWriteRoots = [tempDir];

            var projectDir = Path.Combine(tempDir, "proj");
            var evil = await tools.ExecuteAsync(new ToolCallRequest(
                "t1", CanonicalTools.CreateFilesOrCode,
                JsonSerializer.Serialize(new
                {
                    project_dir = projectDir,
                    files = new[]
                    {
                        new { path = "../escape.txt", content = "pwned" },
                        new { path = "src/ok.txt", content = "hello" }
                    }
                })), SafetyMode.VoiceAuto);

            Assert.False(evil.Success);
            Assert.Contains("escapes project_dir", evil.Output);
            Assert.False(File.Exists(Path.Combine(tempDir, "escape.txt")));

            var good = await tools.ExecuteAsync(new ToolCallRequest(
                "t2", CanonicalTools.CreateFilesOrCode,
                JsonSerializer.Serialize(new
                {
                    project_dir = projectDir,
                    files = new[] { new { path = "src/ok.txt", content = "hello" } }
                })), SafetyMode.VoiceAuto);
            Assert.True(good.Success);
            Assert.Equal("hello", File.ReadAllText(Path.Combine(projectDir, "src", "ok.txt")));
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public void BrowserSafety_DefaultDeniesUnknownOpsAndGatesNonHttpOpen()
    {
        var engine = new SafetyPolicyEngine();
        ToolCallRequest Req(string op, string? url = null)
        {
            var payload = url is null ? (object)new { } : new { url };
            return new("b", CanonicalTools.BrowserAction,
                JsonSerializer.Serialize(new { operation = op, payload }));
        }

        Assert.Equal(SafetyGateOutcome.AllowImmediate,
            engine.Evaluate(SafetyMode.VoiceAuto, Req("snapshot")).Outcome);
        Assert.Equal(SafetyGateOutcome.AllowImmediate,
            engine.Evaluate(SafetyMode.VoiceAuto, Req("open", "https://example.com")).Outcome);
        Assert.Equal(SafetyGateOutcome.RequireApproval,
            engine.Evaluate(SafetyMode.VoiceAuto, Req("open", "file:///C:/Windows/system.ini")).Outcome);
        Assert.Equal(SafetyGateOutcome.RequireApproval,
            engine.Evaluate(SafetyMode.VoiceAuto, Req("open")).Outcome);
        Assert.Equal(SafetyGateOutcome.RequireApproval,
            engine.Evaluate(SafetyMode.VoiceAuto, Req("evaluate")).Outcome);
        Assert.Equal(SafetyGateOutcome.RequireApproval,
            engine.Evaluate(SafetyMode.VoiceAuto, Req("click")).Outcome);
        Assert.Equal(SafetyGateOutcome.RequireApproval,
            engine.Evaluate(SafetyMode.ConfirmEvery, Req("snapshot")).Outcome);
    }

    [Fact]
    public void DictationCorrection_ExtractsEditedSpanNotWholeDocument()
    {
        // User dictated at end of field, then fixed one word inside the inserted text.
        // The learned pair must come from the inserted span — not the whole document.
        var before = "Meeting notes: ";
        var after = "Meeting notes: the quick red fox jumps";
        var inserted = "the quick brown fox jumps";
        var region = DictationController.ExtractEditedRegion(before, after, inserted);
        Assert.Equal("the quick red fox jumps", region);
        var learned = DictationCorrectionDetector.DetectCorrection(inserted, region!);
        Assert.NotNull(learned);
        Assert.Equal("brown", learned.Value.Misheard);
        Assert.Equal("red", learned.Value.Corrected);

        // No pre-insert snapshot: token-anchored fallback still isolates middle corrections.
        var fallback = DictationController.ExtractEditedRegion(
            null, "prefix text the quick red fox jumps suffix", inserted);
        Assert.Equal("the quick red fox jumps", fallback);

        // Unchanged insertion yields no learnable correction.
        var same = DictationController.ExtractEditedRegion(before, before + inserted, inserted);
        Assert.Null(DictationCorrectionDetector.DetectCorrection(inserted, same!));
    }

    [Fact]
    public void PendingApprovals_ExpireAfterTtlAndFailTheirJobs()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"auther-appr-{Guid.NewGuid():N}.db");
        var originalTtl = AutherDatabase.ApprovalTtl;
        // The default TTL is days (durable checkpoints survive a lunch break); pin a short one here.
        AutherDatabase.ApprovalTtl = TimeSpan.FromMinutes(30);
        try
        {
            using var db = new AutherDatabase(dbPath);
            var stale = new ApprovalRequest(
                "old-1", CanonicalTools.ClickUiElement, "old approval", "{}",
                JobId: "job-x", CreatedAt: DateTimeOffset.UtcNow.AddHours(-2));
            db.SavePendingApproval(stale);
            db.SaveJob(new AgentJobSnapshot(
                "job-x", "t", "g", AgentJobStatus.WaitingForApproval, "ws",
                [], null, [], [], "old-1",
                DateTimeOffset.UtcNow.AddHours(-2), DateTimeOffset.UtcNow.AddHours(-2)));

            var fresh = new ApprovalRequest(
                "new-1", CanonicalTools.ClickUiElement, "fresh approval", "{}",
                CreatedAt: DateTimeOffset.UtcNow);
            db.SavePendingApproval(fresh);

            var pending = db.LoadPendingApprovals();
            Assert.DoesNotContain(pending, a => a.Id == "old-1");
            Assert.Contains(pending, a => a.Id == "new-1");

            var job = db.LoadJobs().Single(j => j.JobId == "job-x");
            Assert.Equal(AgentJobStatus.Failed, job.Status);
            Assert.Contains("expired", job.Summary);
        }
        finally
        {
            AutherDatabase.ApprovalTtl = originalTtl;
            if (File.Exists(dbPath)) File.Delete(dbPath);
        }
    }

    private static int GetFreePort()
    {
        var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        l.Start();
        var port = ((System.Net.IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    [Fact]
    public async Task BrowserBridgeServer_ReassemblesFragmentedUtf8Messages()
    {
        var port = GetFreePort();
        await using var server = new BrowserBridgeServer(port);
        server.Start();

        using var ws = new ClientWebSocket();
        using var connectTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(10)); // fail, never hang the suite
        await ws.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/bridge/?token={server.AuthToken}"), connectTimeout.Token);
        await WaitForConnectionAsync(server);

        // Issue a request; the fake extension receives it on the socket.
        var execTask = server.ExecuteAsync("tabs", "{}");

        var buf = new byte[64 * 1024];
        using var receiveTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(10)); // fail, never hang the suite
        var res = await ws.ReceiveAsync(buf, receiveTimeout.Token);
        Assert.Equal(WebSocketMessageType.Text, res.MessageType);
        var requestJson = Encoding.UTF8.GetString(buf, 0, res.Count);
        using var reqDoc = JsonDocument.Parse(requestJson);
        var reqId = reqDoc.RootElement.GetProperty("id").GetString()!;

        // Reply with a multi-byte payload split mid-character across two fragments.
        var payload = "{\"id\":\"" + reqId + "\",\"ok\":true,\"note\":\"héllo wörld → done\"}";
        var bytes = Encoding.UTF8.GetBytes(payload);
        var arrowIndex = payload.IndexOf('→');
        var arrowByteOffset = Encoding.UTF8.GetByteCount(payload[..arrowIndex]);
        var splitAt = arrowByteOffset + 1; // lands inside the 3-byte '→'

        await ws.SendAsync(bytes.AsMemory(0, splitAt), WebSocketMessageType.Text, false, CancellationToken.None);
        await ws.SendAsync(bytes.AsMemory(splitAt), WebSocketMessageType.Text, true, CancellationToken.None);

        var result = await execTask.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Contains("héllo wörld → done", result);
        Assert.True(server.IsExtensionConnected);
    }

    [Fact]
    public async Task BrowserBridgeServer_FailsPendingRequestsOnDisconnect()
    {
        var port = GetFreePort();
        await using var server = new BrowserBridgeServer(port);
        server.Start();

        using var ws = new ClientWebSocket();
        using var connectTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(10)); // fail, never hang the suite
        await ws.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/bridge/?token={server.AuthToken}"), connectTimeout.Token);
        await WaitForConnectionAsync(server);

        var execTask = server.ExecuteAsync("tabs", "{}");
        // Drain the request so the pending entry exists.
        var buf = new byte[64 * 1024];
        using var receiveTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(10)); // fail, never hang the suite
        await ws.ReceiveAsync(buf, receiveTimeout.Token);

        await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None);
        var result = await execTask.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Contains("disconnected", result, StringComparison.OrdinalIgnoreCase);
    }

    private static async Task WaitForConnectionAsync(BrowserBridgeServer server)
    {
        for (var i = 0; i < 100 && !server.IsExtensionConnected; i++)
            await Task.Delay(20);
        Assert.True(server.IsExtensionConnected, "Timed out waiting for bridge socket acceptance.");
    }

    // Minimal fakes (mirroring AgentsAndRoutinesTests patterns).
    private sealed class FakeCapture : IScreenCaptureService
    {
        private static readonly DisplayInfo Primary = new("PRIMARY", 0, 0, 1920, 1080, 1.0, true);
        public DisplayInfo ActiveDisplay { get; set; } = Primary;
        public DisplayInfo GetPrimaryDisplay() => Primary;
        public DisplayInfo GetActiveDisplay() => ActiveDisplay;
        public IReadOnlyList<DisplayInfo> GetDisplays() => [Primary];
        public Task<(string, int, int, DisplayInfo)> CaptureScreenAsync(int maxEdgePx = 1280, CancellationToken ct = default) =>
            Task.FromResult(("", 1280, 720, Primary));
    }

    private sealed class FakeUia : IUiaService
    {
        public int GetInteractiveControlsCount { get; private set; }
        public List<DisplayInfo> RequestedDisplays { get; } = [];
        public Func<DisplayInfo, IReadOnlyList<UiaElementInfo>>? ControlsForDisplay { get; init; }
        public ForegroundSignature GetForegroundSignature() => new(nint.Zero, "Test", "test", "");
        public IReadOnlyList<UiaElementInfo> GetInteractiveControls(DisplayInfo d, int max = 40)
        {
            GetInteractiveControlsCount++;
            RequestedDisplays.Add(d);
            return ControlsForDisplay?.Invoke(d) ?? [];
        }
        public string? ReadFocusedTextValue() => null;
    }

    private sealed class FakeScreenReader(
        Func<int, ScreenReadingSnapshot> freshSnapshotFactory,
        ScreenReadingSnapshot cachedSnapshot,
        Action? afterFreshCapture = null) : IScreenReaderService
    {
        public int ReadCount { get; private set; }
        public int FreshReadCount { get; private set; }
        public int FindBoundsCount { get; private set; }

        public Task<ScreenReadingSnapshot> ReadScreenAsync(CancellationToken ct = default)
        {
            ReadCount++;
            return Task.FromResult(cachedSnapshot);
        }

        public Task<ScreenReadingSnapshot> ReadFreshScreenAsync(CancellationToken ct = default)
        {
            FreshReadCount++;
            var snapshot = freshSnapshotFactory(FreshReadCount);
            afterFreshCapture?.Invoke();
            return Task.FromResult(snapshot);
        }

        public async Task<NormalizedRect?> FindTextBoundsAsync(string query, CancellationToken ct = default)
        {
            FindBoundsCount++;
            var snapshot = await ReadScreenAsync(ct);
            var line = snapshot.Lines.FirstOrDefault(l => l.Text.Contains(query, StringComparison.OrdinalIgnoreCase));
            return line?.Bounds;
        }
    }

    private sealed class FakeInput : IInputService
    {
        public int ClickAttemptCount { get; private set; }
        public List<(NormalizedPoint Target, DisplayInfo Display, string Button)> Clicks { get; } = [];
        public Exception? ClickException { get; set; }
        public NormalizedPoint GetCursorNormalized(DisplayInfo d) => new(500, 500);
        public void ClickAt(NormalizedPoint n, DisplayInfo d, string b = "left")
        {
            ClickAttemptCount++;
            if (ClickException is not null) throw ClickException;
            Clicks.Add((n, d, b));
        }
        public List<(NormalizedPoint From, NormalizedPoint To, DisplayInfo Display)> Drags { get; } = [];
        public List<string> Typed { get; } = [];
        public List<IReadOnlyList<string>> Hotkeys { get; } = [];
        public Exception? TypeException { get; set; }
        public Exception? HotkeyException { get; set; }
        public void DragAndDrop(NormalizedPoint f, NormalizedPoint t, DisplayInfo d) => Drags.Add((f, t, d));
        public void TypeText(string t)
        {
            if (TypeException is not null) throw TypeException;
            Typed.Add(t);
        }
        public void SendHotkeys(IReadOnlyList<string> k)
        {
            if (HotkeyException is not null) throw HotkeyException;
            Hotkeys.Add(k);
        }
        public void Scroll(DisplayInfo d, NormalizedPoint? h, string dir, int n) { }
        public bool OpenOrFocusApp(string a, IReadOnlyList<string>? args = null) => true;
        public bool SwitchWindow(string m, string? t = null) => true;
    }

    private sealed class FakeOverlay : IOverlayCanvas
    {
        public IReadOnlyList<DrawElement> LastShownElements { get; private set; } = [];
        public List<IReadOnlyList<DrawElement>> AppendedGroups { get; } = [];
        public int ClearCount { get; private set; }
        public List<(NormalizedPoint Point, string Button, DisplayInfo? Display)> ClickFlashes { get; } = [];
        public void ShowElements(IReadOnlyList<DrawElement> e, string? c = null)
        {
            if (e.Any(el => el.Kind == DrawElementKind.Clear))
            {
                Clear();
                return;
            }
            LastShownElements = e;
        }
        public void AppendElements(IReadOnlyList<DrawElement> e, string? c = null) => AppendedGroups.Add(e);
        public void Clear() => ClearCount++;
        public void FlashClickTarget(NormalizedPoint p, string b = "left", DisplayInfo? d = null) => ClickFlashes.Add((p, b, d));
        public void SetLiveCaption(string? c) { }
        public void ApplyScrollDelta(ScreenScrollDelta d) { }
        public void Dispose() { }
    }

    private sealed class FakeMcp : IMcpClientManager
    {
        public Task<IReadOnlyList<McpToolDescriptor>> RefreshToolsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<McpToolDescriptor>>([]);
        public IReadOnlyList<McpToolDescriptor> GetCachedTools() => [];
        public bool IsToolAllowlisted(string s, string t) => false;
        public void SetToolAllowlist(string s, string t, bool a) { }
        public Task<(bool, string)> InvokeToolAsync(string s, string t, string a, CancellationToken ct = default) => Task.FromResult((true, "ok"));
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class FakeBrowser : IBrowserBridge
    {
        public bool IsExtensionConnected => false;
        public Task<string> ExecuteAsync(string op, string payload, CancellationToken ct = default) => Task.FromResult("{}");
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
