using System.Globalization;
using System.Windows;
using FoxuMarsDisplay.Core.Localization;

namespace FoxuMarsDisplay.Services;

public static class LocalizationService
{
    private static ResourceDictionary? _activeDict;

    public static event Action<string>? LanguageChanged;

    public static string CurrentLanguageCode { get; private set; } = "en";

    public static bool IsRightToLeft =>
        LanguageCatalog.IsRightToLeft(CurrentLanguageCode);

    public static FlowDirection CurrentFlowDirection =>
        IsRightToLeft
            ? FlowDirection.RightToLeft
            : FlowDirection.LeftToRight;

    public static MessageBoxResult ShowMessageBox(
        string messageBoxText,
        string caption,
        MessageBoxButton button,
        MessageBoxImage icon,
        MessageBoxResult defaultResult = MessageBoxResult.None)
    {
        var options = IsRightToLeft
            ? (MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign)
            : MessageBoxOptions.None;
        return System.Windows.MessageBox.Show(messageBoxText, caption, button, icon, defaultResult, options);
    }

    public static string ResolveLanguageCode(string? configured, CultureInfo? osCulture = null) =>
        LanguageCatalog.ResolveLanguageCode(configured, osCulture);

    public static void ApplyLanguage(string? configured)
    {
        string code = LanguageCatalog.ResolveLanguageCode(configured);
        CurrentLanguageCode = code;

        var app = System.Windows.Application.Current;
        if (app is null) return;

        var uri = new Uri($"pack://application:,,,/FoxuMarsDisplay;component/Resources/Strings.{code}.xaml", UriKind.Absolute);
        var newDict = new ResourceDictionary { Source = uri };

        if (_activeDict is not null)
            app.Resources.MergedDictionaries.Remove(_activeDict);

        app.Resources.MergedDictionaries.Add(newDict);
        _activeDict = newDict;

        var flow = CurrentFlowDirection;
        foreach (Window win in app.Windows)
            ApplyWindowDirection(win, flow);

        LanguageChanged?.Invoke(code);
    }

    public static void ApplyWindowDirection(Window window)
    {
        ApplyWindowDirection(window, CurrentFlowDirection);
    }

    private static void ApplyWindowDirection(Window window, FlowDirection flow)
    {
        // Keep Window itself LeftToRight to avoid Win32 WS_EX_LAYOUTRTL mirroring bugs
        // on WindowChrome hit-testing and VisualBrush/RenderTargetBitmap rendering.
        window.FlowDirection = FlowDirection.LeftToRight;
        if (window.Content is FrameworkElement root)
            root.FlowDirection = flow;
    }

    public static string ToggleQuickLanguage(CultureInfo? osCulture = null)
    {
        string target = LanguageCatalog.GetQuickToggleTarget(CurrentLanguageCode, osCulture);
        ApplyLanguage(target);
        return target;
    }

    public static string GetQuickToggleLabel(CultureInfo? osCulture = null) =>
        LanguageCatalog.GetQuickToggleButtonText(CurrentLanguageCode, osCulture);

    public static string GetQuickToggleTooltip(CultureInfo? osCulture = null)
    {
        var cur = LanguageCatalog.GetOption(CurrentLanguageCode);
        string targetCode = LanguageCatalog.GetQuickToggleTarget(CurrentLanguageCode, osCulture);
        var target = LanguageCatalog.GetOption(targetCode);
        return Format("Str_QuickLangTooltipFmt", cur.NativeName, target.NativeName);
    }

    public static string T(string key)
    {
        var app = System.Windows.Application.Current;
        if (app?.TryFindResource(key) is string s)
            return s;
        return key;
    }

    public static string Format(string key, params object[] args)
    {
        string fmt = T(key);
        try
        {
            return string.Format(CultureInfo.CurrentCulture, fmt, args);
        }
        catch
        {
            return fmt;
        }
    }
}
