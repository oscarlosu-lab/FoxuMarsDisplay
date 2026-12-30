using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using FoxuMarsDisplay.Core.Rendering;
using FoxuMarsDisplay.Core.Sensors;
using FoxuMarsDisplay.Core.Themes;
using FoxuMarsDisplay.Services;
using Microsoft.Win32;

namespace FoxuMarsDisplay;

public partial class ThemeShareWindow : Window
{
    private string? _selectedThemePath;

    public ThemeShareWindow(string? initialThemePath = null)
    {
        InitializeComponent();
        LocalizationService.ApplyWindowDirection(this);
        LocalizationService.LanguageChanged += OnGlobalLanguageChanged;

        foreach (var cat in CommunityThemeShareHelper.Categories)
            CmbShareCategory.Items.Add(cat);
        CmbShareCategory.SelectedIndex = 0;

        if (!string.IsNullOrWhiteSpace(initialThemePath) &&
            (File.Exists(initialThemePath) || Directory.Exists(initialThemePath)))
        {
            LoadThemeSelection(initialThemePath);
        }
    }

    private void OnGlobalLanguageChanged(string _)
    {
        LocalizationService.ApplyWindowDirection(this);
    }

    protected override void OnClosed(EventArgs e)
    {
        LocalizationService.LanguageChanged -= OnGlobalLanguageChanged;
        base.OnClosed(e);
    }

    private void OnPickThemeFileClick(object sender, RoutedEventArgs e)
    {
        string customDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "FoxuMarsDisplay", "custom_themes");
        var dlg = new OpenFileDialog
        {
            InitialDirectory = Directory.Exists(customDir) ? customDir : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            Filter = LocalizationService.T("Str_FilterThemesCompact")
        };
        if (dlg.ShowDialog() == true)
            LoadThemeSelection(dlg.FileName);
    }

    private void LoadThemeSelection(string themePath)
    {
        _selectedThemePath = themePath;
        TxtThemeFilePath.Text = Path.GetFileName(themePath);
        TxtShareStatus.Text = string.Empty;

        try
        {
            var meta = CommunityThemeShareHelper.InspectTheme(themePath);
            TxtShareName.Text = meta.ThemeName;
            string sizeMb = (meta.FileSizeBytes / (1024.0 * 1024.0)).ToString("0.00");
            string res = meta.Width > 0 && meta.Height > 0 ? $"{meta.Width}x{meta.Height}" : "Auto";
            string localizedOri = meta.Orientation switch
            {
                "Square" => LocalizationService.T("Str_OriSquareFull"),
                "Vertical" => LocalizationService.T("Str_OriVerticalFull"),
                "Horizontal" => LocalizationService.T("Str_OriHorizontalFull"),
                _ => meta.Orientation
            };
            TxtShareMetaBadge.Text = $"{res} · {localizedOri}\n{meta.WidgetCount} widgets · {sizeMb} MB";

            var loaded = UnifiedThemeLoader.Load(themePath);
            if (loaded is not null)
            {
                int pw = Math.Clamp((int)Math.Round(loaded.CanvasWidth), 64, 1920);
                int ph = Math.Clamp((int)Math.Round(loaded.CanvasHeight), 64, 1920);
                using var renderer = new SkiaThemeRenderer(loaded, pw, ph, 12, 100, 0);
                renderer.RenderIfDirty(new SensorSnapshot { CpuTemp = 54, CpuUsage = 38, GpuTemp = 62, GpuUsage = 71, MemoryUsagePct = 48, Fps = 120 }, 1000);
                byte[]? png = renderer.CopyPreviewPngBytes(360);
                if (png is { Length: > 0 })
                {
                    var bi = new BitmapImage();
                    using var ms = new MemoryStream(png);
                    bi.BeginInit();
                    bi.CacheOption = BitmapCacheOption.OnLoad;
                    bi.StreamSource = ms;
                    bi.EndInit();
                    bi.Freeze();
                    ImgSharePreview.Source = bi;
                }
            }
        }
        catch
        {
            TxtShareStatus.Text = LocalizationService.T("Str_Ed_ThemeLoadFailed");
        }
    }

    private void OnCopyDetailsClick(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_selectedThemePath))
        {
            TxtShareStatus.Text = LocalizationService.T("Str_Share_SelectFirst");
            return;
        }
        var meta = CommunityThemeShareHelper.InspectTheme(
            _selectedThemePath,
            TxtShareName.Text,
            TxtShareAuthor.Text,
            CmbShareCategory.SelectedItem?.ToString(),
            TxtShareDesc.Text);
        Clipboard.SetText(CommunityThemeShareHelper.FormatSubmissionMarkdown(meta));
        TxtShareStatus.Text = LocalizationService.T("Str_Share_Copied");
    }

    private void OnShareGitHubClick(object sender, RoutedEventArgs e) =>
        ExecuteShare(openHuggingFace: false);

    private void OnShareHuggingFaceClick(object sender, RoutedEventArgs e) =>
        ExecuteShare(openHuggingFace: true);

    private void ExecuteShare(bool openHuggingFace)
    {
        if (string.IsNullOrWhiteSpace(_selectedThemePath))
        {
            TxtShareStatus.Text = LocalizationService.T("Str_Share_SelectFirst");
            return;
        }

        try
        {
            string shareRoot = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "FoxuMarsDisplay", "shared_themes");
            var pkg = CommunityThemeShareHelper.PrepareSharePackage(
                _selectedThemePath,
                shareRoot,
                TxtShareName.Text,
                TxtShareAuthor.Text,
                CmbShareCategory.SelectedItem?.ToString(),
                TxtShareDesc.Text);

            try { Clipboard.SetText(pkg.SubmissionMarkdown); } catch { }

            try
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{pkg.ThemePackagePath}\"") { UseShellExecute = true });
            }
            catch { }

            string url = openHuggingFace
                ? CommunityThemeShareHelper.HuggingFaceDiscussionsUrl
                : pkg.GitHubIssueUrl;
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });

            TxtShareStatus.Text = LocalizationService.T("Str_Share_PreparedOk");
        }
        catch
        {
            TxtShareStatus.Text = LocalizationService.T("Str_Ed_ThemeLoadFailed");
        }
    }
}
