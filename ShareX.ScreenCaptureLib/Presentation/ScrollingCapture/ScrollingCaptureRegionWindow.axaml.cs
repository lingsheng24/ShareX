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
using Avalonia.Threading;
using ShareX.HelpersLib;
using System;
using System.Runtime.InteropServices;
using DrawingRectangle = System.Drawing.Rectangle;

namespace ShareX.ScreenCaptureLib;

/// <summary>
/// The frame shown over the selected region while a manual scrolling capture is active. Its window region is a
/// one-pixel ring around the selection plus a control bar placed outside the selection, so the aperture stays
/// click-through and the captured pixels are never covered by this window. Drags inside the aperture are picked up
/// by a low-level mouse hook instead of by the window itself.
/// </summary>
public partial class ScrollingCaptureRegionWindow : Window
{
    private const int BorderPixels = 1;
    private const int GapPixels = 6;
    private const int RegionDiff = 4;
    private const int RegionOr = 2;
    private const uint WdaExcludeFromCapture = 0x00000011;

    private readonly DrawingRectangle _regionRectangle;
    private readonly int _frameWidth;
    private readonly int _frameHeight;
    private ScrollDragState? _dragState;
    private ScrollDragMouseHook? _hook;

    public event Action? ConfirmRequested;
    public event Action? CancelRequested;

    internal ScrollDragState DragState => _dragState ??= new ScrollDragState { Region = _regionRectangle };

    public ScrollingCaptureRegionWindow()
        : this(new DrawingRectangle(0, 0, 640, 420))
    {
    }

    public ScrollingCaptureRegionWindow(DrawingRectangle regionRectangle)
    {
        _regionRectangle = regionRectangle;
        _frameWidth = regionRectangle.Width + BorderPixels * 2;
        _frameHeight = regionRectangle.Height + BorderPixels * 2;

        InitializeComponent();

        Opened += OnOpened;
        Closed += OnClosed;
        KeyDown += OnKeyDown;
    }

    private void OnOpened(object? sender, EventArgs e)
    {
        Opened -= OnOpened;

        ConfigureGeometry();
        ApplyToolWindowStyle();
        ApplyNativeFrameRegion();
        ApplyCaptureExclusion();
        Dispatcher.UIThread.Post(() =>
        {
            ApplyNativeFrameRegion();
            ApplyCaptureExclusion();
        }, DispatcherPriority.Loaded);

        try
        {
            _hook = new ScrollDragMouseHook(DragState);
        }
        catch (Exception ex)
        {
            DebugHelper.WriteException(ex, "Scrolling capture drag hook could not be installed.");
        }

        UpdateProgress(0, null);
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        DisposeHook();
    }

    private void DisposeHook()
    {
        _hook?.Dispose();
        _hook = null;
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            CancelRequested?.Invoke();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            ConfirmRequested?.Invoke();
            e.Handled = true;
        }
    }

    private void OnConfirmClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        ConfirmRequested?.Invoke();
    }

    private void OnCancelClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        CancelRequested?.Invoke();
    }

    public void SetHint(string text)
    {
        HintText.Text = text;
    }

    public void UpdateProgress(int capturedHeight, string? message)
    {
        ProgressText.Text = string.IsNullOrEmpty(message)
            ? string.Format(Localization.Strings.ScrollingCaptureWindow_Captured_height, capturedHeight)
            : message;
    }

    public void CloseFromHost()
    {
        DisposeHook();
        Close();
    }

    private void ConfigureGeometry()
    {
        double scaling = Math.Max(0.5, Screens.ScreenFromPoint(new PixelPoint(_regionRectangle.X, _regionRectangle.Y))?.Scaling
            ?? Screens.Primary?.Scaling ?? 1);
        PixelRect screen = Screens.ScreenFromPoint(new PixelPoint(_regionRectangle.X, _regionRectangle.Y))?.Bounds
            ?? Screens.Primary?.Bounds ?? new PixelRect(0, 0, 1920, 1080);

        int frameX = _regionRectangle.X - BorderPixels;
        int frameY = _regionRectangle.Y - BorderPixels;
        int gapPx = (int)Math.Round(GapPixels * scaling);
        int barWidthPx = Math.Max(_frameWidth, (int)Math.Round(480 * scaling));
        int barHeightPx = (int)Math.Round(40 * scaling);

        if (barWidthPx > screen.Width)
        {
            barWidthPx = screen.Width;
        }

        int belowY = frameY + _frameHeight + gapPx;

        if (belowY + barHeightPx > screen.Bottom)
        {
            belowY = frameY - gapPx - barHeightPx;
        }

        if (belowY < screen.Y)
        {
            belowY = screen.Bottom - barHeightPx;
        }

        int barX = Math.Clamp(frameX, screen.X, Math.Max(screen.X, screen.Right - barWidthPx));
        int barY = belowY;

        int originX = Math.Min(frameX, barX);
        int originY = Math.Min(frameY, barY);
        int windowWidthPx = Math.Max(frameX + _frameWidth, barX + barWidthPx) - originX;
        int windowHeightPx = Math.Max(frameY + _frameHeight, barY + barHeightPx) - originY;

        Position = new PixelPoint(originX, originY);
        Width = windowWidthPx / scaling;
        Height = windowHeightPx / scaling;

        double frameLeft = (frameX - originX) / scaling;
        double frameTop = (frameY - originY) / scaling;
        Canvas.SetLeft(FrameBorder, frameLeft);
        Canvas.SetTop(FrameBorder, frameTop);
        FrameBorder.Width = _frameWidth / scaling;
        FrameBorder.Height = _frameHeight / scaling;
        FrameBorder.BorderThickness = new Thickness(BorderPixels / scaling);

        Canvas.SetLeft(ControlBar, (barX - originX) / scaling);
        Canvas.SetTop(ControlBar, (barY - originY) / scaling);
        ControlBar.Width = barWidthPx / scaling;
        ControlBar.Height = barHeightPx / scaling;

        _layout = new LayoutRects(
            new DrawingRectangle(frameX - originX, frameY - originY, _frameWidth, _frameHeight),
            new DrawingRectangle(barX - originX, barY - originY, barWidthPx, barHeightPx));
    }

    private LayoutRects _layout;

    private readonly record struct LayoutRects(DrawingRectangle Frame, DrawingRectangle Bar);

    private void ApplyToolWindowStyle()
    {
        IntPtr handle = TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;

        if (handle == IntPtr.Zero)
        {
            return;
        }

        WindowInfo info = new(handle);
        info.ExStyle |= WindowStyles.WS_EX_TOOLWINDOW | WindowStyles.WS_EX_NOACTIVATE;
    }

    private void ApplyNativeFrameRegion()
    {
        IntPtr handle = TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;

        if (handle == IntPtr.Zero)
        {
            return;
        }

        DrawingRectangle frame = _layout.Frame;
        DrawingRectangle bar = _layout.Bar;

        // Ring around the aperture: outer frame minus the capture rectangle (inset by the border width).
        IntPtr region = CreateRectRgn(frame.Left, frame.Top, frame.Right, frame.Bottom);
        IntPtr aperture = CreateRectRgn(
            frame.Left + BorderPixels,
            frame.Top + BorderPixels,
            frame.Right - BorderPixels,
            frame.Bottom - BorderPixels);

        if (region == IntPtr.Zero || aperture == IntPtr.Zero)
        {
            DeleteRegion(region);
            DeleteRegion(aperture);
            return;
        }

        CombineRgn(region, region, aperture, RegionDiff);
        DeleteObject(aperture);

        if (bar.Width > 0 && bar.Height > 0)
        {
            IntPtr barRegion = CreateRectRgn(bar.Left, bar.Top, bar.Right, bar.Bottom);

            if (barRegion != IntPtr.Zero)
            {
                CombineRgn(region, region, barRegion, RegionOr);
                DeleteObject(barRegion);
            }
        }

        if (SetWindowRgn(handle, region, true) == 0)
        {
            DeleteObject(region);
        }
    }

    private void ApplyCaptureExclusion()
    {
        IntPtr handle = TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;

        if (handle == IntPtr.Zero)
        {
            return;
        }

        // The full-window capture reads the screen with BitBlt; exclude this frame and its control bar so the
        // captured frames only contain the target window, never the overlay chrome. Requires Windows 10 2004+;
        // older builds simply keep the overlay visible in captures.
        try
        {
            SetWindowDisplayAffinity(handle, WdaExcludeFromCapture);
        }
        catch
        {
        }
    }

    private static void DeleteRegion(IntPtr region)
    {
        if (region != IntPtr.Zero)
        {
            DeleteObject(region);
        }
    }

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateRectRgn(int left, int top, int right, int bottom);

    [DllImport("gdi32.dll")]
    private static extern int CombineRgn(IntPtr destination, IntPtr source1, IntPtr source2, int combineMode);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr handle);

    [DllImport("user32.dll")]
    private static extern int SetWindowRgn(IntPtr windowHandle, IntPtr regionHandle, bool redraw);

    [DllImport("user32.dll")]
    private static extern bool SetWindowDisplayAffinity(IntPtr windowHandle, uint affinity);
}
