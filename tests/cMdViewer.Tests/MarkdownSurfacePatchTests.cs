using System.Text;
using cMdViewer.Services;

namespace cMdViewer.Tests;

/// <summary>Refreshes a shown document through the real surface and page, and checks which parts of the page survive.</summary>
[Collection(WpfCollection.Name)]
[Trait("Category", "WebView")]
public sealed class MarkdownSurfacePatchTests : IDisposable
{
    private const int Topics = 6;
    private const int ParagraphsPerTopic = 300;
    private const int ParkOffset = 120;
    private const double PositionTolerance = 2;
    private const string SectionsScript = "[...document.querySelectorAll('#doc > section')]";
    private const string MarkSectionsScript = "document.querySelectorAll('#doc > section').forEach((section, index) => { section.testMark = index; })";
    private const string MarksScript = SectionsScript + ".map(section => section.testMark ?? null)";
    private const string PageTitle = "Patch document";

    private static readonly SurfaceAppearance LightAppearance = new(false, "Segoe UI", "Consolas", 16, System.Windows.Media.Colors.SteelBlue, System.Windows.Media.Colors.White);

    private readonly WpfAppFixture wpf;
    private readonly string folder = Directory.CreateTempSubdirectory("cMdViewerPatch").FullName;

    public MarkdownSurfacePatchTests(WpfAppFixture wpf)
    {
        this.wpf = wpf;
    }

    public void Dispose() => Directory.Delete(folder, true);

    [Fact]
    public Task RefreshingAnEditedTopic_ReplacesOnlyTheSectionThatChanged() => wpf.RunAsync(async () =>
    {
        var path = WriteDocument("patch.md", Document(editedTopic: -1, insertedAfter: -1));
        await using var host = await MarkdownSurfaceTestHost.CreateAsync(folder, LightAppearance);
        await host.ShowAsync(path);
        await host.EvaluateAsync(MarkSectionsScript);
        var before = await Marks(host);
        Assert.True(before.Count >= Topics, $"sections: {before.Count}");

        File.WriteAllText(path, Document(editedTopic: 3, insertedAfter: -1));
        await host.RefreshAsync(path);

        var after = await Marks(host);
        Assert.Equal(before.Count, after.Count);
        var replaced = after.Select((mark, index) => (mark, index)).Where(entry => entry.mark is null).Select(entry => entry.index).ToList();
        Assert.Single(replaced);
        var text = (await host.EvaluateAsync(SectionsScript + "[" + replaced[0] + "].textContent")).GetString();
        Assert.Contains("an edit in topic 3", text);
        Assert.Contains("an edit in topic 3", (await host.EvaluateAsync("document.body.textContent")).GetString());
    });

    [Fact]
    public Task RefreshingTheSameText_ReplacesNothing() => wpf.RunAsync(async () =>
    {
        var path = WriteDocument("same.md", Document(editedTopic: -1, insertedAfter: -1));
        await using var host = await MarkdownSurfaceTestHost.CreateAsync(folder, LightAppearance);
        await host.ShowAsync(path);
        await host.EvaluateAsync(MarkSectionsScript);
        var before = await Marks(host);

        await host.RefreshAsync(path);

        Assert.Equal(before, await Marks(host));
    });

    [Fact]
    public Task RefreshingAfterATopicWasInserted_KeepsTheSectionsBeforeAndAfterIt() => wpf.RunAsync(async () =>
    {
        var path = WriteDocument("insert.md", Document(editedTopic: -1, insertedAfter: -1));
        await using var host = await MarkdownSurfaceTestHost.CreateAsync(folder, LightAppearance);
        await host.ShowAsync(path);
        await host.EvaluateAsync(MarkSectionsScript);
        var before = await Marks(host);

        File.WriteAllText(path, Document(editedTopic: -1, insertedAfter: 2));
        await host.RefreshAsync(path);

        var after = await Marks(host);
        Assert.Equal(before.Count + 1, after.Count);
        Assert.Equal(before.Count, after.Count(mark => mark is not null));
        Assert.Null(after.Single(mark => mark is null));
    });

    [Fact]
    public Task RefreshingASmallDocument_KeepsTheBlocksThatDidNotChange() => wpf.RunAsync(async () =>
    {
        var path = WriteDocument("small.md", SmallDocument("one", "two", "three"));
        await using var host = await MarkdownSurfaceTestHost.CreateAsync(folder, LightAppearance);
        await host.ShowAsync(path);

        // The first refresh gives the blocks their fingerprints; from the next one on, only a block that differs is replaced.
        File.WriteAllText(path, SmallDocument("one", "two", "three!"));
        await host.RefreshAsync(path);
        await host.EvaluateAsync("document.querySelectorAll('#doc > section > *').forEach((block, index) => { block.testMark = index; })");
        var before = await BlockMarks(host);
        Assert.Equal(5, before.Count);

        File.WriteAllText(path, SmallDocument("one", "two, edited", "three!"));
        await host.RefreshAsync(path);

        Assert.Equal([0L, 1L, 2L, null, 4L], await BlockMarks(host));
        Assert.Contains("two, edited", (await host.EvaluateAsync("document.body.textContent")).GetString());
    });

    [Fact]
    public Task RefreshingASmallDocument_WithADiagram_DoesNotDrawTheUntouchedDiagramAgain() => wpf.RunAsync(async () =>
    {
        var path = WriteDocument("diagram.md", DiagramDocument("first"));
        await using var host = await MarkdownSurfaceTestHost.CreateAsync(folder, LightAppearance);
        await host.ShowAsync(path);
        File.WriteAllText(path, DiagramDocument("second"));
        await host.RefreshAsync(path);
        await host.WaitUntilAsync("document.querySelector('.diagram[data-kind=\"mermaid\"] svg') !== null", "the diagram to be drawn");
        var drawn = (await host.EvaluateAsync(MarkdownSurfaceTestScripts.MermaidSvgId)).GetString();

        File.WriteAllText(path, DiagramDocument("third"));
        await host.RefreshAsync(path);

        Assert.Equal(drawn, (await host.EvaluateAsync(MarkdownSurfaceTestScripts.MermaidSvgId)).GetString());
        Assert.Contains("third", (await host.EvaluateAsync("document.body.textContent")).GetString());
    });

    [Fact]
    public Task RefreshingAfterATopicWasRemoved_DropsOnlyThatSection() => wpf.RunAsync(async () =>
    {
        var path = WriteDocument("remove.md", Document(editedTopic: -1, insertedAfter: -1));
        await using var host = await MarkdownSurfaceTestHost.CreateAsync(folder, LightAppearance);
        await host.ShowAsync(path);
        await host.EvaluateAsync(MarkSectionsScript);
        var before = await Marks(host);

        File.WriteAllText(path, Document(editedTopic: -1, insertedAfter: -1, removedTopic: 4));
        await host.RefreshAsync(path);

        var after = await Marks(host);
        Assert.Equal(before.Count - 1, after.Count);
        Assert.DoesNotContain(after, mark => mark is null);
        Assert.DoesNotContain(4L, after.Select(mark => mark));
    });

    [Fact]
    public Task RefreshingAPageThatHasNotShownTheDocument_ShowsItWhole() => wpf.RunAsync(async () =>
    {
        var path = WriteDocument("fresh.md", Document(editedTopic: -1, insertedAfter: -1));
        await using var host = await MarkdownSurfaceTestHost.CreateAsync(folder, LightAppearance);

        await host.RefreshAsync(path);

        Assert.Equal(PageTitle, (await host.EvaluateAsync("document.querySelector('#doc h1').textContent")).GetString());
        Assert.True((await host.EvaluateAsync("document.querySelectorAll('#doc h2').length")).GetInt32() == Topics);
    });

    [Fact]
    public Task RefreshingWhileReading_KeepsTheHeadingWhereItWas() => wpf.RunAsync(async () =>
    {
        var path = WriteDocument("place.md", Document(editedTopic: -1, insertedAfter: -1));
        await using var host = await MarkdownSurfaceTestHost.CreateAsync(folder, LightAppearance);
        await host.ShowAsync(path);
        await host.EvaluateAsync(MarkdownSurfaceTestScripts.Park("topic-4", ParkOffset));
        await host.WaitUntilAsync(MarkdownSurfaceTestScripts.Parked, "topic 4 to rest below the top");
        var before = await host.SettledTopAsync("topic-4");

        File.WriteAllText(path, Document(editedTopic: 1, insertedAfter: -1));
        await host.RefreshAsync(path);
        var after = await host.SettledTopAsync("topic-4");

        Assert.True(Math.Abs(after - before) <= PositionTolerance, $"Topic 4 was {before:0.#}px from the top before the refresh and {after:0.#}px after it.");
    });

    [Fact]
    public Task ScrollingBetweenTwoHeadings_LandsTheFractionOfTheWayDown() => wpf.RunAsync(async () =>
    {
        var path = WriteDocument("between.md", Document(editedTopic: -1, insertedAfter: -1));
        await using var host = await MarkdownSurfaceTestHost.CreateAsync(folder, LightAppearance);
        await host.ShowAsync(path);

        host.Surface.ScrollBetweenHeadings("topic-1", "topic-2", 0.5);
        await host.WaitUntilAsync(
            "(() => { const a = document.getElementById('topic-1').getBoundingClientRect().top + scrollY;"
            + " const b = document.getElementById('topic-2').getBoundingClientRect().top + scrollY;"
            + " return Math.abs(scrollY - (a + (b - a) / 2)) < 3; })()",
            "the page to rest halfway between the two headings");

        host.Surface.ScrollBetweenHeadings(null, "topic-0", 0.0);
        await host.WaitUntilAsync("scrollY === 0", "the page to go to the top");
    });

    private static async Task<List<long?>> Marks(MarkdownSurfaceTestHost host)
    {
        var marks = await host.EvaluateAsync(MarksScript);
        return [.. marks.EnumerateArray().Select(mark => mark.ValueKind == System.Text.Json.JsonValueKind.Null ? (long?)null : mark.GetInt64())];
    }

    private static async Task<List<long?>> BlockMarks(MarkdownSurfaceTestHost host)
    {
        var marks = await host.EvaluateAsync("[...document.querySelectorAll('#doc > section > *')].map(block => block.testMark ?? null)");
        return [.. marks.EnumerateArray().Select(mark => mark.ValueKind == System.Text.Json.JsonValueKind.Null ? (long?)null : mark.GetInt64())];
    }

    private static string SmallDocument(string first, string second, string third) =>
        $"# Small document\n\n{first}\n\n```csharp\nvar x = 1;\n```\n\n{second}\n\n{third}\n";

    private static string DiagramDocument(string text) =>
        $"# Diagram document\n\n```mermaid\ngraph TD\n    A[Start] --> B[Done]\n```\n\nA closing paragraph, {text}.\n";

    private string WriteDocument(string name, string text)
    {
        var path = Path.Combine(folder, name);
        File.WriteAllText(path, text);
        return path;
    }

    /// <summary>Each topic is longer than a section, so every heading starts one and an edit stays inside its own.</summary>
    private static string Document(int editedTopic, int insertedAfter) => Document(editedTopic, insertedAfter, -1);

    private static string Document(int editedTopic, int insertedAfter, int removedTopic)
    {
        var builder = new StringBuilder("# ").Append(PageTitle).Append("\n\n");
        for (var topic = 0; topic < Topics; topic++)
        {
            if (topic != removedTopic)
            {
                AppendTopic(builder, topic, $"Topic {topic}", topic == editedTopic);
            }

            if (topic == insertedAfter)
            {
                AppendTopic(builder, topic, "Inserted topic", false);
            }
        }

        return builder.ToString();
    }

    private static void AppendTopic(StringBuilder builder, int topic, string title, bool edited)
    {
        builder.Append("## ").Append(title).Append("\n\n");
        if (edited)
        {
            builder.Append("an edit in topic ").Append(topic).Append("\n\n");
        }

        for (var paragraph = 0; paragraph < ParagraphsPerTopic; paragraph++)
        {
            builder.Append("Paragraph ").Append(paragraph).Append(" of ").Append(title).Append(" with some words to give it a little length.\n\n");
        }
    }
}
