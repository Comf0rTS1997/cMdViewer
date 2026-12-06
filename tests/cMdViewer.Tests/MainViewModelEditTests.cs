using System.Diagnostics;
using cMdViewer.Core.Documents;
using cMdViewer.Core.Editing;
using cMdViewer.Core.Rendering;
using cMdViewer.Core.Settings;
using cMdViewer.Services;
using cMdViewer.ViewModels;

namespace cMdViewer.Tests;

public sealed class MainViewModelEditTests
{
    private const string GuideMarkdown = "# Intro\n\nSome text.\n\n## Details\n\nMore text.\n";
    private const string OtherMarkdown = "# Other\n\nBody.\n";
    private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(10);

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = Stopwatch.GetTimestamp() + (long)(WaitTimeout.TotalSeconds * Stopwatch.Frequency);
        while (!condition())
        {
            Assert.True(Stopwatch.GetTimestamp() < deadline, "Timed out waiting for the view model.");
            await Task.Delay(PollInterval);
        }
    }

    /// <summary>Lets the dialog's yield and any other held yield go, until the command is done.</summary>
    private static async Task CompleteAsync(MainViewModelHarness harness, Task task)
    {
        var deadline = Stopwatch.GetTimestamp() + (long)(WaitTimeout.TotalSeconds * Stopwatch.Frequency);
        harness.Ui.Drain();
        while (!task.IsCompleted)
        {
            Assert.True(Stopwatch.GetTimestamp() < deadline, "Timed out waiting for the command.");
            harness.Ui.Drain();
            await Task.Delay(PollInterval);
        }

        await task;
    }

    private static async Task<(string Path, FakeMarkdownEditor Editor)> OpenEditingAsync(MainViewModelHarness harness, string markdown)
    {
        var path = harness.WriteFile("guide.md", markdown);
        await harness.ViewModel.OpenPathAsync(path);
        await CompleteAsync(harness, harness.ViewModel.ToggleEditCommand.ExecuteAsync(null));

        // The editor is revealed once the view has had its layout pass; tests start after that, as the user would.
        var editor = harness.Editors.Latest;
        await WaitUntilAsync(() => editor.FocusCount > 0);
        return (path, editor);
    }

    private static Task<(string Path, FakeMarkdownEditor Editor)> OpenEditingAsync(MainViewModelHarness harness) => OpenEditingAsync(harness, GuideMarkdown);

    [Fact]
    public async Task TheFindTerm_IsMarkedInTheEditor_WhileTheFindBoxIsOpen()
    {
        using var harness = new MainViewModelHarness();
        var (_, editor) = await OpenEditingAsync(harness);
        var viewModel = harness.ViewModel;

        viewModel.ShowFindCommand.Execute(null);
        viewModel.FindText = "text";
        Assert.Equal("text", editor.SearchTerms[^1]);

        viewModel.FindText = "tex";
        Assert.Equal("tex", editor.SearchTerms[^1]);

        viewModel.FindText = string.Empty;
        Assert.Equal(string.Empty, editor.SearchTerms[^1]);

        viewModel.FindText = "more";
        viewModel.CloseFindCommand.Execute(null);
        Assert.Equal(string.Empty, editor.SearchTerms[^1]);

        viewModel.ShowFindCommand.Execute(null);
        Assert.Equal("more", editor.SearchTerms[^1]);
    }

    [Fact]
    public async Task AnEditorOpenedWhileFinding_StartsWithTheTermMarked_AndOneOpenedOtherwiseMarksNothing()
    {
        using var harness = new MainViewModelHarness();
        await harness.ViewModel.OpenPathAsync(harness.WriteFile("guide.md", GuideMarkdown));
        harness.ViewModel.ShowFindCommand.Execute(null);
        harness.ViewModel.FindText = "text";

        await CompleteAsync(harness, harness.ViewModel.ToggleEditCommand.ExecuteAsync(null));
        Assert.Equal("text", harness.Editors.Latest.SearchTerms[^1]);

        await CompleteAsync(harness, harness.ViewModel.ToggleEditCommand.ExecuteAsync(null));
        harness.ViewModel.CloseFindCommand.Execute(null);
        await CompleteAsync(harness, harness.ViewModel.ToggleEditCommand.ExecuteAsync(null));
        Assert.All(harness.Editors.Latest.SearchTerms, term => Assert.Equal(string.Empty, term));
    }

    [Fact]
    public async Task OpeningADocument_CreatesNoEditor_SoNothingOfItIsLoaded()
    {
        using var harness = new MainViewModelHarness();

        await harness.ViewModel.OpenPathAsync(harness.WriteFile("guide.md", GuideMarkdown));

        Assert.Empty(harness.Editors.Created);
        Assert.Null(harness.ViewModel.Editor);
        Assert.False(harness.ViewModel.IsEditing);
    }

    [Fact]
    public async Task ToggleEdit_WithoutADocument_CannotRun()
    {
        using var harness = new MainViewModelHarness();

        Assert.False(harness.ViewModel.ToggleEditCommand.CanExecute(null));

        await harness.ViewModel.OpenPathAsync(harness.WriteFile("guide.md", GuideMarkdown));

        Assert.True(harness.ViewModel.ToggleEditCommand.CanExecute(null));
    }

    [Fact]
    public async Task ToggleEdit_OpensAnEditorOnTheFile_WithTheSettingsAppliedAndFocus()
    {
        using var harness = new MainViewModelHarness(new AppSettings { ShowLineNumbers = false, CodeFontFamily = "Consolas", FontSize = 16, ZoomPercent = 150 });

        var (_, editor) = await OpenEditingAsync(harness);
        await WaitUntilAsync(() => editor.FocusCount == 1);

        Assert.True(harness.ViewModel.IsEditing);
        Assert.Same(editor, harness.ViewModel.Editor);
        Assert.Equal(GuideMarkdown, editor.Text);
        Assert.False(harness.ViewModel.IsDirty);
        Assert.False(editor.ShowLineNumbers);
        var appearance = Assert.Single(editor.Appearances);
        Assert.Equal("Consolas", appearance.FontFamily);
        Assert.Equal(16 * 0.875 * 1.5, appearance.FontSize, 6);
    }

    [Fact]
    public async Task ToggleEdit_Again_ClosesAndDisposesTheEditor_AndTheTabKeepsReading()
    {
        using var harness = new MainViewModelHarness();
        var (_, editor) = await OpenEditingAsync(harness);

        await CompleteAsync(harness, harness.ViewModel.ToggleEditCommand.ExecuteAsync(null));

        Assert.False(harness.ViewModel.IsEditing);
        Assert.Null(harness.ViewModel.Editor);
        Assert.True(editor.IsDisposed);
        Assert.False(editor.HasSubscribers);
        Assert.True(harness.ViewModel.HasDocument);
    }

    [Fact]
    public async Task ToggleEdit_OnAVeryLargeDocument_ShowsAMessageAndCreatesNoEditor()
    {
        var policy = new MainWindowedLoadPolicy(20, 1000, TimeSpan.Zero);
        using var harness = new MainViewModelHarness(new AppSettings(), new FakeUiDispatcher(), new MarkdownDocumentRenderer(), policy);
        await harness.ViewModel.OpenPathAsync(harness.WriteFile("big.md", "# A\n\n" + new string('x', 200) + "\n\n# B\n\n" + new string('y', 200)));
        Assert.True(harness.ViewModel.IsWindowed);

        await CompleteAsync(harness, harness.ViewModel.ToggleEditCommand.ExecuteAsync(null));

        Assert.Empty(harness.Editors.Created);
        Assert.Contains("reading only", harness.ViewModel.ErrorMessage);
    }

    [Fact]
    public async Task ToggleEdit_OnADocumentOverTheEditLimit_ShowsAMessageAndCreatesNoEditor()
    {
        using var harness = new MainViewModelHarness(new AppSettings(), new FakeUiDispatcher(), new SingleSectionRenderer(), MainWindowedLoadPolicy.Default);
        var path = harness.WriteFile("huge.md", "# Huge\n");
        await harness.ViewModel.OpenPathAsync(path);
        var huge = new string('a', EditorLimits.MaxEditableChars + 1);
        harness.Reader.PendingRead = new TaskCompletionSource<DocumentSource>();
        harness.Reader.PendingRead.SetResult(new DocumentSource(path, huge, "UTF-8", huge.Length));

        await CompleteAsync(harness, harness.ViewModel.ToggleEditCommand.ExecuteAsync(null));

        Assert.Empty(harness.Editors.Created);
        Assert.Contains("more than can be edited", harness.ViewModel.ErrorMessage);
        Assert.False(harness.ViewModel.IsEditing);
    }

    [Fact]
    public async Task ToggleEdit_WhenTheEditorCannotBeCreated_ShowsTheReasonAndStaysReading()
    {
        using var harness = new MainViewModelHarness();
        harness.Editors.Failure = new FileNotFoundException("cMdViewer.Editor.dll is missing");
        await harness.ViewModel.OpenPathAsync(harness.WriteFile("guide.md", GuideMarkdown));

        await CompleteAsync(harness, harness.ViewModel.ToggleEditCommand.ExecuteAsync(null));

        Assert.False(harness.ViewModel.IsEditing);
        Assert.Contains("Could not edit \"guide.md\"", harness.ViewModel.ErrorMessage);
        Assert.Contains("missing", harness.ViewModel.ErrorMessage);
    }

    [Fact]
    public async Task ToggleEdit_OnAMissingFile_ShowsTheFailure()
    {
        using var harness = new MainViewModelHarness();
        var path = harness.WriteFile("guide.md", GuideMarkdown);
        await harness.ViewModel.OpenPathAsync(path);
        harness.Reader.Failure = new IOException("the disk went away");

        await CompleteAsync(harness, harness.ViewModel.ToggleEditCommand.ExecuteAsync(null));

        Assert.False(harness.ViewModel.IsEditing);
        Assert.Contains("the disk went away", harness.ViewModel.ErrorMessage);
    }

    [Fact]
    public async Task Typing_ShowsTheNewTextInThePreview_WithoutLeavingThePlaceOrReloadingTheDocument()
    {
        using var harness = new MainViewModelHarness();
        var (path, editor) = await OpenEditingAsync(harness);
        var shows = harness.Surface.Shows.Count;

        editor.Type("# Fresh\n\nNew words.\n\n## Part two\n");
        await WaitUntilAsync(() => harness.Surface.Refreshes.Count >= 1 && harness.ViewModel.Outline.Count == 2);

        var refresh = harness.Surface.Refreshes[^1];
        Assert.Equal(path, refresh.Path);
        Assert.True(refresh.KeepPosition);
        Assert.Contains("New words.", refresh.Html);
        Assert.Equal(["fresh", "part-two"], harness.ViewModel.Outline.Select(item => item.Id));
        Assert.Equal(shows, harness.Surface.Shows.Count);
        Assert.False(harness.ViewModel.IsLoading);
    }

    [Fact]
    public async Task ABurstOfTyping_EndsWithThePreviewOfTheLastText()
    {
        using var harness = new MainViewModelHarness();
        var (_, editor) = await OpenEditingAsync(harness);

        foreach (var word in new[] { "one", "two", "three", "four" })
        {
            editor.Type($"# {word}\n");
        }

        await WaitUntilAsync(() => harness.Surface.Refreshes.Count >= 1 && harness.Surface.Refreshes[^1].Html.Contains("four"));
    }

    [Fact]
    public async Task TheOutlineIsOnlyRebuiltWhenAHeadingCameOrWent_AndItsLinesStayCurrent()
    {
        using var harness = new MainViewModelHarness();
        var (_, editor) = await OpenEditingAsync(harness);
        var items = harness.ViewModel.Outline.ToArray();
        Assert.Equal([0, 4], items.Select(item => item.Line));

        editor.Type("# Intro\n\nSome text.\n\nA new line of text.\n\n## Details\n\nMore text.\n");
        await WaitUntilAsync(() => harness.Surface.Refreshes.Count >= 1 && items[1].Line == 6);

        Assert.Equal(items, harness.ViewModel.Outline.ToArray());
    }

    [Fact]
    public async Task TheSelectedHeading_SurvivesTheOutlineBeingRebuilt_WithoutScrollingThePage()
    {
        using var harness = new MainViewModelHarness();
        var (_, editor) = await OpenEditingAsync(harness);
        harness.Surface.RaiseActiveHeading("details");
        Assert.Equal("details", harness.ViewModel.SelectedHeading?.Id);
        harness.Surface.ScrolledTo.Clear();

        editor.Type(GuideMarkdown + "\n## More\n");
        await WaitUntilAsync(() => harness.ViewModel.Outline.Count == 3);

        Assert.Equal("details", harness.ViewModel.SelectedHeading?.Id);
        Assert.Empty(harness.Surface.ScrolledTo);
    }

    [Fact]
    public async Task Typing_MarksTheTabModified_InItsTitleAndStatus()
    {
        using var harness = new MainViewModelHarness();
        var (_, editor) = await OpenEditingAsync(harness);
        Assert.Equal("guide.md", harness.ViewModel.DocumentTitle);

        editor.Type(GuideMarkdown + "more\n");

        Assert.True(harness.ViewModel.IsDirty);
        Assert.True(harness.ViewModel.HasUnsavedChanges);
        Assert.Equal("guide.md*", harness.ViewModel.DocumentTitle);
        Assert.Equal("guide.md* - cMdViewer", harness.ViewModel.WindowTitle);
        Assert.True(harness.ViewModel.SaveCommand.CanExecute(null));
        Assert.Contains("modified", harness.ViewModel.StatusDetails);
    }

    [Fact]
    public async Task Save_WritesTheEditorTextToTheFile_AndTheTabIsCleanAgain()
    {
        using var harness = new MainViewModelHarness();
        var (path, editor) = await OpenEditingAsync(harness);
        editor.Type("# Saved\n\nBy the editor.\n");

        await harness.ViewModel.SaveCommand.ExecuteAsync(null);

        Assert.Equal("# Saved\n\nBy the editor.\n", File.ReadAllText(path));
        Assert.False(harness.ViewModel.IsDirty);
        Assert.False(editor.IsModified);
        Assert.Equal("guide.md", harness.ViewModel.DocumentTitle);
        Assert.False(harness.ViewModel.SaveCommand.CanExecute(null));
        Assert.DoesNotContain("modified", harness.ViewModel.StatusDetails);
        Assert.Null(harness.ViewModel.ErrorMessage);
    }

    [Fact]
    public async Task Save_WritesTheFileInTheEncodingItWasReadIn()
    {
        using var harness = new MainViewModelHarness();
        harness.Reader.Encoding = DocumentEncodings.Utf16Le;
        var (path, editor) = await OpenEditingAsync(harness);
        editor.Type("# Hé\n");

        await harness.ViewModel.SaveCommand.ExecuteAsync(null);

        Assert.Equal([.. DocumentEncodings.Utf16Le.GetPreamble(), .. DocumentEncodings.Utf16Le.GetBytes("# Hé\n")], File.ReadAllBytes(path));
        Assert.Contains("UTF-16 LE", harness.ViewModel.StatusDetails);
    }

    [Fact]
    public async Task Save_WhileTheUserTypes_LeavesTheTabModified()
    {
        using var harness = new MainViewModelHarness();
        var (path, editor) = await OpenEditingAsync(harness);
        harness.Editing.Writer = new HookedDocumentWriter(new DocumentWriter(), () => editor.Type("typed during the write\n"));
        editor.Type("first\n");

        await harness.ViewModel.SaveCommand.ExecuteAsync(null);

        Assert.Equal("first\n", File.ReadAllText(path));
        Assert.True(harness.ViewModel.IsDirty);
        Assert.True(editor.IsModified);
    }

    [Fact]
    public async Task Save_WhenTheFileCannotBeWritten_ShowsTheReasonAndStaysModified()
    {
        using var harness = new MainViewModelHarness();
        var (path, editor) = await OpenEditingAsync(harness);
        harness.Editing.Writer = new FailingDocumentWriter(new UnauthorizedAccessException("Access to the path is denied."));
        editor.Type("changed\n");

        await harness.ViewModel.SaveCommand.ExecuteAsync(null);

        Assert.Contains("Could not save \"guide.md\"", harness.ViewModel.ErrorMessage);
        Assert.Contains("denied", harness.ViewModel.ErrorMessage);
        Assert.True(harness.ViewModel.IsDirty);
        Assert.Equal(GuideMarkdown, File.ReadAllText(path));
    }

    [Fact]
    public async Task ShortcutsFromThePage_ToggleAndSave()
    {
        using var harness = new MainViewModelHarness();
        var path = harness.WriteFile("guide.md", GuideMarkdown);
        await harness.ViewModel.OpenPathAsync(path);

        harness.Surface.RaiseShortcut("toggleEdit");
        await WaitUntilAsync(() => harness.ViewModel.IsEditing);
        harness.Editors.Latest.Type("# Typed\n");
        harness.Surface.RaiseShortcut("save");
        await WaitUntilAsync(() => !harness.ViewModel.IsDirty);

        Assert.Equal("# Typed\n", File.ReadAllText(path));
    }

    [Fact]
    public async Task LeavingTheEditorModified_AsksAboutTheFile_AndCancelKeepsEverything()
    {
        using var harness = new MainViewModelHarness();
        var (_, editor) = await OpenEditingAsync(harness);
        editor.Type("changed\n");
        harness.Prompt.Choice = UnsavedChangesChoice.Cancel;

        await CompleteAsync(harness, harness.ViewModel.ToggleEditCommand.ExecuteAsync(null));

        Assert.Equal(["guide.md"], harness.Prompt.SaveQuestions);
        Assert.True(harness.ViewModel.IsEditing);
        Assert.False(editor.IsDisposed);
        Assert.True(harness.ViewModel.IsDirty);
    }

    [Fact]
    public async Task LeavingTheEditorModified_AndSaving_WritesTheFileAndShowsTheLastTextInThePreview()
    {
        using var harness = new MainViewModelHarness();
        var (path, editor) = await OpenEditingAsync(harness);
        editor.Type("# Last words\n");
        harness.Prompt.Choice = UnsavedChangesChoice.Save;

        await CompleteAsync(harness, harness.ViewModel.ToggleEditCommand.ExecuteAsync(null));

        Assert.Equal("# Last words\n", File.ReadAllText(path));
        Assert.False(harness.ViewModel.IsEditing);
        Assert.True(editor.IsDisposed);
        Assert.Contains("Last words", harness.Surface.Refreshes[^1].Html);
        Assert.Equal("guide.md", harness.ViewModel.DocumentTitle);
    }

    [Fact]
    public async Task LeavingTheEditorModified_AndDiscarding_ReloadsTheFileFromDisk()
    {
        using var harness = new MainViewModelHarness();
        var (path, editor) = await OpenEditingAsync(harness);
        var shows = harness.Surface.Shows.Count;
        editor.Type("thrown away\n");
        harness.Prompt.Choice = UnsavedChangesChoice.Discard;

        await CompleteAsync(harness, harness.ViewModel.ToggleEditCommand.ExecuteAsync(null));
        await WaitUntilAsync(() => harness.Surface.Shows.Count == shows + 1 && !harness.ViewModel.IsLoading);

        Assert.Equal(GuideMarkdown, File.ReadAllText(path));
        Assert.False(harness.ViewModel.IsEditing);
        Assert.False(harness.ViewModel.IsDirty);
        Assert.True(harness.Surface.Shows[^1].KeepPosition);
        Assert.Contains("Intro", harness.Surface.Shows[^1].Html);
    }

    [Fact]
    public async Task LeavingTheEditorModified_AndFailingToSave_KeepsTheEditorOpen()
    {
        using var harness = new MainViewModelHarness();
        var (_, editor) = await OpenEditingAsync(harness);
        harness.Editing.Writer = new FailingDocumentWriter(new IOException("disk full"));
        editor.Type("changed\n");
        harness.Prompt.Choice = UnsavedChangesChoice.Save;

        await CompleteAsync(harness, harness.ViewModel.ToggleEditCommand.ExecuteAsync(null));

        Assert.True(harness.ViewModel.IsEditing);
        Assert.Contains("disk full", harness.ViewModel.ErrorMessage);
    }

    [Fact]
    public async Task GoingToAnotherDocument_WhileEditingCleanly_ClosesTheEditorWithoutAsking()
    {
        using var harness = new MainViewModelHarness();
        var (_, editor) = await OpenEditingAsync(harness);
        var other = harness.WriteFile("other.md", OtherMarkdown);

        await harness.ViewModel.OpenPathAsync(other);

        Assert.Equal(other, harness.ViewModel.DocumentPath);
        Assert.False(harness.ViewModel.IsEditing);
        Assert.True(editor.IsDisposed);
        Assert.Empty(harness.Prompt.SaveQuestions);
    }

    [Fact]
    public async Task GoingToAnotherDocument_WhileModified_AsksFirst_AndCancelStaysPut()
    {
        using var harness = new MainViewModelHarness();
        var (path, editor) = await OpenEditingAsync(harness);
        editor.Type("changed\n");
        harness.Prompt.Choice = UnsavedChangesChoice.Cancel;
        var other = harness.WriteFile("other.md", OtherMarkdown);

        await CompleteAsync(harness, harness.ViewModel.OpenPathAsync(other));

        Assert.Equal(path, harness.ViewModel.DocumentPath);
        Assert.True(harness.ViewModel.IsEditing);
        Assert.Equal(["guide.md"], harness.Prompt.SaveQuestions);
    }

    [Fact]
    public async Task GoingToAnotherDocument_WhileModified_AndSaving_SavesThenOpensIt()
    {
        using var harness = new MainViewModelHarness();
        var (path, editor) = await OpenEditingAsync(harness);
        editor.Type("saved first\n");
        harness.Prompt.Choice = UnsavedChangesChoice.Save;
        var other = harness.WriteFile("other.md", OtherMarkdown);

        await CompleteAsync(harness, harness.ViewModel.OpenPathAsync(other));

        Assert.Equal("saved first\n", File.ReadAllText(path));
        Assert.Equal(other, harness.ViewModel.DocumentPath);
        Assert.False(harness.ViewModel.IsEditing);
    }

    [Fact]
    public async Task ConfirmClose_OfACleanTab_NeedsNoAnswer()
    {
        using var harness = new MainViewModelHarness();
        await OpenEditingAsync(harness);

        Assert.True(await harness.ViewModel.ConfirmCloseAsync());
        Assert.Empty(harness.Prompt.SaveQuestions);
    }

    [Theory]
    [InlineData(UnsavedChangesChoice.Cancel, false)]
    [InlineData(UnsavedChangesChoice.Save, true)]
    [InlineData(UnsavedChangesChoice.Discard, true)]
    public async Task ConfirmClose_OfAModifiedTab_FollowsTheAnswer(UnsavedChangesChoice choice, bool mayClose)
    {
        using var harness = new MainViewModelHarness();
        var (path, editor) = await OpenEditingAsync(harness);
        editor.Type("changed\n");
        harness.Prompt.Choice = choice;
        var closing = harness.ViewModel.ConfirmCloseAsync();
        await CompleteAsync(harness, closing);

        Assert.Equal(mayClose, await closing);
        Assert.Equal(choice == UnsavedChangesChoice.Save ? "changed\n" : GuideMarkdown, File.ReadAllText(path));

        // Whatever was thrown away or saved must not be asked about again by the window that holds the tab.
        Assert.Equal(choice == UnsavedChangesChoice.Cancel, harness.ViewModel.HasUnsavedChanges);
    }

    [Fact]
    public async Task Reload_WhileModified_AsksToDiscard_AndNoKeepsTheEdits()
    {
        using var harness = new MainViewModelHarness();
        var (path, editor) = await OpenEditingAsync(harness);
        editor.Type("mine\n");
        harness.Prompt.DiscardAnswer = false;
        File.WriteAllText(path, "# Elsewhere\n");

        await CompleteAsync(harness, harness.ViewModel.ReloadCommand.ExecuteAsync(null));

        Assert.Equal(["guide.md"], harness.Prompt.DiscardQuestions);
        Assert.Equal("mine\n", editor.Text);
    }

    [Fact]
    public async Task Reload_WhileModified_AndYes_ReplacesTheEditorTextWithTheFile()
    {
        using var harness = new MainViewModelHarness();
        var (path, editor) = await OpenEditingAsync(harness);
        editor.Type("mine\n");
        harness.Prompt.DiscardAnswer = true;
        File.WriteAllText(path, "# Elsewhere\n");

        await CompleteAsync(harness, harness.ViewModel.ReloadCommand.ExecuteAsync(null));

        Assert.Equal("# Elsewhere\n", editor.Text);
        Assert.False(harness.ViewModel.IsDirty);
    }

    [Fact]
    public async Task Reload_WhileNotModified_ReplacesTheTextWithoutAsking()
    {
        using var harness = new MainViewModelHarness();
        var (path, editor) = await OpenEditingAsync(harness);
        File.WriteAllText(path, "# Newer\n");

        await CompleteAsync(harness, harness.ViewModel.ReloadCommand.ExecuteAsync(null));

        Assert.Equal("# Newer\n", editor.Text);
        Assert.Empty(harness.Prompt.DiscardQuestions);
    }

    [Fact]
    public async Task ADocumentChangedOnDisk_WhileEditingCleanly_IsLoadedIntoTheEditor()
    {
        using var harness = new MainViewModelHarness();
        var (path, editor) = await OpenEditingAsync(harness);
        var shows = harness.Surface.Shows.Count;

        await File.WriteAllTextAsync(path, "# From another program\n");
        await WaitUntilAsync(() => editor.Text == "# From another program\n");
        await WaitUntilAsync(() => harness.Surface.Refreshes.Count >= 1 && harness.Surface.Refreshes[^1].Html.Contains("another program"));

        Assert.Equal(shows, harness.Surface.Shows.Count);
        Assert.False(harness.ViewModel.IsDirty);
        Assert.Contains("another program", harness.Surface.Refreshes[^1].Html);
    }

    [Fact]
    public async Task ADocumentChangedOnDisk_WhileModified_KeepsTheEditsAndSaysSo()
    {
        using var harness = new MainViewModelHarness();
        var (path, editor) = await OpenEditingAsync(harness);
        editor.Type("my edits\n");

        await File.WriteAllTextAsync(path, "# From another program\n");
        await WaitUntilAsync(() => harness.ViewModel.ErrorMessage is not null);

        Assert.Equal("my edits\n", editor.Text);
        Assert.Contains("changed on disk", harness.ViewModel.ErrorMessage);
        Assert.True(harness.ViewModel.IsDirty);
    }

    [Fact]
    public async Task TheChangeASaveCausesOnDisk_IsRecognisedAsTheTabsOwn_AndLeavesTheEditorAlone()
    {
        using var harness = new MainViewModelHarness();
        var (_, editor) = await OpenEditingAsync(harness);
        editor.Type("# Mine\n");
        var readsBefore = harness.Reader.Reads;

        await harness.ViewModel.SaveCommand.ExecuteAsync(null);

        // The watcher reports the save after its quiet period and reads the file; that read must find nothing to reload.
        await Task.Delay(TimeSpan.FromMilliseconds(900));

        Assert.True(harness.Reader.Reads > readsBefore);
        Assert.Equal(0, editor.ReplaceCount);
        Assert.Null(harness.ViewModel.ErrorMessage);
    }

    [Fact]
    public async Task TypingAfterASave_IsNotTakenForAChangeByAnotherProgram()
    {
        using var harness = new MainViewModelHarness();
        var (_, editor) = await OpenEditingAsync(harness);
        editor.Type("# Saved\n");
        var readsBefore = harness.Reader.Reads;
        await harness.ViewModel.SaveCommand.ExecuteAsync(null);

        // The watcher reports the save only after its quiet period; by then the user has typed on.
        editor.Type("# Saved\n\nAnd typed on.\n");
        await Task.Delay(TimeSpan.FromMilliseconds(900));

        Assert.True(harness.Reader.Reads > readsBefore);
        Assert.Null(harness.ViewModel.ErrorMessage);
        Assert.Equal("# Saved\n\nAnd typed on.\n", editor.Text);
        Assert.Equal(0, editor.ReplaceCount);
        Assert.True(harness.ViewModel.IsDirty);
    }

    [Fact]
    public async Task SavingInAPrompt_WhileTheUserTypes_KeepsTheEditorOpenForWhatWasTyped()
    {
        using var harness = new MainViewModelHarness();
        var (_, editor) = await OpenEditingAsync(harness);
        harness.Editing.Writer = new HookedDocumentWriter(new DocumentWriter(), () => editor.Type("typed while saving\n"));
        editor.Type("first\n");
        harness.Prompt.Choice = UnsavedChangesChoice.Save;

        await CompleteAsync(harness, harness.ViewModel.ToggleEditCommand.ExecuteAsync(null));

        Assert.True(harness.ViewModel.IsEditing);
        Assert.False(editor.IsDisposed);
        Assert.Equal("typed while saving\n", editor.Text);
        Assert.True(harness.ViewModel.IsDirty);
    }

    [Fact]
    public async Task ACloseThatIsCalledOffAfterADiscard_ShowsTheFileAgainInTheReadingView()
    {
        using var harness = new MainViewModelHarness();
        var (_, editor) = await OpenEditingAsync(harness);
        var shows = harness.Surface.Shows.Count;
        editor.Type("thrown away\n");
        harness.Prompt.Choice = UnsavedChangesChoice.Discard;

        var closing = harness.ViewModel.ConfirmCloseAsync();
        await CompleteAsync(harness, closing);
        await WaitUntilAsync(() => harness.Surface.Shows.Count == shows + 1 && !harness.ViewModel.IsLoading);

        Assert.True(await closing);
        Assert.False(harness.ViewModel.IsEditing);
        Assert.Contains("Intro", harness.Surface.Shows[^1].Html);
    }

    [Fact]
    public async Task OutsideChangesThatArriveOutOfOrder_NeverLetTheOlderTextWin()
    {
        using var harness = new MainViewModelHarness();
        var (path, editor) = await OpenEditingAsync(harness);
        var slow = new TaskCompletionSource<DocumentSource>();
        harness.Reader.PendingRead = slow;
        var first = harness.ViewModel.ReloadCommand.ExecuteAsync(null);
        File.WriteAllText(path, "# Newer\n");

        await CompleteAsync(harness, harness.ViewModel.ReloadCommand.ExecuteAsync(null));
        slow.SetResult(new DocumentSource(path, "# Older\n", "UTF-8", 8));
        await CompleteAsync(harness, first);

        Assert.Equal("# Newer\n", editor.Text);
        Assert.Equal(1, editor.ReplaceCount);
    }

    [Fact]
    public async Task AnOutsideChangeThatMakesTheFileTooLargeToEdit_ClosesTheEditorAndSaysWhy()
    {
        using var harness = new MainViewModelHarness();
        var (path, editor) = await OpenEditingAsync(harness);
        var huge = new string('a', EditorLimits.MaxEditableChars + 1);
        harness.Reader.PendingRead = new TaskCompletionSource<DocumentSource>();
        harness.Reader.PendingRead.SetResult(new DocumentSource(path, huge, "UTF-8", huge.Length));

        await CompleteAsync(harness, harness.ViewModel.ReloadCommand.ExecuteAsync(null));

        Assert.False(harness.ViewModel.IsEditing);
        Assert.True(editor.IsDisposed);
        Assert.Equal(0, editor.ReplaceCount);
        Assert.Contains("more than can be edited", harness.ViewModel.ErrorMessage);
    }

    [Fact]
    public async Task AnOutsideChangeOfOnlyTheEncoding_IsWhatTheNextSaveWritesIn()
    {
        using var harness = new MainViewModelHarness();
        var (path, editor) = await OpenEditingAsync(harness);
        var reads = harness.Reader.Reads;
        harness.Reader.Encoding = DocumentEncodings.Utf16Le;

        // The text stays the same; the other program only saved it in another encoding.
        await File.WriteAllTextAsync(path, GuideMarkdown, new System.Text.UTF8Encoding(false));
        await WaitUntilAsync(() => harness.Reader.Reads > reads);
        await Task.Delay(100);
        editor.Type("# After\n");
        await harness.ViewModel.SaveCommand.ExecuteAsync(null);

        Assert.Equal(DocumentEncodings.Utf16Le.GetPreamble(), File.ReadAllBytes(path)[..2]);
        Assert.Equal(0, editor.ReplaceCount);
    }

    [Fact]
    public async Task ARetitledHeading_ShowsItsNewTextInTheOutlineEvenWhenItsIdStaysTheSame()
    {
        using var harness = new MainViewModelHarness();
        var (_, editor) = await OpenEditingAsync(harness);
        Assert.Equal("Intro", harness.ViewModel.Outline[0].Text);

        editor.Type(GuideMarkdown.Replace("# Intro", "# INTRO", StringComparison.Ordinal));
        await WaitUntilAsync(() => harness.ViewModel.Outline[0].Text == "INTRO");

        Assert.Equal("intro", harness.ViewModel.Outline[0].Id);
    }

    [Fact]
    public async Task ClosingFindWhileEditing_GivesTheKeyboardBackToTheEditor()
    {
        using var harness = new MainViewModelHarness();
        var (_, editor) = await OpenEditingAsync(harness);
        harness.ViewModel.ShowFindCommand.Execute(null);
        var editorFocus = editor.FocusCount;
        var pageFocus = harness.Surface.FocusCount;

        harness.ViewModel.CloseFindCommand.Execute(null);

        Assert.Equal(editorFocus + 1, editor.FocusCount);
        Assert.Equal(pageFocus, harness.Surface.FocusCount);
    }

    [Fact]
    public async Task AMarkedFileWithBytesThatDoNotDecode_OpensForReadingOnly()
    {
        using var harness = new MainViewModelHarness();
        var path = harness.WriteFile("guide.md", GuideMarkdown);
        await harness.ViewModel.OpenPathAsync(path);
        harness.Reader.PendingRead = new TaskCompletionSource<DocumentSource>();
        harness.Reader.PendingRead.SetResult(new DocumentSource(path, GuideMarkdown, "UTF-8 with BOM", 10) { CanSaveBack = false });

        await CompleteAsync(harness, harness.ViewModel.ToggleEditCommand.ExecuteAsync(null));

        Assert.False(harness.ViewModel.IsEditing);
        Assert.Empty(harness.Editors.Created);
        Assert.Contains("opens for reading only", harness.ViewModel.ErrorMessage);
    }

    [Fact]
    public async Task OpeningWithEditAsTheDefault_StartsInTheEditorAfterTheDocumentIsShown()
    {
        using var harness = new MainViewModelHarness(new AppSettings { DefaultViewMode = DocumentViewMode.Edit });

        await harness.ViewModel.OpenPathAsync(harness.WriteFile("guide.md", GuideMarkdown));

        Assert.True(harness.ViewModel.IsEditing);
        Assert.Equal(GuideMarkdown, harness.Editors.Latest.Text);
        Assert.Single(harness.Surface.Shows);
        Assert.False(harness.ViewModel.IsDirty);
    }

    [Fact]
    public async Task OpeningWithRenderAsTheDefault_StartsReading()
    {
        using var harness = new MainViewModelHarness(new AppSettings { DefaultViewMode = DocumentViewMode.Render });

        await harness.ViewModel.OpenPathAsync(harness.WriteFile("guide.md", GuideMarkdown));

        Assert.False(harness.ViewModel.IsEditing);
        Assert.Empty(harness.Editors.Created);
    }

    [Fact]
    public async Task AReload_KeepsTheViewTheTabIsIn_WhateverTheDefaultIs()
    {
        using var harness = new MainViewModelHarness(new AppSettings { DefaultViewMode = DocumentViewMode.Edit });
        var path = harness.WriteFile("guide.md", GuideMarkdown);
        await harness.ViewModel.OpenPathAsync(path);
        await CompleteAsync(harness, harness.ViewModel.ToggleEditCommand.ExecuteAsync(null));
        Assert.False(harness.ViewModel.IsEditing);

        await File.WriteAllTextAsync(path, "# Changed\n");
        await WaitUntilAsync(() => harness.Surface.Shows.Count >= 2 && !harness.ViewModel.IsLoading);

        Assert.False(harness.ViewModel.IsEditing);
        Assert.Single(harness.Editors.Created);
    }

    [Fact]
    public async Task EachDocumentOpenedWithEditAsTheDefault_GetsAnEditor_AndTheOldOneIsDisposed()
    {
        using var harness = new MainViewModelHarness(new AppSettings { DefaultViewMode = DocumentViewMode.Edit });
        await harness.ViewModel.OpenPathAsync(harness.WriteFile("guide.md", GuideMarkdown));
        var first = harness.Editors.Latest;

        await harness.ViewModel.OpenPathAsync(harness.WriteFile("other.md", OtherMarkdown));

        Assert.True(first.IsDisposed);
        Assert.Equal(2, harness.Editors.Created.Count);
        Assert.Equal(OtherMarkdown, harness.Editors.Latest.Text);
        Assert.True(harness.ViewModel.IsEditing);
    }

    [Fact]
    public async Task AVeryLargeDocument_OpenedWithEditAsTheDefault_StillOpensForReading()
    {
        var policy = new MainWindowedLoadPolicy(20, 1000, TimeSpan.Zero);
        using var harness = new MainViewModelHarness(
            new AppSettings { DefaultViewMode = DocumentViewMode.Edit },
            new FakeUiDispatcher(),
            new MarkdownDocumentRenderer(),
            policy);

        await harness.ViewModel.OpenPathAsync(harness.WriteFile("big.md", "# A\n\n" + new string('x', 200) + "\n\n# B\n\n" + new string('y', 200)));

        Assert.True(harness.ViewModel.IsWindowed);
        Assert.False(harness.ViewModel.IsEditing);
        Assert.Empty(harness.Editors.Created);
        Assert.Null(harness.ViewModel.ErrorMessage);
    }

    [Fact]
    public async Task WhenTheEditorFails_ADocumentOpenedWithEditAsTheDefault_IsStillShownWithTheReason()
    {
        using var harness = new MainViewModelHarness(new AppSettings { DefaultViewMode = DocumentViewMode.Edit });
        harness.Editors.Failure = new InvalidOperationException("no editor today");

        await harness.ViewModel.OpenPathAsync(harness.WriteFile("guide.md", GuideMarkdown));

        Assert.True(harness.ViewModel.HasDocument);
        Assert.False(harness.ViewModel.IsEditing);
        Assert.Contains("no editor today", harness.ViewModel.ErrorMessage);
    }

    [Fact]
    public async Task TheLineNumberSetting_ReachesTheOpenEditorAtOnce()
    {
        using var harness = new MainViewModelHarness(new AppSettings { ShowLineNumbers = true });
        var (_, editor) = await OpenEditingAsync(harness);
        Assert.True(editor.ShowLineNumbers);

        harness.Settings.Update(current => current with { ShowLineNumbers = false });
        Assert.False(editor.ShowLineNumbers);

        harness.Settings.Update(current => current with { ShowLineNumbers = true });
        Assert.True(editor.ShowLineNumbers);
    }

    [Fact]
    public async Task FontZoomAndThemeChanges_ReachTheOpenEditor()
    {
        using var harness = new MainViewModelHarness();
        var (_, editor) = await OpenEditingAsync(harness);
        var before = editor.Appearances.Count;

        harness.Settings.Update(current => current with { CodeFontFamily = "Courier New" });
        harness.Settings.Update(current => current with { ZoomPercent = 200 });
        harness.Theme.IsDark = true;
        harness.Theme.RaiseChanged();

        Assert.Equal(before + 3, editor.Appearances.Count);
        Assert.Equal("Courier New", editor.Appearances[^1].FontFamily);
        Assert.True(editor.Appearances[^1].IsDark);
        Assert.Equal(16 * 0.875 * 2, editor.Appearances[^1].FontSize, 6);
    }

    [Fact]
    public async Task CtrlWheelInTheEditor_ZoomsTheApp()
    {
        using var harness = new MainViewModelHarness(new AppSettings { ZoomPercent = 100 });
        var (_, editor) = await OpenEditingAsync(harness);

        editor.RaiseZoomStep(1);

        Assert.True(harness.ViewModel.ZoomPercent > 100);
    }

    [Fact]
    public async Task FilesDroppedOnTheEditor_AreOpenedAsDocuments()
    {
        using var harness = new MainViewModelHarness();
        var (_, editor) = await OpenEditingAsync(harness);
        var other = harness.WriteFile("other.md", OtherMarkdown);
        IReadOnlyList<string>? requested = null;
        harness.ViewModel.OpenRequested += (_, paths) => requested = paths;

        editor.RaiseFilesDropped([other]);

        Assert.Equal([other], requested);
    }

    [Fact]
    public async Task ClickingAHeadingInTheOutline_ScrollsTheEditorToItsLineToo()
    {
        using var harness = new MainViewModelHarness();
        var (_, editor) = await OpenEditingAsync(harness);
        editor.ScrolledLines.Clear();

        harness.ViewModel.SelectedHeading = harness.ViewModel.Outline[1];

        Assert.Equal([4], editor.ScrolledLines);
        Assert.Contains("details", harness.Surface.ScrolledTo);
    }

    [Fact]
    public async Task TheReaderScrollingThePage_DoesNotScrollTheEditor()
    {
        using var harness = new MainViewModelHarness();
        var (_, editor) = await OpenEditingAsync(harness);
        editor.ScrolledLines.Clear();

        harness.Surface.RaiseActiveHeading("details");

        Assert.Empty(editor.ScrolledLines);
    }

    [Theory]
    [InlineData(0, "intro", "details", 0.0)]
    [InlineData(2, "intro", "details", 0.5)]
    [InlineData(4, "details", null, 0.0)]
    [InlineData(6, "details", null, 0.5)]
    public async Task ScrollingTheEditor_MovesThePreviewToTheSameStretchBetweenHeadings(int line, string from, string? to, double fraction)
    {
        using var harness = new MainViewModelHarness();
        var (_, editor) = await OpenEditingAsync(harness);
        harness.Surface.ScrollsBetween.Clear();

        editor.Scroll(line);
        await WaitUntilAsync(() => harness.Surface.ScrollsBetween.Count == 1);

        var scroll = harness.Surface.ScrollsBetween[0];
        Assert.Equal((from, to), (scroll.FromId, scroll.ToId));
        Assert.Equal(fraction, scroll.Fraction, 6);
    }

    [Fact]
    public async Task ScrollingTheEditorAboveTheFirstHeading_MovesThePreviewFromTheTopOfThePage()
    {
        using var harness = new MainViewModelHarness();
        var (_, editor) = await OpenEditingAsync(harness, "A paragraph first.\n\n# Title\n");
        harness.Surface.ScrollsBetween.Clear();

        editor.Scroll(1);
        await WaitUntilAsync(() => harness.Surface.ScrollsBetween.Count == 1);

        Assert.Equal((null, "title", 0.5), (harness.Surface.ScrollsBetween[0].FromId, harness.Surface.ScrollsBetween[0].ToId, harness.Surface.ScrollsBetween[0].Fraction));
    }

    [Fact]
    public async Task ManyScrollEventsInARow_MoveThePreviewOnce()
    {
        using var harness = new MainViewModelHarness();
        var (_, editor) = await OpenEditingAsync(harness);
        harness.Surface.ScrollsBetween.Clear();

        for (var line = 0; line < 7; line++)
        {
            editor.Scroll(line);
        }

        await WaitUntilAsync(() => harness.Surface.ScrollsBetween.Count >= 1);
        await Task.Delay(50);

        Assert.Single(harness.Surface.ScrollsBetween);
    }

    [Fact]
    public async Task WhenThePageRestartsWhileEditing_ItGetsTheEditorsTextAndNotTheFile()
    {
        using var harness = new MainViewModelHarness();
        var (path, editor) = await OpenEditingAsync(harness);
        editor.Type("# Not on disk yet\n");
        await WaitUntilAsync(() => harness.Surface.Refreshes.Count >= 1);
        var shows = harness.Surface.Shows.Count;
        var refreshes = harness.Surface.Refreshes.Count;

        harness.Surface.RaiseProcessFailed(new SurfaceProcessFailure("RenderProcessExited", true));
        await WaitUntilAsync(() => harness.Surface.Refreshes.Count > refreshes && harness.Surface.Refreshes[^1].Html.Contains("Not on disk yet"));

        Assert.Equal(shows, harness.Surface.Shows.Count);
        Assert.Contains("Not on disk yet", harness.Surface.Refreshes[^1].Html);
        Assert.Equal(GuideMarkdown, File.ReadAllText(path));
    }

    [Fact]
    public async Task WhenThePageIsGone_APreviewRefreshReportsItInsteadOfFailingSilently()
    {
        using var harness = new MainViewModelHarness();
        var (_, editor) = await OpenEditingAsync(harness);
        harness.Surface.ClosedKind = "BrowserProcessExited";

        editor.Type("# Anything\n");
        await WaitUntilAsync(() => harness.ViewModel.ErrorMessage is not null);

        Assert.Contains("BrowserProcessExited", harness.ViewModel.ErrorMessage);
    }

    [Fact]
    public async Task Dispose_ReleasesTheEditorAndStopsListeningToIt()
    {
        var harness = new MainViewModelHarness();
        var (_, editor) = await OpenEditingAsync(harness);
        editor.Type("pending\n");

        harness.Dispose();

        Assert.True(editor.IsDisposed);
        Assert.False(editor.HasSubscribers);
    }

    [Fact]
    public async Task TheHeadingsOfEachSection_CarryTheirSourceLines()
    {
        using var harness = new MainViewModelHarness();
        await harness.ViewModel.OpenPathAsync(harness.WriteFile("guide.md", GuideMarkdown));

        Assert.Equal([0, 4], harness.ViewModel.Outline.Select(item => item.Line));
    }

    /// <summary>Renders anything as one empty section, so a document of any size costs nothing to show.</summary>
    private sealed class SingleSectionRenderer : IMarkdownDocumentRenderer
    {
        public IEnumerable<MarkdownSection> Render(string markdown, CancellationToken cancellationToken)
        {
            yield return new MarkdownSection("<p>x</p>", 1, []);
        }

        public MarkdownWindowedDocument OpenWindowed(string markdown, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
