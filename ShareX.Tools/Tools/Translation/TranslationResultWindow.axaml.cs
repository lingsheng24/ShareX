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
using System.Text.Json;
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

    // 下拉框索引 → 语言代码（英文 / 中文 / 日文）
    private static readonly string[] TargetLanguages = { "en", "zh-CN", "ja" };

    public TranslationResultWindow() : this(string.Empty)
    {
    }

    public TranslationResultWindow(string sourceText)
    {
        _sourceText = sourceText;
        InitializeComponent();
        RequestedThemeVariant = ThemeManager.GetCurrentTheme();

        // 用 FindControl 显式查找，避免 XAML 字段生成差异导致空引用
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
            if (string.IsNullOrWhiteSpace(_sourceText)) return;

            // 首次打开按源语言自动选择互译目标：中→日、日→中、英→中
            // 之后仍可用下拉框手动切换并点「翻译」重翻
            _langCombo.SelectedIndex = DetectLanguage(_sourceText) switch
            {
                "ja" => 1,     // 中文
                "zh-CN" => 2,  // 日文
                _ => 1         // 中文
            };

            await TranslateAsync();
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

    /// <summary>
    /// 依据字符范围粗略判断源语言：含假名视为日文，仅汉字视为中文，其余视为英文。
    /// </summary>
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

        int idx = _langCombo.SelectedIndex;
        if (idx < 0 || idx >= TargetLanguages.Length) idx = 0;
        string target = TargetLanguages[idx];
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

            // 必须用 JsonDocument 反序列化：\uXXXX、\n、代理对等转义会自动还原为真实字符。
            // 早期版本手写截取字符串，导致 \u30b9 之类被当作字面文本显示（乱码）。
            string? translated = ExtractTranslatedText(json);
            if (string.IsNullOrWhiteSpace(translated))
            {
                throw new Exception("翻译服务未返回有效结果");
            }
            // MyMemory 偶尔把撇号等编码为 HTML 实体
            translated = WebUtility.HtmlDecode(translated);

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

    /// <summary>
    /// 从 MyMemory 响应 JSON 中取出 responseData.translatedText。
    /// 使用 JsonDocument 而非手工截取，确保 \uXXXX 转义被正确解码。
    /// </summary>
    private static string? ExtractTranslatedText(string json)
    {
        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement root = doc.RootElement;

        if (root.TryGetProperty("responseStatus", out JsonElement status)
            && status.ValueKind == JsonValueKind.Number
            && status.GetInt32() != 200)
        {
            string? detail = root.TryGetProperty("responseDetails", out JsonElement d)
                && d.ValueKind == JsonValueKind.String ? d.GetString() : null;
            throw new Exception(string.IsNullOrWhiteSpace(detail)
                ? $"翻译服务返回状态 {status.GetInt32()}"
                : detail!);
        }

        if (root.TryGetProperty("responseData", out JsonElement data)
            && data.TryGetProperty("translatedText", out JsonElement t)
            && t.ValueKind == JsonValueKind.String)
        {
            return t.GetString();
        }
        return null;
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
