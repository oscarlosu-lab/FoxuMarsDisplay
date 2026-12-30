using System.IO;
using System.Windows;
using System.Windows.Controls;
using FoxuMarsDisplay.Core.Host;
using FoxuMarsDisplay.Core.Themes;
using FoxuMarsDisplay.Services;

namespace FoxuMarsDisplay;

public partial class AiPromptGeneratorWindow : Window
{
    private sealed record ResolutionChoice(int Width, int Height, string Label)
    {
        public override string ToString() => Label;
    }

    private readonly DisplayHost? _host;
    private readonly Action<string>? _onImportThemeFile;
    private bool _suppressEvents;

    public AiPromptGeneratorWindow(DisplayHost? host = null, int initialWidth = 0, int initialHeight = 0, Action<string>? onImportThemeFile = null)
    {
        _host = host;
        _onImportThemeFile = onImportThemeFile;
        InitializeComponent();
        LocalizationService.ApplyWindowDirection(this);
        LocalizationService.LanguageChanged += OnGlobalLanguageChanged;

        _suppressEvents = true;
        PopulatePresets();
        PopulateResolutions(initialWidth, initialHeight);
        PopulateStylesAndPalettes();
        TxtPromptConcept.Text = AiThemePromptGenerator.Presets[0].Concept;
        _suppressEvents = false;

        RebuildPrompt();
    }

    private void OnGlobalLanguageChanged(string _)
    {
        LocalizationService.ApplyWindowDirection(this);
        RebuildPrompt();
    }

    protected override void OnClosed(EventArgs e)
    {
        LocalizationService.LanguageChanged -= OnGlobalLanguageChanged;
        base.OnClosed(e);
    }

    private void PopulatePresets()
    {
        PresetsPanel.Children.Clear();
        foreach (var preset in AiThemePromptGenerator.Presets)
        {
            var btn = new Button
            {
                Content = preset.Label,
                Style = (Style)FindResource("CyberButton"),
                Padding = new Thickness(9, 4, 9, 4),
                Margin = new Thickness(0, 0, 6, 6),
                FontSize = 11,
                Tag = preset
            };
            btn.Click += (_, _) =>
            {
                _suppressEvents = true;
                TxtPromptConcept.Text = preset.Concept;
                SelectStringInCombo(CmbPromptStyle, preset.Style);
                SelectStringInCombo(CmbPromptPalette, preset.Palette);
                _suppressEvents = false;
                RebuildPrompt();
            };
            PresetsPanel.Children.Add(btn);
        }
    }

    private void PopulateResolutions(int initialWidth, int initialHeight)
    {
        CmbPromptResolution.Items.Clear();
        var added = new HashSet<string>(StringComparer.Ordinal);

        if (initialWidth > 0 && initialHeight > 0)
        {
            string key = $"{initialWidth}x{initialHeight}";
            added.Add(key);
            CmbPromptResolution.Items.Add(new ResolutionChoice(initialWidth, initialHeight, $"{key} ★"));
        }

        if (_host is not null)
        {
            int i = 1;
            string screenLabel = LocalizationService.T("Str_ScreenTitleInline");
            foreach (var s in _host.GetStatuses())
            {
                string key = $"{s.Width}x{s.Height}";
                if (added.Add(key))
                    CmbPromptResolution.Items.Add(new ResolutionChoice(s.Width, s.Height, $"{key} ({screenLabel} {i})"));
                i++;
            }
        }

        (int W, int H)[] defaults = [(360, 960), (240, 320), (320, 240), (480, 480), (480, 320), (800, 480), (1024, 600), (480, 1920), (320, 1480)];
        foreach (var (w, h) in defaults)
        {
            string key = $"{w}x{h}";
            if (added.Add(key))
                CmbPromptResolution.Items.Add(new ResolutionChoice(w, h, key));
        }

        if (CmbPromptResolution.Items.Count > 0)
            CmbPromptResolution.SelectedIndex = 0;
    }

    private void PopulateStylesAndPalettes()
    {
        CmbPromptStyle.Items.Clear();
        foreach (var s in AiThemePromptGenerator.Styles)
            CmbPromptStyle.Items.Add(s);
        CmbPromptStyle.SelectedIndex = 0;

        CmbPromptPalette.Items.Clear();
        foreach (var p in AiThemePromptGenerator.Palettes)
            CmbPromptPalette.Items.Add(p);
        CmbPromptPalette.SelectedIndex = 0;
    }

    private static void SelectStringInCombo(ComboBox combo, string target)
    {
        for (int i = 0; i < combo.Items.Count; i++)
        {
            if (string.Equals(combo.Items[i]?.ToString(), target, StringComparison.OrdinalIgnoreCase))
            {
                combo.SelectedIndex = i;
                return;
            }
        }
    }

    private AiPromptMode GetSelectedMode() =>
        ((CmbPromptMode.SelectedItem as ComboBoxItem)?.Tag as string) switch
        {
            "mj" => AiPromptMode.BackgroundArtMidjourney,
            "json" => AiPromptMode.CompleteFoxuJson,
            _ => AiPromptMode.BackgroundArtUniversal
        };

    private void OnModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressEvents) return;
        bool isJson = GetSelectedMode() == AiPromptMode.CompleteFoxuJson;
        if (PanelSensors is not null)
            PanelSensors.Visibility = isJson ? Visibility.Visible : Visibility.Collapsed;
        if (PanelJsonImport is not null)
            PanelJsonImport.Visibility = isJson ? Visibility.Visible : Visibility.Collapsed;
        RebuildPrompt();
    }

    private void OnOptionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressEvents) return;
        RebuildPrompt();
    }

    private void OnTextOptionChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressEvents) return;
        RebuildPrompt();
    }

    private void OnCheckOptionChanged(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents) return;
        RebuildPrompt();
    }

    private List<string> CollectSelectedSensors()
    {
        var list = new List<string>();
        if (ChkSenCpu.IsChecked == true) { list.Add("CPUTemp"); list.Add("CpuUsage"); }
        if (ChkSenGpu.IsChecked == true) { list.Add("GPUTemp"); list.Add("GpuUsage"); }
        if (ChkSenRam.IsChecked == true) list.Add("MemoryUsage");
        if (ChkSenFps.IsChecked == true) list.Add("FPS");
        if (ChkSenNet.IsChecked == true) { list.Add("NetDown"); list.Add("NetUp"); }
        if (ChkSenClock.IsChecked == true) list.Add("Time");
        if (ChkSenWeather.IsChecked == true) list.Add("WEATHER_TEMP");
        if (ChkSenAudio.IsChecked == true) list.Add("AudioFFT");
        return list;
    }

    private void RebuildPrompt()
    {
        if (TxtGeneratedPrompt is null) return;
        var res = CmbPromptResolution.SelectedItem as ResolutionChoice ?? new ResolutionChoice(360, 960, "360x960");
        string ratio = AiThemePromptGenerator.ComputeAspectRatio(res.Width, res.Height);
        string ori = res.Width == res.Height
            ? LocalizationService.T("Str_OriSquareFull")
            : (res.Height > res.Width
                ? LocalizationService.T("Str_OriVerticalFull")
                : LocalizationService.T("Str_OriHorizontalFull"));
        if (TxtAspectBadge is not null)
            TxtAspectBadge.Text = $"{ratio} {ori}";

        var opts = new AiPromptOptions(
            TxtPromptConcept.Text ?? string.Empty,
            res.Width,
            res.Height,
            CmbPromptStyle.SelectedItem?.ToString() ?? AiThemePromptGenerator.Styles[0],
            CmbPromptPalette.SelectedItem?.ToString() ?? AiThemePromptGenerator.Palettes[0],
            GetSelectedMode(),
            ChkHudSafeZones.IsChecked == true,
            ChkNoEmbeddedText.IsChecked == true,
            CollectSelectedSensors());

        TxtGeneratedPrompt.Text = AiThemePromptGenerator.GeneratePrompt(opts);
        TxtCopyStatus.Text = string.Empty;
    }

    private void OnCopyPromptClick(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(TxtGeneratedPrompt.Text ?? string.Empty);
            TxtCopyStatus.Text = LocalizationService.T("Str_Ai_Copied");
        }
        catch
        {
            TxtCopyStatus.Text = "⚠️ " + LocalizationService.T("Str_Ai_CopyBtn");
        }
    }

    private void OnImportJsonClick(object sender, RoutedEventArgs e)
    {
        if (!AiThemePromptGenerator.TryExtractFoxuThemeJson(TxtAiJsonInput.Text, out string cleanJson, out string err))
        {
            TxtImportStatus.Text = LocalizationService.Format("Str_Ai_ImportInvalidFmt", err);
            return;
        }

        string tempDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "FoxuMarsDisplay", "custom_themes", "ai_drafts");
        Directory.CreateDirectory(tempDir);
        string jsonPath = Path.Combine(tempDir, $"ai_theme_{DateTime.Now:yyyyMMdd_HHmmss}.json");
        File.WriteAllText(jsonPath, cleanJson, new System.Text.UTF8Encoding(false));

        if (_onImportThemeFile is not null)
        {
            _onImportThemeFile(jsonPath);
            Close();
            return;
        }

        var editor = new ThemeEditorWindow(_host) { Owner = Owner };
        editor.LoadThemeFromFile(jsonPath);
        editor.Show();
        Close();
    }
}
