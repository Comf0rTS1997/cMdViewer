using System.Reflection;
using cMdViewer.Services;

namespace cMdViewer.Tests;

public sealed class AboutNoticeCatalogTests
{
    private const string NoticeResourcePrefix = "cMdViewer.Notices.AboutNotice";
    private const string ApplicationNoticeResource = NoticeResourcePrefix + "CMdViewer.txt";
    private const string CopyrightPrefix = "Copyright © ";

    // Everything the app ships that comes from somebody else, which is what the notices must cover.
    private static readonly string[] ShippedComponents =
    [
        "AvalonEdit",
        "CommunityToolkit.Mvvm",
        "Expat",
        "Graphviz",
        "highlight.js",
        "KaTeX",
        "KaTeX fonts",
        "Markdig",
        "Mermaid",
        "Microsoft Edge WebView2",
        "Microsoft.Extensions.DependencyInjection",
        "Viz.js",
        "WPF-UI",
    ];

    private readonly AboutNoticeCatalog catalog = new();

    [Fact]
    public void TheApplicationLicense_IsTheMitLicense_AndNamesTheOwnerOfTheCopyright()
    {
        var notice = catalog.LoadApplication();
        var copyright = typeof(AboutNoticeCatalog).Assembly.GetCustomAttribute<AssemblyCopyrightAttribute>()!.Copyright;

        Assert.Equal(AppIdentity.Name, notice.Name);
        Assert.Equal("MIT", notice.License);
        Assert.Contains("Permission is hereby granted, free of charge", notice.Text);
        Assert.Contains("THE SOFTWARE IS PROVIDED \"AS IS\"", notice.Text);
        Assert.StartsWith(CopyrightPrefix, copyright);
        Assert.Contains(copyright[CopyrightPrefix.Length..], notice.Text);
    }

    [Fact]
    public void TheThirdPartyList_CoversEverythingTheAppShips_SortedAndWithoutDuplicates()
    {
        var names = catalog.LoadThirdParty().Select(notice => notice.Name).ToList();

        Assert.Equal(ShippedComponents, names);
        Assert.Equal(names.Count, names.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal(names.OrderBy(name => name, StringComparer.OrdinalIgnoreCase), names);
    }

    [Fact]
    public void EveryThirdPartyNotice_HasASummary_AHttpsLink_AndALicenseTextWithItsCopyright()
    {
        foreach (var notice in catalog.LoadThirdParty())
        {
            Assert.False(string.IsNullOrWhiteSpace(notice.Summary), notice.Name);
            Assert.False(string.IsNullOrWhiteSpace(notice.License), notice.Name);
            Assert.True(notice.HasLink, notice.Name);
            Assert.Equal(Uri.UriSchemeHttps, notice.Link!.Scheme);
            Assert.False(string.IsNullOrWhiteSpace(notice.LinkText), notice.Name);
            Assert.Contains("Copyright", notice.Text, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void EveryThirdPartyText_HoldsTheWordingOfTheLicenseItIsListedUnder()
    {
        foreach (var notice in catalog.LoadThirdParty())
        {
            Assert.Contains(WordingOf(notice.License), notice.Text);
        }
    }

    [Fact]
    public void EveryEmbeddedLicenseText_BelongsToANotice()
    {
        var texts = typeof(AboutNoticeCatalog).Assembly.GetManifestResourceNames()
            .Count(name => name.StartsWith(NoticeResourcePrefix, StringComparison.Ordinal) && name.EndsWith(".txt", StringComparison.Ordinal) && name != ApplicationNoticeResource);

        Assert.Equal(catalog.LoadThirdParty().Count, texts);
    }

    private static string WordingOf(string license) => license switch
    {
        "MIT" => "Permission is hereby granted, free of charge",
        "BSD-2-Clause" or "BSD-3-Clause" or "BSD-style" => "Redistribution and use in source and binary forms",
        "EPL-1.0" => "Eclipse Public License",
        "OFL-1.1" => "SIL OPEN FONT LICENSE",
        _ => throw new InvalidOperationException($"The wording of {license} is not known to this test."),
    };
}
