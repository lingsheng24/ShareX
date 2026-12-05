#nullable enable

using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using ShareX.AvaloniaUI.Theming;
using System;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;

namespace ShareX.Tools;

/// <summary>
/// 截图翻译结果窗口：显示 OCR 原文，调用免费翻译接口，展示译文。
/// </summary>
public partial class TranslationResultWindow : Window
{
    private static readonly HttpClient HttpClient = CreateHttpClient();

    private readonly string _sourceText;
    private string _translatedText = string.Empty;

    private TextBox _sourceBox = null!;
    private TextBox _resultBox = null!;
    private ComboBox _langCombo = null!;
    private Button _translateBtn = null!;
    private Button _copyBtn = null!;
    private Button _closeBtn = null!;
    private TextBlock _status = null!;

    public TranslationResultWindow() : this(string.Empty)
    {
    }

    public TranslationResultWindow(string sourceText)
    {
        _sourceText = sourceText;
        InitializeComponent();
        RequestedThemeVariant = ThemeManager.GetCurrentTheme();

        // 用 FindControl 显式查找，避免字段生成差异导致空引用
        _sourceBox = this.FindControl<TextBox>("SourceTextBox") ?? new TextBox();
        _resultBox = this.FindControl<TextBox>("ResultTextBox") ?? new TextBox();
        _langCombo = this.FindControl<ComboBox>("TargetLangCombo") ?? new ComboBox();
        _translateBtn = this.FindControl<Button>("TranslateButton") ?? new Button();
        _copyBtn = this.FindControl<Button>("CopyButton") ?? new Button();
        _closeBtn = this.FindControl<Button>("CloseButton") ?? new Button();
        _status = this.FindControl<TextBlock>("StatusText") ?? new TextBlock();

        _sourceBox.Text = sourceText;
        _resultBox.Text = string.Empty;
        _status.Text = string.Empty;

        _translateBtn.Click += OnTranslateClick;
        _copyBtn.Click += OnCopyClick;
        _closeBtn.Click += OnCloseClick;

        Opened += async (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(_sourceText))
            {
                await TranslateAsync();
            }
        };
    }

    private void InitializeComponent()
    {
        AvaloniaXamlLoader.Load(this);
    }

    private static HttpClient CreateHttpClient()
    {
        HttpClientHandler handler = new HttpClientHandler
        {
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
        };
        return new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(20) };
    }

    private static string DetectLanguage(string text)
    {
        bool hasChinese = false;
        bool hasKana = false;
        foreach (char c in text)
        {
            if (c >= 0x3040 && c <= 0x30FF) hasKana = true;         // 平假名/片假名
            else if (c >= 0x4E00 && c <= 0x9FFF) hasChinese = true; // 汉字
        }
        if (hasKana) return "ja";
        if (hasChinese) return "zh-CN";
        return "en";
    }

    private async Task TranslateAsync()
    {
        if (string.IsNullOrWhiteSpace(_sourceText)) return;

        string target = _langCombo.SelectedIndex switch
        {
            0 => "en",
            2 => "ja",
            _ => "zh-CN"
        };
        string source = DetectLanguage(_sourceText);
        if (source == target) target = source == "en" ? "zh-CN" : "en";

        try
        {
            Dispatcher.UIThread.Post(() =>
            {
                _status.Text = "翻译中...";
                _translateBtn.IsEnabled = false;
            });

            string url = $"https://api.mymemory.translated.net/get?q={Uri.EscapeDataString(_sourceText)}&langpair={source}|{target}";
            string json = await HttpClient.GetStringAsync(url);

            string? translated = ExtractJsonString(json, "translatedText");
            if (string.IsNullOrEmpty(translated))
            {
                throw new Exception("翻译服务未返回有效结果");
            }
            translated = translated.Replace("\\n", "\n").Replace("\\\"", "\"").Replace("\\/", "/");

            _translatedText = translated;
            Dispatcher.UIThread.Post(() =>
            {
                _resultBox.Text = translated;
                _status.Text = $"{source} → {target}";
                _translateBtn.IsEnabled = true;
            });
        }
        catch (Exception ex)
        {
            Dispatcher.UIThread.Post(() =>
            {
                _status.Text = "翻译失败: " + ex.Message;
                _translateBtn.IsEnabled = true;
            });
        }
    }

    private static string? ExtractJsonString(string json, string key)
    {
        string marker = "\"" + key + "\"";
        int idx = json.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (idx < 0) return null;
        int colon = json.IndexOf(':', idx + marker.Length);
        if (colon < 0) return null;
        int start = json.IndexOf('"', colon + 1);
        if (start < 0) return null;
        StringBuilder sb = new StringBuilder();
        for (int i = start + 1; i < json.Length; i++)
        {
            char c = json[i];
            if (c == '\\' && i + 1 < json.Length)
            {
                sb.Append(c).Append(json[i + 1]);
                i++;
                continue;
            }
            if (c == '"') break;
            sb.Append(c);
        }
        return sb.ToString();
    }

    private async void OnTranslateClick(object? sender, RoutedEventArgs e) => await TranslateAsync();

    private async void OnCopyClick(object? sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_translatedText)) return;
        if (Clipboard != null)
        {
            await Clipboard.SetTextAsync(_translatedText);
            _status.Text = "已复制译文";
        }
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
}
