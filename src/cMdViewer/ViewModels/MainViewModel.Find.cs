using cMdViewer.Services;
using CommunityToolkit.Mvvm.Input;

namespace cMdViewer.ViewModels;

public sealed partial class MainViewModel
{
    private const string NoResultsText = "No results";
    private const string FindFailedPrefix = "Find failed: ";
    private const int NextMatch = 1;
    private const int PreviousMatch = -1;

    /// <summary>Asks the view to put the keyboard focus in the find box.</summary>
    public event EventHandler? FindFocusRequested;

    [RelayCommand]
    private void ToggleFind() => IsFindOpen = !IsFindOpen;

    /// <summary>Ctrl+F opens the find box, or returns the cursor to it when it is already open.</summary>
    [RelayCommand]
    private void ShowFind()
    {
        if (IsFindOpen)
        {
            FindFocusRequested?.Invoke(this, EventArgs.Empty);
            return;
        }

        IsFindOpen = true;
    }

    [RelayCommand(CanExecute = nameof(IsFindOpen))]
    private void CloseFind() => IsFindOpen = false;

    [RelayCommand]
    private void FindNext()
    {
        if (FindText.Length == 0)
        {
            return;
        }

        if (windowed is { } session)
        {
            StepWindowedFind(session, NextMatch);
            return;
        }

        surface.FindNext();
    }

    [RelayCommand]
    private void FindPrevious()
    {
        if (FindText.Length == 0)
        {
            return;
        }

        if (windowed is { } session)
        {
            StepWindowedFind(session, PreviousMatch);
            return;
        }

        surface.FindPrevious();
    }

    // The editor marks the term in its own text while the find box is open, apart from what the page finds in the rendered text.
    private void SyncEditorSearch() => editor?.SetSearchTerm(IsFindOpen ? FindText : string.Empty);

    partial void OnIsFindOpenChanged(bool value)
    {
        SyncEditorSearch();
        if (value)
        {
            FindFocusRequested?.Invoke(this, EventArgs.Empty);
            if (FindText.Length > 0)
            {
                StartFind(FindText, TimeSpan.Zero);
            }

            return;
        }

        StopFind();
        FindStatus = string.Empty;

        // The reader closing find goes back to whichever pane they were working in.
        if (editor is { } current)
        {
            current.Focus();
            return;
        }

        surface.Focus();
    }

    partial void OnFindTextChanged(string value)
    {
        SyncEditorSearch();
        if (!IsFindOpen)
        {
            return;
        }

        StartFind(value, windowedPolicy.FindDebounce);
    }

    /// <summary>A windowed document is searched through its index; the debounce only applies there, because the page's own find is cheap enough to run per key.</summary>
    private void StartFind(string term, TimeSpan windowedDebounce)
    {
        if (windowed is { } session)
        {
            RunWindowedFind(session, term, windowedDebounce);
            return;
        }

        _ = RunFindAsync(term);
    }

    private void StopFind()
    {
        if (windowed is { } session)
        {
            StopWindowedFind(session);
            return;
        }

        surface.StopFind();
    }

    private async Task RunFindAsync(string term)
    {
        if (term.Length == 0)
        {
            surface.StopFind();
            FindStatus = string.Empty;
            return;
        }

        try
        {
            await surface.FindAsync(term);
        }
        catch (Exception exception)
        {
            // The caller drops this task, so failures are surfaced here instead of being lost.
            ErrorMessage = FindFailedPrefix + exception.Message;
        }
    }

    private void OnFindStateChanged(object? sender, FindState state)
    {
        // A windowed document is not searched by the page's own find, so a late event of an earlier document must not overwrite its status.
        if (windowed is not null)
        {
            return;
        }

        FindStatus = FormatFindStatus(state);
    }

    private string FormatFindStatus(FindState state)
    {
        if (!IsFindOpen || FindText.Length == 0)
        {
            return string.Empty;
        }

        if (state.Count == 0)
        {
            return NoResultsText;
        }

        return state.ActiveIndex > 0 ? $"{state.ActiveIndex} of {state.Count}" : $"{state.Count} results";
    }
}
