using System.Diagnostics;
using cMdViewer.Services;

namespace cMdViewer.Tests;

public sealed class MainViewModelImageSaveTests
{
    private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(10);

    private static readonly ImageSaveRequest Request = new("mermaid-diagram", "<svg/>", null, null, null);

    /// <summary>Lets the dialog's yield go, as the message loop would, until the condition holds.</summary>
    private static async Task DrainUntilAsync(MainViewModelHarness harness, Func<bool> condition)
    {
        var deadline = Stopwatch.GetTimestamp() + (long)(WaitTimeout.TotalSeconds * Stopwatch.Frequency);
        while (!condition())
        {
            Assert.True(Stopwatch.GetTimestamp() < deadline, "Timed out waiting for the save.");
            harness.Ui.Drain();
            await Task.Delay(10);
        }
    }

    [Fact]
    public async Task APicturePickedInThePage_IsSavedWhereTheDialogSays()
    {
        using var harness = new MainViewModelHarness();
        harness.Dialogs.NextSavePick = @"C:\Pictures\chart.svg";

        harness.Surface.RaiseImageSave(Request);
        await DrainUntilAsync(harness, () => harness.Images.Saved.Count == 1);

        Assert.Equal(("Save as", "mermaid-diagram.fake", "Fake (*.fake)|*.fake"), Assert.Single(harness.Dialogs.SavePicks));
        Assert.Equal((Request, @"C:\Pictures\chart.svg"), Assert.Single(harness.Images.Saved));
        Assert.Null(harness.ViewModel.ErrorMessage);
    }

    [Fact]
    public async Task ACancelledDialog_SavesNothing_AndSaysNothing()
    {
        using var harness = new MainViewModelHarness();
        harness.Dialogs.NextSavePick = null;

        harness.Surface.RaiseImageSave(Request);
        await DrainUntilAsync(harness, () => harness.Dialogs.SavePicks.Count == 1);
        await Task.Delay(50);

        Assert.Empty(harness.Images.Saved);
        Assert.Null(harness.ViewModel.ErrorMessage);
    }

    [Theory]
    [InlineData(typeof(IOException))]
    [InlineData(typeof(UnauthorizedAccessException))]
    public async Task ASaveThatFails_ShowsTheReason(Type failure)
    {
        using var harness = new MainViewModelHarness();
        harness.Dialogs.NextSavePick = @"C:\Pictures\chart.svg";
        harness.Images.Failure = (Exception)Activator.CreateInstance(failure, "The disk is full.")!;

        harness.Surface.RaiseImageSave(Request);
        await DrainUntilAsync(harness, () => harness.ViewModel.ErrorMessage is not null);

        Assert.Equal("Could not save the image: The disk is full.", harness.ViewModel.ErrorMessage);
    }

    [Fact]
    public async Task ADisposedTab_NoLongerListensToThePage()
    {
        var harness = new MainViewModelHarness();
        harness.Dialogs.NextSavePick = @"C:\Pictures\chart.svg";
        harness.ViewModel.Dispose();

        harness.Surface.RaiseImageSave(Request);
        harness.Ui.Drain();
        await Task.Delay(50);

        Assert.Empty(harness.Dialogs.SavePicks);
        Assert.False(harness.Surface.HasSubscribers);
        harness.Dispose();
    }
}
