#region License Information (GPL v3)

/*
    ShareX - A program that allows you to take screenshots and share any file type
    Copyright (c) 2007-2026 ShareX Team

    This program is free software; you can redistribute it and/or
    modify it under the terms of the GNU General Public License
    as published by the Free Software Foundation; either version 2
    of the License, or (at your option) any later version.

    This program is distributed in the hope that it will be useful,
    but WITHOUT ANY WARRANTY; without even the implied warranty of
    MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
    GNU General Public License for more details.

    You should have received a copy of the GNU General Public License
    along with this program; if not, write to the Free Software
    Foundation, Inc., 51 Franklin Street, Fifth Floor, Boston, MA  02110-1301, USA.

    Optionally you can also view the license at <http://www.gnu.org/licenses/>.
*/

#endregion License Information (GPL v3)

#nullable enable

using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using ShareX.AvaloniaUI.Theming;
using ShareX.HelpersLib;
using ShareX.Icons;
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using AvaloniaBitmap = Avalonia.Media.Imaging.Bitmap;
using DrawingBitmap = SkiaSharp.SKBitmap;
using ImageFormat = SkiaSharp.SKEncodedImageFormat;

namespace ShareX.ScreenCaptureLib;

public partial class ScrollingCaptureWindow : Window
{
    private static readonly Cursor PanCursor = new(StandardCursorType.SizeAll);

    private readonly ScrollingCaptureService _service;
    private readonly Action<DrawingBitmap>? _uploadRequested;
    private readonly Action? _playNotificationSound;
    private AvaloniaBitmap? _previewBitmap;
    private bool _captureOperation;
    private bool _closeRequested;
    private bool _isPanning;
    private Point _panStart;
    private Vector _panStartOffset;

    private ScrollingCaptureRegionWindow? _regionWindow;
    private ScrollDragState? _dragState;
    private CancellationTokenSource? _manualLoopCts;
    private Task? _loopTask;
    private bool _manualActive;
    private bool _confirming;
    private int _pendingDy;
    private int _pendingWheelSteps;
    private double _pixelsPerStep = 64;
    private int _lastDirection;
    private bool _bottomReached;
    private bool _topReached;
    private Avalonia.Controls.WindowState _windowStateBeforeMinimize = Avalonia.Controls.WindowState.Normal;

    public ScrollingCaptureWindow()
        : this(new ScrollingCaptureOptions(), null, null, null)
    {
    }

    public ScrollingCaptureWindow(
        ScrollingCaptureOptions options,
        Action<DrawingBitmap>? uploadRequested,
        Action? playNotificationSound,
        RegionCaptureOptions? regionCaptureOptions)
    {
        _service = new ScrollingCaptureService(options, regionCaptureOptions);
        _uploadRequested = uploadRequested;
        _playNotificationSound = playNotificationSound;

        InitializeComponent();
        RequestedThemeVariant = ThemeManager.GetCurrentTheme();
        ScrollMethodInput.ItemsSource = Helpers.GetLocalizedEnumDescriptions<ScrollMethod>();
        WindowState = Avalonia.Controls.WindowState.Minimized;

        Opened += OnOpened;
        Activated += OnActivated;
        Closing += OnClosing;
        Closed += OnClosed;
    }

    public async Task StartStopAsync()
    {
        if (_manualActive)
        {
            await ConfirmManualCaptureAsync();
            return;
        }

        if (!_captureOperation)
        {
            await SelectWindowAsync();
        }
    }

    private async void OnOpened(object? sender, EventArgs e)
    {
        Opened -= OnOpened;
        await StartStopAsync();
    }

    private void OnActivated(object? sender, EventArgs e)
    {
        if (_manualActive && WindowState != Avalonia.Controls.WindowState.Minimized)
        {
            // Bringing the main window back while the frame is still open ends the manual capture.
            _ = CancelManualCaptureAsync();
        }
    }

    private void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_manualActive)
        {
            _closeRequested = true;
            _ = CancelManualCaptureAsync();
            e.Cancel = true;
        }
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _manualLoopCts?.Cancel();
        _regionWindow?.CloseFromHost();
        _regionWindow = null;
        _dragState = null;
        _previewBitmap?.Dispose();
        _service.Dispose();
    }

    private async Task SelectWindowAsync()
    {
        _captureOperation = true;
        OptionsOverlay.IsVisible = false;
        HidePrompt();
        ResetPreview();
        ResultSizeText.Text = string.Empty;
        StatusText.Text = Localization.Strings.ScrollingCaptureWindow_Selecting_region;
        StatusIcon.Icon = AppIcons.ScrollingCapture;
        StatusIcon.Foreground = Brushes.DodgerBlue;

        if (WindowState != Avalonia.Controls.WindowState.Minimized)
        {
            _windowStateBeforeMinimize = WindowState;
        }

        WindowState = Avalonia.Controls.WindowState.Minimized;

        try
        {
            await Task.Delay(250);

            if (await _service.SelectWindowAsync())
            {
                await BeginManualCaptureAsync();
            }
            else
            {
                StatusText.Text = Localization.Strings.ScrollingCaptureWindow_Selection_cancelled;
                RestoreAndActivate();
            }
        }
        catch (Exception ex)
        {
            DebugHelper.WriteException(ex);
            StatusText.Text = ex.Message;
            SetStatus(ScrollingCaptureStatus.Failed);
            RestoreAndActivate();
            ex.ShowError();
        }
        finally
        {
            _captureOperation = false;
        }
    }

    private async Task BeginManualCaptureAsync()
    {
        SetCaptureControlsEnabled(false);
        ResultSizeText.Text = string.Empty;
        ResetPreview();
        StatusText.Text = Localization.Strings.ScrollingCaptureWindow_Starting;
        StatusIcon.Icon = AppIcons.Loading;
        StatusIcon.Foreground = Brushes.DodgerBlue;

        try
        {
            DrawingBitmap? initial = await _service.BeginManualCaptureAsync();

            if (initial == null)
            {
                SetStatus(ScrollingCaptureStatus.Failed);
                RestoreAndActivate();
                return;
            }

            _pendingDy = 0;
            _pendingWheelSteps = 0;
            _pixelsPerStep = 64;
            _lastDirection = 0;
            _bottomReached = false;
            _topReached = false;
            _confirming = false;
            _manualActive = true;

            ScrollingCaptureRegionWindow regionWindow = new ScrollingCaptureRegionWindow(_service.SelectedRectangle);
            regionWindow.ConfirmRequested += OnRegionConfirmRequested;
            regionWindow.CancelRequested += OnRegionCancelRequested;
            _regionWindow = regionWindow;
            _dragState = regionWindow.DragState;
            regionWindow.Show();
            regionWindow.UpdateProgress(initial.Height, null);

            _manualLoopCts = new CancellationTokenSource();
            _loopTask = RunDragScrollLoopAsync(_manualLoopCts.Token);
        }
        catch (Exception ex)
        {
            DebugHelper.WriteException(ex);
            await CancelManualCaptureAsync();
            StatusText.Text = ex.Message;
            SetStatus(ScrollingCaptureStatus.Failed);
            ex.ShowError();
        }
    }

    private void OnRegionConfirmRequested()
    {
        _ = ConfirmManualCaptureAsync();
    }

    private void OnRegionCancelRequested()
    {
        _ = CancelManualCaptureAsync();
    }

    private async Task RunDragScrollLoopAsync(CancellationToken token)
    {
        try
        {
            bool wasDragging = false;

            while (!token.IsCancellationRequested)
            {
                ScrollDragState? state = _dragState;

                if (state == null || _regionWindow == null)
                {
                    break;
                }

                bool dragging = state.IsDragging;
                int dy = state.TakeDelta();
                int wheelNotches = state.TakeWheelNotches();

                if (dragging && !wasDragging)
                {
                    // A fresh gesture starts without leftover movement from the previous drag.
                    _pendingDy = 0;
                }

                wasDragging = dragging;

                if (wheelNotches != 0)
                {
                    // Wheel away from the user (positive notch) scrolls towards the top, towards the user scrolls down.
                    int wheelDirection = wheelNotches < 0 ? -1 : 1;

                    if (_lastDirection != 0 && wheelDirection != _lastDirection)
                    {
                        _bottomReached = false;
                        _topReached = false;
                    }

                    _lastDirection = wheelDirection;

                    if (!((wheelDirection < 0 && _bottomReached) || (wheelDirection > 0 && _topReached)))
                    {
                        // One notch equals one scroll step; the capture loop replays each step through the configured method.
                        _pendingWheelSteps -= wheelNotches;
                    }
                }

                if (dy != 0)
                {
                    _pendingDy += dy;

                    // Dragging the pointer up moves the content up (scrolls towards the end); dragging down goes back.
                    int direction = _pendingDy < 0 ? -1 : 1;

                    if (_lastDirection != 0 && direction != _lastDirection)
                    {
                        _bottomReached = false;
                        _topReached = false;
                    }

                    _lastDirection = direction;

                    if ((direction < 0 && _bottomReached) || (direction > 0 && _topReached))
                    {
                        _pendingDy = 0;
                    }
                }

                if (_pendingWheelSteps != 0)
                {
                    bool wheelDown = _pendingWheelSteps > 0;

                    if ((wheelDown && _bottomReached) || (!wheelDown && _topReached))
                    {
                        _pendingWheelSteps = 0;
                    }
                    else
                    {
                        _pendingWheelSteps += wheelDown ? -1 : 1;
                        await PerformScrollStepAsync(wheelDown, token);
                        continue;
                    }
                }

                if (_pendingDy != 0)
                {
                    int threshold = Math.Max(12, (int)Math.Round(_pixelsPerStep));
                    int direction = _pendingDy < 0 ? -1 : 1;

                    if (Math.Abs(_pendingDy) >= threshold && !((direction < 0 && _bottomReached) || (direction > 0 && _topReached)))
                    {
                        _pendingDy += direction < 0 ? threshold : -threshold;
                        await PerformScrollStepAsync(direction < 0, token);
                        continue;
                    }
                }

                await Task.Delay(12, token);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            DebugHelper.WriteException(ex);
        }
    }

    private async Task PerformScrollStepAsync(bool scrollDown, CancellationToken token)
    {
        try
        {
            ScrollingCaptureStepOutcome outcome = await _service.StepAsync(scrollDown);

            if (token.IsCancellationRequested || !_manualActive)
            {
                return;
            }

            switch (outcome.Result)
            {
                case ScrollingCaptureStepResult.Appended:
                    if (outcome.AppendedPixels > 0)
                    {
                        _pixelsPerStep = Math.Clamp(outcome.AppendedPixels, 24, 480);
                    }

                    _regionWindow?.UpdateProgress(outcome.ResultHeight, null);
                    break;

                case ScrollingCaptureStepResult.NoChange:
                    if (scrollDown)
                    {
                        _bottomReached = true;
                    }
                    else
                    {
                        _topReached = true;
                    }

                    _pendingDy = 0;
                    _pendingWheelSteps = 0;
                    _regionWindow?.UpdateProgress(outcome.ResultHeight, scrollDown
                        ? Localization.Strings.ScrollingCaptureWindow_Reached_bottom
                        : Localization.Strings.ScrollingCaptureWindow_Reached_top);
                    break;

                case ScrollingCaptureStepResult.NotOverlapping:
                    // Content moved outside the stitched range (for example back above the starting position).
                    _regionWindow?.UpdateProgress(outcome.ResultHeight, null);
                    break;
            }
        }
        catch (Exception ex)
        {
            DebugHelper.WriteException(ex);
        }
    }

    private async Task ConfirmManualCaptureAsync()
    {
        if (!_manualActive || _confirming)
        {
            return;
        }

        _confirming = true;
        _manualActive = false;

        try
        {
            await StopManualLoopAsync();
            CloseRegionWindow();

            DrawingBitmap? result = _service.FinishManualCapture();
            ScrollingCaptureStatus status = _service.Status;

            if (_closeRequested)
            {
                Close();
                return;
            }

            RestoreAndActivate();
            SetCaptureControlsEnabled(true);
            SetStatus(status);
            LoadImage(result);

            if (result != null)
            {
                ShowPrompt();
                _regionWindow = null;
                _playNotificationSound?.Invoke();
            }

            if (_service.Options.AutoUpload && result != null)
            {
                UploadResult();
            }
        }
        catch (Exception ex)
        {
            DebugHelper.WriteException(ex);
            SetStatus(ScrollingCaptureStatus.Failed);
            ex.ShowError();
        }
        finally
        {
            _confirming = false;
        }
    }

    private async Task CancelManualCaptureAsync()
    {
        if (!_manualActive)
        {
            return;
        }

        _manualActive = false;
        await StopManualLoopAsync();
        CloseRegionWindow();
        _service.CancelManualCapture();

        if (_closeRequested)
        {
            Close();
            return;
        }

        RestoreAndActivate();
        ResetPreview();
        SetCaptureControlsEnabled(true);
        ResultSizeText.Text = string.Empty;
        StatusIcon.Icon = AppIcons.CircleDashed;
        StatusIcon.Foreground = Brushes.Gray;
        StatusText.Text = Localization.Strings.ScrollingCaptureWindow_Cancelled;
    }

    private async Task StopManualLoopAsync()
    {
        _manualLoopCts?.Cancel();

        if (_loopTask != null)
        {
            try
            {
                await _loopTask;
            }
            catch
            {
            }

            _loopTask = null;
        }

        _manualLoopCts?.Dispose();
        _manualLoopCts = null;
    }

    private void CloseRegionWindow()
    {
        if (_regionWindow != null)
        {
            _regionWindow.ConfirmRequested -= OnRegionConfirmRequested;
            _regionWindow.CancelRequested -= OnRegionCancelRequested;
            _regionWindow.CloseFromHost();
            _regionWindow = null;
        }

        _dragState = null;
    }

    private void SetCaptureControlsEnabled(bool enabled)
    {
        CaptureButton.IsEnabled = enabled;
        OptionsButton.IsEnabled = enabled;
        UploadButton.IsEnabled = enabled && _service.Result != null;
        CopyButton.IsEnabled = enabled && _service.Result != null;
        bool hasResult = _service.Result != null;
        PromptCopyButton.IsEnabled = hasResult;
        PromptSaveButton.IsEnabled = hasResult;
        PromptUploadButton.IsEnabled = hasResult;
    }

    private void SetStatus(ScrollingCaptureStatus status)
    {
        switch (status)
        {
            case ScrollingCaptureStatus.Failed:
                StatusIcon.Icon = AppIcons.CircleX;
                StatusIcon.Foreground = Brushes.IndianRed;
                StatusText.Text = Localization.Strings.ScrollingCaptureWindow_Capture_failed;
                break;
            case ScrollingCaptureStatus.PartiallySuccessful:
                StatusIcon.Icon = AppIcons.Warning;
                StatusIcon.Foreground = Brushes.Goldenrod;
                StatusText.Text = Localization.Strings.ScrollingCaptureWindow_Capture_partially_successful;
                break;
            case ScrollingCaptureStatus.Successful:
                StatusIcon.Icon = AppIcons.CircleCheck;
                StatusIcon.Foreground = Brushes.MediumSeaGreen;
                StatusText.Text = Localization.Strings.ScrollingCaptureWindow_Capture_successful;
                break;
        }
    }

    private void ShowPrompt()
    {
        if (_service.Result == null)
        {
            return;
        }

        ResultPromptText.Text = $"{Localization.Strings.ScrollingCaptureWindow_Prompt_title} ({_service.Result.Width}×{_service.Result.Height})";
        ResultPromptPanel.IsVisible = true;
    }

    private void HidePrompt()
    {
        ResultPromptPanel.IsVisible = false;
    }

    private void LoadImage(DrawingBitmap? bitmap)
    {
        if (bitmap == null)
        {
            return;
        }

        using MemoryStream stream = new();
        bitmap.Save(stream, ImageFormat.Png);
        stream.Position = 0;

        AvaloniaBitmap preview = new(stream);
        _previewBitmap?.Dispose();
        _previewBitmap = preview;
        PreviewImage.Source = preview;
        PreviewScrollViewer.Offset = default;
        EmptyState.IsVisible = false;
        ResultSizeText.Text = $"{bitmap.Width}x{bitmap.Height}";
        UploadButton.IsEnabled = true;
        CopyButton.IsEnabled = true;
        SetCaptureControlsEnabled(true);
    }

    private void ResetPreview()
    {
        PreviewImage.Source = null;
        _previewBitmap?.Dispose();
        _previewBitmap = null;
        EmptyState.IsVisible = true;
        UploadButton.IsEnabled = false;
        CopyButton.IsEnabled = false;
    }

    private void RestoreAndActivate()
    {
        // Return to the state the window had before capture instead of forcing Normal,
        // so a maximized capture window keeps its size and position.
        WindowState = _windowStateBeforeMinimize == Avalonia.Controls.WindowState.Minimized
            ? Avalonia.Controls.WindowState.Normal
            : _windowStateBeforeMinimize;

        if (!IsVisible)
        {
            Show();
        }

        Activate();
    }

    private void UploadResult()
    {
        if (_service.Result != null)
        {
            _uploadRequested?.Invoke((DrawingBitmap)_service.Result.Copy());
            StatusText.Text = Localization.Strings.ScrollingCaptureWindow_Capture_successful;
        }
    }

    private void CopyResult()
    {
        if (_service.Result != null)
        {
            ClipboardHelpers.CopyImage(_service.Result);
            StatusIcon.Icon = AppIcons.CircleCheck;
            StatusIcon.Foreground = Brushes.MediumSeaGreen;
            StatusText.Text = Localization.Strings.ScrollingCaptureWindow_Copied;
        }
    }

    private async Task SaveResultAsync()
    {
        DrawingBitmap? result = _service.Result;

        if (result == null)
        {
            return;
        }

        try
        {
            IStorageFile? file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = Localization.Strings.ScrollingCaptureWindow_Save_title,
                SuggestedFileName = $"ShareX_{DateTime.Now:yyyy-MM-dd_HH-mm-ss}.png",
                DefaultExtension = "png",
                FileTypeChoices =
                [
                    new FilePickerFileType("PNG") { Patterns = ["*.png"] }
                ]
            });

            string? path = file?.TryGetLocalPath();

            if (string.IsNullOrEmpty(path))
            {
                return;
            }

            await Task.Run(() =>
            {
                using FileStream stream = File.Create(path);
                result.Save(stream, ImageFormat.Png);
            });

            StatusIcon.Icon = AppIcons.CircleCheck;
            StatusIcon.Foreground = Brushes.MediumSeaGreen;
            StatusText.Text = string.Format(Localization.Strings.ScrollingCaptureWindow_Saved_to, path);
        }
        catch (Exception ex)
        {
            DebugHelper.WriteException(ex);
            StatusIcon.Icon = AppIcons.CircleX;
            StatusIcon.Foreground = Brushes.IndianRed;
            StatusText.Text = Localization.Strings.ScrollingCaptureWindow_Save_failed;
            ex.ShowError();
        }
    }

    private async void OnCaptureClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => await StartStopAsync();

    private void OnUploadClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => UploadResult();

    private void OnCopyClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => CopyResult();

    private void OnPromptCopyClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => CopyResult();

    private async void OnPromptSaveClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        await SaveResultAsync();
    }

    private void OnPromptUploadClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => UploadResult();

    private void OnPromptCloseClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => HidePrompt();

    private void OnHelpClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => URLHelpers.OpenURL(Links.DocsScrollingScreenshot);

    private void OnOptionsClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        LoadOptions();
        OptionsOverlay.IsVisible = true;
    }

    private void OnCancelOptionsClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        OptionsOverlay.IsVisible = false;
    }

    private void OnSaveOptionsClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        ScrollingCaptureOptions options = _service.Options;
        options.ScrollMethod = (ScrollMethod)Math.Max(0, ScrollMethodInput.SelectedIndex);
        options.AutoUpload = AutoUploadInput.IsChecked == true;
        options.AutoIgnoreBottomEdge = AutoIgnoreBottomEdgeInput.IsChecked == true;
        OptionsOverlay.IsVisible = false;
    }

    private void LoadOptions()
    {
        ScrollingCaptureOptions options = _service.Options;
        ScrollMethodInput.SelectedIndex = (int)options.ScrollMethod;
        AutoUploadInput.IsChecked = options.AutoUpload;
        AutoIgnoreBottomEdgeInput.IsChecked = options.AutoIgnoreBottomEdge;
    }

    private void OnPreviewPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (PreviewImage.Source == null || !e.GetCurrentPoint(PreviewImage).Properties.IsLeftButtonPressed)
        {
            return;
        }

        _isPanning = true;
        _panStart = e.GetPosition(PreviewScrollViewer);
        _panStartOffset = PreviewScrollViewer.Offset;
        PreviewImage.Cursor = PanCursor;
        e.Pointer.Capture(PreviewImage);
        e.Handled = true;
    }

    private void OnPreviewPointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_isPanning || e.Pointer.Captured != PreviewImage)
        {
            return;
        }

        Point position = e.GetPosition(PreviewScrollViewer);
        Vector delta = position - _panStart;
        PreviewScrollViewer.Offset = new Vector(
            _panStartOffset.X - delta.X,
            _panStartOffset.Y - delta.Y);
        e.Handled = true;
    }

    private void OnPreviewPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (e.Pointer.Captured == PreviewImage)
        {
            e.Pointer.Capture(null);
        }

        EndPanning();
    }

    private void OnPreviewPointerCaptureLost(object? sender, PointerCaptureLostEventArgs e) => EndPanning();

    private void EndPanning()
    {
        _isPanning = false;
        PreviewImage.Cursor = null;
    }
}
