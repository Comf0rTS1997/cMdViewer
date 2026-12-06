using System.Collections.Frozen;
using Markdig.Renderers;
using Markdig.Renderers.Html;
using Markdig.Syntax;

namespace cMdViewer.Core.Rendering;

/// <summary>Renders code as a titled card and routes diagram and math fences to client-side renderers.</summary>
internal sealed class MarkdownCodeBlockRenderer : HtmlObjectRenderer<CodeBlock>
{
    private const string MermaidKind = "mermaid";
    private const string GraphvizKind = "graphviz";
    private const string MathLanguage = "math";
    private const string PlainTextLabel = "Text";

    private static readonly FrozenDictionary<string, string> DiagramKinds = new Dictionary<string, string>
    {
        ["mermaid"] = MermaidKind,
        ["dot"] = GraphvizKind,
        ["graphviz"] = GraphvizKind,
        ["gv"] = GraphvizKind,
    }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenDictionary<string, string> LanguageLabels = new Dictionary<string, string>
    {
        ["bash"] = "Bash",
        ["bat"] = "Batch",
        ["c"] = "C",
        ["cmd"] = "Batch",
        ["cpp"] = "C++",
        ["cs"] = "C#",
        ["csharp"] = "C#",
        ["css"] = "CSS",
        ["diff"] = "Diff",
        ["dockerfile"] = "Dockerfile",
        ["fs"] = "F#",
        ["fsharp"] = "F#",
        ["go"] = "Go",
        ["html"] = "HTML",
        ["ini"] = "INI",
        ["java"] = "Java",
        ["javascript"] = "JavaScript",
        ["js"] = "JavaScript",
        ["json"] = "JSON",
        ["jsx"] = "JSX",
        ["kotlin"] = "Kotlin",
        ["markdown"] = "Markdown",
        ["md"] = "Markdown",
        ["php"] = "PHP",
        ["powershell"] = "PowerShell",
        ["ps1"] = "PowerShell",
        ["pwsh"] = "PowerShell",
        ["py"] = "Python",
        ["python"] = "Python",
        ["rb"] = "Ruby",
        ["ruby"] = "Ruby",
        ["rs"] = "Rust",
        ["rust"] = "Rust",
        ["sh"] = "Shell",
        ["shell"] = "Shell",
        ["sql"] = "SQL",
        ["swift"] = "Swift",
        ["toml"] = "TOML",
        ["ts"] = "TypeScript",
        ["tsx"] = "TSX",
        ["typescript"] = "TypeScript",
        ["vb"] = "VB.NET",
        ["xaml"] = "XAML",
        ["xml"] = "XML",
        ["yaml"] = "YAML",
        ["yml"] = "YAML",
    }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    private readonly IMarkdownObjectRenderer innerRenderer;

    public MarkdownCodeBlockRenderer(IMarkdownObjectRenderer innerRenderer)
    {
        this.innerRenderer = innerRenderer;
    }

    protected override void Write(HtmlRenderer renderer, CodeBlock obj)
    {
        if (!renderer.EnableHtmlForBlock)
        {
            innerRenderer.Write(renderer, obj);
            return;
        }

        var language = (obj as FencedCodeBlock)?.Info ?? string.Empty;
        if (DiagramKinds.TryGetValue(language, out var kind))
        {
            WriteDiagram(renderer, obj, kind);
            return;
        }

        if (language.Equals(MathLanguage, StringComparison.OrdinalIgnoreCase))
        {
            WriteMath(renderer, obj);
            return;
        }

        WriteCode(renderer, obj, language);
    }

    private void WriteCode(HtmlRenderer renderer, CodeBlock block, string language)
    {
        renderer.EnsureLine();
        renderer.Write("<div class=\"code-block\"><div class=\"code-header\"><span class=\"code-lang\">");
        renderer.WriteEscape(LanguageLabels.GetValueOrDefault(language, string.IsNullOrWhiteSpace(language) ? PlainTextLabel : language));
        renderer.Write("</span><button class=\"code-copy\" type=\"button\" aria-label=\"Copy code\">");
        renderer.WriteLine("<span class=\"code-copy-label\">Copy</span></button></div>");
        innerRenderer.Write(renderer, block);
        renderer.WriteLine("</div>");
    }

    private static void WriteDiagram(HtmlRenderer renderer, CodeBlock block, string kind)
    {
        renderer.EnsureLine();
        renderer.Write("<div class=\"diagram\" data-kind=\"").Write(kind).Write("\"><pre class=\"diagram-source\">");
        renderer.WriteLeafRawLines(block, true, true, false);
        renderer.WriteLine("</pre></div>");
    }

    private static void WriteMath(HtmlRenderer renderer, CodeBlock block)
    {
        renderer.EnsureLine();
        renderer.WriteLine("<div class=\"math\">\\[");
        renderer.WriteLeafRawLines(block, true, true, false);
        renderer.WriteLine("\\]</div>");
    }
}
