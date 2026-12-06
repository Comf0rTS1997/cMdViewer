using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using cMdViewer.Services;

namespace cMdViewer.Tests;

/// <summary>Hovers and clicks in the real page, through the real surface, and checks the toolbar floating over diagrams and images.</summary>
[Collection(WpfCollection.Name)]
[Trait("Category", "WebView")]
public sealed class MarkdownSurfaceImageToolsTests : IDisposable
{
    private const string PngSignatureBase64 = "iVBORw0KGgo";
    private const double Tolerance = 2;

    private const string BigImage = "%3Csvg%20xmlns%3D%22http%3A%2F%2Fwww.w3.org%2F2000%2Fsvg%22%20width%3D%22240%22%20height%3D%22140%22%3E%3Crect%20width%3D%22240%22%20height%3D%22140%22%20fill%3D%22%23336699%22%2F%3E%3C%2Fsvg%3E";
    private const string TinyImage = "%3Csvg%20xmlns%3D%22http%3A%2F%2Fwww.w3.org%2F2000%2Fsvg%22%20width%3D%2220%22%20height%3D%2220%22%3E%3Crect%20width%3D%2220%22%20height%3D%2220%22%2F%3E%3C%2Fsvg%3E";

    private const string ToolbarVisible = "(() => { const bar = document.getElementById('image-tools'); return bar !== null && !bar.hidden && bar.style.visibility !== 'hidden'; })()";
    private const string ToolbarHidden = "(() => { const bar = document.getElementById('image-tools'); return bar === null || bar.hidden; })()";

    private static readonly SurfaceAppearance LightAppearance = new(false, "Segoe UI", "Consolas", 16, Colors.RoyalBlue, Colors.White);
    private static readonly SurfaceAppearance DarkAppearance = new(true, "Segoe UI", "Consolas", 16, Colors.LightSkyBlue, Color.FromRgb(0x20, 0x20, 0x20));

    private readonly WpfAppFixture wpf;
    private readonly string folder = Directory.CreateTempSubdirectory("cMdViewerImageTools").FullName;

    public MarkdownSurfaceImageToolsTests(WpfAppFixture wpf)
    {
        this.wpf = wpf;
    }

    public void Dispose() => Directory.Delete(folder, true);

    private static string HoverScript(string selector) =>
        $"document.querySelector('{selector}').dispatchEvent(new PointerEvent('pointerover', {{ bubbles: true }}))";

    private static string ClickScript(string action) =>
        $"document.querySelector('#image-tools [data-action=\"{action}\"]').click()";

    private static async Task<double> WidthAsync(MarkdownSurfaceTestHost host, string selector) =>
        (await host.EvaluateAsync($"document.querySelector('{selector}').getBoundingClientRect().width")).GetDouble();

    private static async Task<string> LabelAsync(MarkdownSurfaceTestHost host) =>
        (await host.EvaluateAsync("document.querySelector('#image-tools .zoom-level').textContent")).GetString()!;

    private string WriteDocument(string markdown)
    {
        var path = Path.Combine(folder, "tools.md");
        File.WriteAllText(path, markdown);
        return path;
    }

    private static string DiagramMarkdown => "# Tools\n\n```mermaid\ngraph TD\n    A[Start] --> B{Choice}\n    B -->|Yes| C[Done]\n    B -->|No| D[Again]\n```\n\nAfter.\n";

    // Long enough above and below the picture that the page can scroll either way when the picture changes size.
    private static string TallDiagramMarkdown =>
        "# Tools\n\n" + Filler(40) + DiagramMarkdown["# Tools\n\n".Length..] + Filler(80);

    private static string Filler(int paragraphs) =>
        string.Concat(Enumerable.Repeat("A paragraph of filler text that only makes the page taller.\n\n", paragraphs));

    private static async Task<(double Left, double Top)> ToolbarSpotAsync(MarkdownSurfaceTestHost host)
    {
        var box = await host.EvaluateAsync("(() => { const box = document.getElementById('image-tools').getBoundingClientRect(); return [box.left, box.top]; })()");
        return (box[0].GetDouble(), box[1].GetDouble());
    }

    private static async Task ShowDiagramAsync(MarkdownSurfaceTestHost host, string path)
    {
        await host.ShowAsync(path);
        await host.WaitUntilAsync("document.querySelector('.diagram[data-rendered=\"true\"] svg') !== null", "the diagram to be drawn");
        await host.EvaluateAsync("document.querySelector('.diagram').scrollIntoView({ block: 'center' })");
    }

    [Fact]
    public Task HoveringADiagram_FloatsTheToolbarAtItsBottomRight_AndLeavingTakesItAway() => wpf.RunAsync(async () =>
    {
        await using var host = await MarkdownSurfaceTestHost.CreateAsync(folder, LightAppearance);
        await ShowDiagramAsync(host, WriteDocument(DiagramMarkdown));
        Assert.True((await host.EvaluateAsync(ToolbarHidden)).GetBoolean());

        await host.EvaluateAsync(HoverScript(".diagram"));

        Assert.True((await host.EvaluateAsync(ToolbarVisible)).GetBoolean());
        var facts = await host.EvaluateAsync(
            "(() => { const d = document.querySelector('.diagram').getBoundingClientRect(); const t = document.getElementById('image-tools').getBoundingClientRect();"
            + " return { right: d.right - t.right, bottom: d.bottom - t.bottom, inside: t.left >= d.left && t.top >= d.top }; })()");
        Assert.InRange(facts.GetProperty("right").GetDouble(), 0, 12);
        Assert.InRange(facts.GetProperty("bottom").GetDouble(), 0, 12);
        Assert.True(facts.GetProperty("inside").GetBoolean());

        await host.EvaluateAsync("document.querySelector('.diagram').dispatchEvent(new PointerEvent('pointerout', { bubbles: true, relatedTarget: document.body }))");
        await host.WaitUntilAsync(ToolbarHidden, "the toolbar to go away");
    });

    [Fact]
    public Task ClickingZoomRepeatedly_KeepsTheToolbarUnderThePointer_WhateverTheSizeOfTheDiagram() => wpf.RunAsync(async () =>
    {
        await using var host = await MarkdownSurfaceTestHost.CreateAsync(folder, LightAppearance);
        await ShowDiagramAsync(host, WriteDocument(TallDiagramMarkdown));
        await host.EvaluateAsync(HoverScript(".diagram"));
        var start = await ToolbarSpotAsync(host);

        foreach (var action in new[] { "zoomIn", "zoomIn", "zoomIn", "zoomIn", "zoomOut", "zoomOut", "zoomOut", "zoomOut", "zoomOut", "zoomIn", "reset" })
        {
            await host.EvaluateAsync(ClickScript(action));
            var spot = await ToolbarSpotAsync(host);

            Assert.True(Math.Abs(spot.Top - start.Top) <= Tolerance, $"After {action} the toolbar moved from {start.Top:0.#} to {spot.Top:0.#}.");
            Assert.True(Math.Abs(spot.Left - start.Left) <= Tolerance, $"After {action} the toolbar moved from {start.Left:0.#} to {spot.Left:0.#} across.");
        }
    });

    [Fact]
    public Task ClickingZoomOnASmallImage_KeepsTheToolbarWhereItWas_EvenThoughTheImageGrowsSideways() => wpf.RunAsync(async () =>
    {
        await using var host = await MarkdownSurfaceTestHost.CreateAsync(folder, LightAppearance);
        var path = WriteDocument($"# Pictures\n\n{Filler(40)}![A chart](data:image/svg+xml,{BigImage})\n\n{Filler(80)}");
        await host.ShowAsync(path);
        await host.WaitUntilAsync("(() => { const i = document.querySelector('#doc img'); return i && i.complete && i.naturalWidth > 0; })()", "the image to load");
        await host.EvaluateAsync("document.querySelector('#doc img').scrollIntoView({ block: 'center' })");
        await host.EvaluateAsync(HoverScript("#doc img"));
        var start = await ToolbarSpotAsync(host);

        for (var step = 0; step < 3; step++)
        {
            await host.EvaluateAsync(ClickScript("zoomIn"));
            var spot = await ToolbarSpotAsync(host);

            Assert.True(Math.Abs(spot.Top - start.Top) <= Tolerance, $"Zoom step {step}: the toolbar moved from {start.Top:0.#} to {spot.Top:0.#}.");
            Assert.True(Math.Abs(spot.Left - start.Left) <= Tolerance, $"Zoom step {step}: the toolbar moved from {start.Left:0.#} to {spot.Left:0.#} across.");
        }

        // Coming back to the picture puts the toolbar back in its corner.
        await host.EvaluateAsync("document.querySelector('#doc img').dispatchEvent(new PointerEvent('pointerout', { bubbles: true, relatedTarget: document.body }))");
        await host.WaitUntilAsync(ToolbarHidden, "the toolbar to go away");
        await host.EvaluateAsync(HoverScript("#doc img"));
        var corner = await host.EvaluateAsync(
            "(() => { const i = document.querySelector('#doc img').getBoundingClientRect(); const t = document.getElementById('image-tools').getBoundingClientRect();"
            + " const p = document.querySelector('#doc img').parentElement.getBoundingClientRect();"
            + " return Math.min(i.right, p.right, innerWidth) - t.right; })()");
        Assert.InRange(corner.GetDouble(), 0, 12);
    });

    [Fact]
    public Task TheToolbar_StaysWhileThePointerIsOnIt() => wpf.RunAsync(async () =>
    {
        await using var host = await MarkdownSurfaceTestHost.CreateAsync(folder, LightAppearance);
        await ShowDiagramAsync(host, WriteDocument(DiagramMarkdown));
        await host.EvaluateAsync(HoverScript(".diagram"));

        await host.EvaluateAsync("document.querySelector('.diagram').dispatchEvent(new PointerEvent('pointerout', { bubbles: true, relatedTarget: document.getElementById('image-tools') }))");
        await Task.Delay(TimeSpan.FromMilliseconds(500));

        Assert.True((await host.EvaluateAsync(ToolbarVisible)).GetBoolean());
    });

    [Fact]
    public Task ZoomingADiagram_ScalesItInStepsFromTheSizeItFits_AndResetPutsItBack() => wpf.RunAsync(async () =>
    {
        await using var host = await MarkdownSurfaceTestHost.CreateAsync(folder, LightAppearance);
        await ShowDiagramAsync(host, WriteDocument(DiagramMarkdown));
        var fitted = await WidthAsync(host, ".diagram svg");
        await host.EvaluateAsync(HoverScript(".diagram"));
        Assert.Equal("100%", await LabelAsync(host));

        await host.EvaluateAsync(ClickScript("zoomIn"));
        Assert.Equal(fitted * 1.25, await WidthAsync(host, ".diagram svg"), Tolerance);
        Assert.Equal("125%", await LabelAsync(host));

        await host.EvaluateAsync(ClickScript("zoomIn"));
        Assert.Equal(fitted * 1.25 * 1.25, await WidthAsync(host, ".diagram svg"), Tolerance);

        await host.EvaluateAsync(ClickScript("zoomOut"));
        await host.EvaluateAsync(ClickScript("zoomOut"));
        await host.EvaluateAsync(ClickScript("zoomOut"));
        Assert.Equal(fitted * 0.8, await WidthAsync(host, ".diagram svg"), Tolerance);

        await host.EvaluateAsync(ClickScript("reset"));
        Assert.Equal(fitted, await WidthAsync(host, ".diagram svg"), Tolerance);
        Assert.Equal("100%", await LabelAsync(host));
        Assert.False((await host.EvaluateAsync("document.querySelector('.diagram').hasAttribute('data-zoomed')")).GetBoolean());
    });

    [Fact]
    public Task TheZoomButtons_StopAtTheLimits_AndResetIsOnlyOfferedWhenZoomed() => wpf.RunAsync(async () =>
    {
        await using var host = await MarkdownSurfaceTestHost.CreateAsync(folder, LightAppearance);
        await ShowDiagramAsync(host, WriteDocument(DiagramMarkdown));
        await host.EvaluateAsync(HoverScript(".diagram"));
        Assert.True((await host.EvaluateAsync("document.querySelector('#image-tools [data-action=\"reset\"]').disabled")).GetBoolean());

        for (var step = 0; step < 12; step++)
        {
            await host.EvaluateAsync(ClickScript("zoomOut"));
        }

        Assert.Equal("25%", await LabelAsync(host));
        Assert.True((await host.EvaluateAsync("document.querySelector('#image-tools [data-action=\"zoomOut\"]').disabled")).GetBoolean());
        Assert.False((await host.EvaluateAsync("document.querySelector('#image-tools [data-action=\"reset\"]').disabled")).GetBoolean());

        for (var step = 0; step < 20; step++)
        {
            await host.EvaluateAsync(ClickScript("zoomIn"));
        }

        Assert.Equal("800%", await LabelAsync(host));
        Assert.True((await host.EvaluateAsync("document.querySelector('#image-tools [data-action=\"zoomIn\"]').disabled")).GetBoolean());
    });

    [Fact]
    public Task AZoomedDiagram_ScrollsInsideItsBlock_AndNeverWidensThePage() => wpf.RunAsync(async () =>
    {
        await using var host = await MarkdownSurfaceTestHost.CreateAsync(folder, LightAppearance);
        await ShowDiagramAsync(host, WriteDocument(DiagramMarkdown));
        await host.EvaluateAsync(HoverScript(".diagram"));

        for (var step = 0; step < 8; step++)
        {
            await host.EvaluateAsync(ClickScript("zoomIn"));
        }

        var facts = await host.EvaluateAsync(
            "(() => { const d = document.querySelector('.diagram'); return { scrolls: d.scrollWidth > d.clientWidth, page: document.documentElement.scrollWidth <= innerWidth + 1 }; })()");
        Assert.True(facts.GetProperty("scrolls").GetBoolean());
        Assert.True(facts.GetProperty("page").GetBoolean());
    });

    [Fact]
    public Task AZoomedDiagram_KeepsItsZoomWhenTheThemeDrawsItAgain() => wpf.RunAsync(async () =>
    {
        await using var host = await MarkdownSurfaceTestHost.CreateAsync(folder, LightAppearance);
        await ShowDiagramAsync(host, WriteDocument(DiagramMarkdown));
        var fitted = await WidthAsync(host, ".diagram svg");
        await host.EvaluateAsync(HoverScript(".diagram"));
        await host.EvaluateAsync(ClickScript("zoomIn"));
        var oldId = (await host.EvaluateAsync(MarkdownSurfaceTestScripts.MermaidSvgId)).GetString();

        host.Surface.ApplyAppearance(DarkAppearance);
        await host.WaitUntilAsync(
            $"(document.querySelector('.diagram[data-kind=\"mermaid\"] svg')?.id ?? '') !== '{oldId}'",
            "the diagram to be drawn again");

        Assert.Equal(fitted * 1.25, await WidthAsync(host, ".diagram svg"), Tolerance);
    });

    [Fact]
    public Task SavingADiagram_SendsItAsStandaloneSvg_AndAsAPng() => wpf.RunAsync(async () =>
    {
        await using var host = await MarkdownSurfaceTestHost.CreateAsync(folder, LightAppearance);
        var requests = new List<ImageSaveRequest>();
        host.Surface.ImageSaveRequested += (_, request) => requests.Add(request);
        await ShowDiagramAsync(host, WriteDocument(DiagramMarkdown));
        await host.EvaluateAsync(HoverScript(".diagram"));
        await host.EvaluateAsync(ClickScript("zoomIn"));

        await host.EvaluateAsync(ClickScript("save"));
        await host.WaitUntilAsync(() => requests.Count == 1, "the save request");

        var request = requests[0];
        Assert.Equal("mermaid-diagram", request.Name);
        Assert.StartsWith("<svg", request.Svg);
        Assert.Contains("xmlns=\"http://www.w3.org/2000/svg\"", request.Svg);
        Assert.Matches("width=\"[0-9.]+\"", request.Svg);
        Assert.Matches("height=\"[0-9.]+\"", request.Svg);

        // What was saved is the drawing and not how far it was zoomed on the page.
        Assert.DoesNotContain("max-width: none", request.Svg);
        Assert.StartsWith(PngSignatureBase64, request.PngBase64);
        Assert.Null(request.Url);
        Assert.Null(request.LocalPath);
    });

    [Fact]
    public Task AnImage_GetsTheToolbarToo_AndSavingItSendsWhereItCameFrom() => wpf.RunAsync(async () =>
    {
        await using var host = await MarkdownSurfaceTestHost.CreateAsync(folder, LightAppearance);
        var requests = new List<ImageSaveRequest>();
        host.Surface.ImageSaveRequested += (_, request) => requests.Add(request);
        var path = WriteDocument($"# Pictures\n\n![A chart](data:image/svg+xml,{BigImage})\n");
        await host.ShowAsync(path);
        await host.WaitUntilAsync("(() => { const i = document.querySelector('#doc img'); return i && i.complete && i.naturalWidth > 0; })()", "the image to load");
        await host.EvaluateAsync("document.querySelector('#doc img').scrollIntoView({ block: 'center' })");
        var fitted = await WidthAsync(host, "#doc img");

        await host.EvaluateAsync(HoverScript("#doc img"));
        await host.EvaluateAsync(ClickScript("zoomIn"));
        await host.EvaluateAsync(ClickScript("save"));
        await host.WaitUntilAsync(() => requests.Count == 1, "the save request");

        Assert.Equal(fitted * 1.25, await WidthAsync(host, "#doc img"), Tolerance);
        Assert.StartsWith("data:image/svg+xml,", requests[0].Url);
        Assert.Null(requests[0].Svg);
        Assert.Null(requests[0].LocalPath);
    });

    [Fact]
    public Task ALocalImage_IsSavedFromTheFileTheHostMappedItTo() => wpf.RunAsync(async () =>
    {
        await using var host = await MarkdownSurfaceTestHost.CreateAsync(folder, LightAppearance);
        var requests = new List<ImageSaveRequest>();
        host.Surface.ImageSaveRequested += (_, request) => requests.Add(request);
        Directory.CreateDirectory(Path.Combine(folder, "pictures"));
        var picture = Path.Combine(folder, "pictures", "my picture.png");
        WritePng(picture, 240, 140);
        var path = WriteDocument("# Pictures\n\n![Local](pictures/my%20picture.png)\n");
        await host.ShowAsync(path);
        await host.WaitUntilAsync("(() => { const i = document.querySelector('#doc img'); return i && i.complete && i.naturalWidth > 0; })()", "the image to load");
        await host.EvaluateAsync("document.querySelector('#doc img').scrollIntoView({ block: 'center' })");

        await host.EvaluateAsync(HoverScript("#doc img"));
        await host.EvaluateAsync(ClickScript("save"));
        await host.WaitUntilAsync(() => requests.Count == 1, "the save request");

        Assert.Equal("my picture.png", requests[0].Name);
        Assert.Equal(picture, requests[0].LocalPath, ignoreCase: true);
    });

    [Fact]
    public Task SmallImages_GetNoToolbar() => wpf.RunAsync(async () =>
    {
        await using var host = await MarkdownSurfaceTestHost.CreateAsync(folder, LightAppearance);
        var path = WriteDocument($"# Badges\n\n![Badge](data:image/svg+xml,{TinyImage})\n");
        await host.ShowAsync(path);
        await host.WaitUntilAsync("(() => { const i = document.querySelector('#doc img'); return i && i.complete && i.naturalWidth > 0; })()", "the image to load");

        await host.EvaluateAsync(HoverScript("#doc img"));
        await Task.Delay(TimeSpan.FromMilliseconds(100));

        Assert.True((await host.EvaluateAsync(ToolbarHidden)).GetBoolean());
    });

    [Fact]
    public Task ADiagramThatFailedToDraw_GetsNoToolbar() => wpf.RunAsync(async () =>
    {
        await using var host = await MarkdownSurfaceTestHost.CreateAsync(folder, LightAppearance);
        var path = WriteDocument("# Broken\n\n```mermaid\nthis is not a diagram at all %%%\n```\n");
        await host.ShowAsync(path);
        await host.WaitUntilAsync("document.querySelector('.diagram-error') !== null", "the diagram to fail");

        await host.EvaluateAsync(HoverScript(".diagram"));
        await Task.Delay(TimeSpan.FromMilliseconds(100));

        Assert.True((await host.EvaluateAsync(ToolbarHidden)).GetBoolean());
    });

    [Fact]
    public Task TheToolbar_IsNotPrinted_AndAZoomedPictureIsPrintedAtThePageWidth() => wpf.RunAsync(async () =>
    {
        await using var host = await MarkdownSurfaceTestHost.CreateAsync(folder, LightAppearance);
        await ShowDiagramAsync(host, WriteDocument(DiagramMarkdown));
        await host.EvaluateAsync(HoverScript(".diagram"));
        await host.EvaluateAsync(ClickScript("zoomIn"));

        var rules = await host.EvaluateAsync(
            "[...document.styleSheets].flatMap(sheet => [...sheet.cssRules]).filter(rule => rule.type === CSSRule.MEDIA_RULE && rule.conditionText === 'print')"
            + ".flatMap(rule => [...rule.cssRules]).map(rule => rule.cssText).join('\\n')");

        var text = rules.GetString()!;
        Assert.Contains("#image-tools", text);
        Assert.Contains("[data-zoomed]", text);
        Assert.Equal(JsonValueKind.String, rules.ValueKind);
    });

    private static void WritePng(string path, int width, int height)
    {
        var pixels = new byte[width * height * 4];
        Array.Fill(pixels, (byte)0x80);
        var source = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(source));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }
}
