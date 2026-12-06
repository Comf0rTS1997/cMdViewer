using System.Windows;
using cMdViewer.Core.Settings;
using cMdViewer.Views;

namespace cMdViewer.Tests;

public sealed class MainWindowFitTests
{
    private static readonly Size Minimum = new(AppSettings.MinWindowWidth, AppSettings.MinWindowHeight);

    [Theory]
    [InlineData(1100, 760, 1920, 1040, 1100, 760)]
    [InlineData(1100, 760, 1366, 728, 1100, 728)]
    [InlineData(2560, 1400, 1280, 680, 1280, 680)]
    [InlineData(600, 400, 1920, 1040, 720, 480)]
    public void Into_KeepsTheWindowInsideTheWorkArea(double savedWidth, double savedHeight, double workWidth, double workHeight, double width, double height)
    {
        var fit = MainWindowFit.Into(new Size(savedWidth, savedHeight), Minimum, new Size(workWidth, workHeight));

        Assert.Equal(new Size(width, height), fit.Size);
        Assert.Equal(Minimum, fit.MinSize);
    }

    [Fact]
    public void Into_AWorkAreaSmallerThanTheMinimum_LowersTheMinimumToo()
    {
        var workArea = new Size(640, 400);

        var fit = MainWindowFit.Into(new Size(1100, 760), Minimum, workArea);

        Assert.Equal(workArea, fit.Size);
        Assert.Equal(workArea, fit.MinSize);
    }

    [Fact]
    public void Into_AnUnknownWorkArea_LeavesBothSizesAsTheyWere()
    {
        var saved = new Size(2560, 1400);

        var fit = MainWindowFit.Into(saved, Minimum, Size.Empty);

        Assert.Equal(saved, fit.Size);
        Assert.Equal(Minimum, fit.MinSize);
    }

    [Fact]
    public void Into_AnUnusableSavedLength_StaysUnusableSoTheWindowKeepsItsDefault()
    {
        var fit = MainWindowFit.Into(new Size(double.NaN, 700), Minimum, new Size(1920, 1040));

        Assert.True(double.IsNaN(fit.Size.Width));
        Assert.Equal(700, fit.Size.Height);
    }
}
