using Microsoft.Web.WebView2.Core;

namespace cMdViewer.Services;

/// <summary>The browser start-up options that keep the embedded WebView2 from contacting anything, so documents are read fully offline.</summary>
public static class MarkdownSurfaceOfflineOptions
{
    /// <summary>Chromium switches that stop update checks, sync, phishing look-ups, usage pings and other background traffic.</summary>
    public const string BrowserArguments =
        "--disable-background-networking --disable-component-update --disable-sync --disable-domain-reliability " +
        "--disable-client-side-phishing-detection --disable-default-apps --no-pings --metrics-recording-only " +
        "--disable-features=msSmartScreenProtection,OptimizationHints,Translate";

    public static CoreWebView2EnvironmentOptions Create() => new()
    {
        AdditionalBrowserArguments = BrowserArguments,

        // Crash data stays on this machine instead of going to Microsoft.
        IsCustomCrashReportingEnabled = true,

        // The tracker list it works from is downloaded, and documents load nothing from the web anyway.
        EnableTrackingPrevention = false,
        AllowSingleSignOnUsingOSPrimaryAccount = false,
        AreBrowserExtensionsEnabled = false,
    };
}
