using System.Diagnostics;
using cMdViewer.Core.Documents;
using cMdViewer.Core.Settings;
using cMdViewer.Services;
using cMdViewer.ViewModels;

namespace cMdViewer.Tests;

public sealed class MainWindowViewModelEditTests
{
    private const string GuideMarkdown = "# Guide\n\nBody.\n";
    private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(10);

    private static async Task CompleteAsync(MainWindowHarness harness, Task task)
    {
        var deadline = Stopwatch.GetTimestamp() + (long)(WaitTimeout.TotalSeconds * Stopwatch.Frequency);
        harness.Ui.Drain();
        while (!task.IsCompleted)
        {
            Assert.True(Stopwatch.GetTimestamp() < deadline, "Timed out waiting for the window.");
            harness.Ui.Drain();
            await Task.Delay(10);
        }

        await task;
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = Stopwatch.GetTimestamp() + (long)(WaitTimeout.TotalSeconds * Stopwatch.Frequency);
        while (!condition())
        {
            Assert.True(Stopwatch.GetTimestamp() < deadline, "Timed out waiting for the window.");
            await Task.Delay(10);
        }
    }

    /// <summary>Opens a document in the selected tab and starts editing it, then types so the tab has unsaved changes.</summary>
    private static async Task<(MainTab Tab, FakeMarkdownEditor Editor, string Path)> EditedTabAsync(MainWindowHarness harness, MainWindowViewModel window, string name)
    {
        var path = harness.WriteFile(name, GuideMarkdown);
        var tab = window.SelectedTab!;
        await tab.Document.OpenPathAsync(path);
        await CompleteAsync(harness, tab.Document.ToggleEditCommand.ExecuteAsync(null));
        var editor = harness.Tabs.Editing.Editors.Latest;
        editor.Type("# Changed\n");
        return (tab, editor, path);
    }

    [Fact]
    public async Task ClosingATabWithUnsavedChanges_AsksFirst_AndCancelKeepsTheTab()
    {
        using var harness = new MainWindowHarness(new AppSettings());
        var window = harness.CreateWindow();
        var (first, _, _) = await EditedTabAsync(harness, window, "one.md");
        var second = window.AddTab();
        harness.Tabs.Editing.Prompt.Choice = UnsavedChangesChoice.Cancel;

        window.CloseTabCommand.Execute(first);
        harness.Ui.Drain();
        await WaitUntilAsync(() => harness.Tabs.Editing.Prompt.SaveQuestions.Count == 1);

        Assert.Equal(["one.md"], harness.Tabs.Editing.Prompt.SaveQuestions);
        Assert.Equal([first, second], window.Tabs);
        Assert.Empty(harness.Tabs.Disposed);
    }

    [Fact]
    public async Task ClosingATabWithUnsavedChanges_AndSaving_SavesTheFileThenClosesTheTab()
    {
        using var harness = new MainWindowHarness(new AppSettings());
        var window = harness.CreateWindow();
        var (first, _, path) = await EditedTabAsync(harness, window, "one.md");
        var second = window.AddTab();
        harness.Tabs.Editing.Prompt.Choice = UnsavedChangesChoice.Save;

        window.CloseTabCommand.Execute(first);
        harness.Ui.Drain();
        await WaitUntilAsync(() => window.Tabs.Count == 1);

        Assert.Equal("# Changed\n", File.ReadAllText(path));
        Assert.Equal([second], window.Tabs);
        Assert.Equal([first.Document], harness.Tabs.Disposed);
    }

    [Fact]
    public async Task ClosingATabWithUnsavedChanges_AndDiscarding_ClosesItWithoutTouchingTheFile()
    {
        using var harness = new MainWindowHarness(new AppSettings());
        var window = harness.CreateWindow();
        var (first, _, path) = await EditedTabAsync(harness, window, "one.md");
        window.AddTab();
        harness.Tabs.Editing.Prompt.Choice = UnsavedChangesChoice.Discard;

        window.CloseTabCommand.Execute(first);
        harness.Ui.Drain();
        await WaitUntilAsync(() => window.Tabs.Count == 1);

        Assert.Equal(GuideMarkdown, File.ReadAllText(path));
    }

    [Fact]
    public async Task ClosingACleanTab_NeverAsks()
    {
        using var harness = new MainWindowHarness(new AppSettings());
        var window = harness.CreateWindow();
        var (first, editor, _) = await EditedTabAsync(harness, window, "one.md");
        editor.MarkSaved();
        window.AddTab();

        window.CloseTabCommand.Execute(first);

        Assert.Single(window.Tabs);
        Assert.Empty(harness.Tabs.Editing.Prompt.SaveQuestions);
    }

    [Fact]
    public async Task TheWindowKnowsWhetherAnyTabHasUnsavedChanges()
    {
        using var harness = new MainWindowHarness(new AppSettings());
        var window = harness.CreateWindow();
        Assert.False(window.HasUnsavedChanges);

        var (_, editor, _) = await EditedTabAsync(harness, window, "one.md");
        Assert.True(window.HasUnsavedChanges);

        editor.MarkSaved();
        Assert.False(window.HasUnsavedChanges);
    }

    [Fact]
    public async Task ConfirmClose_AsksAboutEachTabWithChanges_AndStopsAtTheFirstCancel()
    {
        using var harness = new MainWindowHarness(new AppSettings());
        var window = harness.CreateWindow();
        await EditedTabAsync(harness, window, "one.md");
        window.AddTab();
        await EditedTabAsync(harness, window, "two.md");
        harness.Tabs.Editing.Prompt.Choice = UnsavedChangesChoice.Cancel;

        var mayClose = window.ConfirmCloseAsync();
        await CompleteAsync(harness, mayClose);

        Assert.False(await mayClose);
        Assert.Equal(["one.md"], harness.Tabs.Editing.Prompt.SaveQuestions);
    }

    [Fact]
    public async Task ConfirmClose_WhenEveryTabIsSavedOrDiscarded_LetsTheWindowClose()
    {
        using var harness = new MainWindowHarness(new AppSettings());
        var window = harness.CreateWindow();
        var (_, _, firstPath) = await EditedTabAsync(harness, window, "one.md");
        window.AddTab();
        var (_, _, secondPath) = await EditedTabAsync(harness, window, "two.md");
        harness.Tabs.Editing.Prompt.Choice = UnsavedChangesChoice.Save;

        var mayClose = window.ConfirmCloseAsync();
        await CompleteAsync(harness, mayClose);

        Assert.True(await mayClose);
        Assert.Equal("# Changed\n", File.ReadAllText(firstPath));
        Assert.Equal("# Changed\n", File.ReadAllText(secondPath));
        Assert.False(window.HasUnsavedChanges);
    }
}
