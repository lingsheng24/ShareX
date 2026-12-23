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

using ShareX.HelpersLib;
using SkiaSharp;
using System;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Bitmap = SkiaSharp.SKBitmap;

namespace ShareX.ScreenCaptureLib
{
    public enum ScrollingCaptureStepResult
    {
        Appended,
        NoChange,
        NotOverlapping,
        Failed
    }

    public readonly record struct ScrollingCaptureStepOutcome(ScrollingCaptureStepResult Result, int AppendedPixels, int ResultHeight);

    /// <summary>
    /// Manual scrolling capture: nothing is scrolled automatically. The overlay reports pointer drags and asks the
    /// manager to advance the target window one notch at a time, merging each settled frame into a tall image.
    /// </summary>
    internal class ScrollingCaptureManager : IDisposable
    {
        private const uint WM_MOUSEWHEEL = 0x020A;
        private const int WheelDelta = 120;

        public ScrollingCaptureOptions Options { get; private set; }
        public Bitmap Result { get; private set; }
        public bool IsCapturing { get; private set; }
        public ScrollingCaptureStatus Status { get; private set; }
        public Rectangle SelectedRectangle => selectedRectangle;
        public WindowInfo SelectedWindow => selectedWindow;

        private Bitmap previousFrame;
        private WindowInfo selectedWindow;
        private Rectangle selectedRectangle;
        private Rectangle captureRectangle;
        private IntPtr scrollTarget;
        private readonly RegionCaptureOptions regionCaptureOptions;

        public ScrollingCaptureManager(ScrollingCaptureOptions options, RegionCaptureOptions regionCaptureOptions = null)
        {
            Options = options;
            this.regionCaptureOptions = regionCaptureOptions;
        }

        public void Dispose()
        {
            CancelManualCapture();
        }

        private void Reset(bool keepResult = false)
        {
            if (previousFrame != null)
            {
                previousFrame.Dispose();
                previousFrame = null;
            }

            if (!keepResult && Result != null)
            {
                Result.Dispose();
                Result = null;
            }
        }

        public async Task<bool> SelectWindowAsync()
        {
            // Window detection must stay on to select a window to scroll, so only the active monitor setting is taken from the user's region capture options.
            RegionCaptureOptions selectionOptions = new RegionCaptureOptions()
            {
                ActiveMonitorMode = regionCaptureOptions != null && regionCaptureOptions.ActiveMonitorMode
            };

            var selection = await RegionCaptureTasks.GetRectangleRegionAsync(selectionOptions);
            if (selection == null)
            {
                return false;
            }

            selectedRectangle = selection.Value.Rectangle;
            selectedWindow = selection.Value.WindowInfo;
            return selectedWindow != null;
        }

        /// <summary>
        /// Prepares a manual capture: activates the target window, resolves which window receives scroll messages and
        /// captures the first frame. It deliberately does not scroll anything.
        /// </summary>
        public async Task<Bitmap> BeginManualCaptureAsync()
        {
            if (IsCapturing || selectedWindow == null || selectedRectangle.IsEmpty)
            {
                return null;
            }

            IsCapturing = true;
            Status = ScrollingCaptureStatus.Failed;
            Reset();

            for (int attempt = 0; attempt < 3; attempt++)
            {
                if (selectedWindow.Activate())
                {
                    break;
                }

                await Task.Delay(120);
            }

            // The deepest window under the centre of the selection usually owns the scrolling surface. DefWindowProc
            // forwards unhandled wheel and key messages to the parent, and StepAsync falls back to the top-level
            // window when this child does not react.
            Point center = new Point(
                selectedRectangle.X + selectedRectangle.Width / 2,
                selectedRectangle.Y + selectedRectangle.Height / 2);
            scrollTarget = WindowFromPoint(center);
            if (scrollTarget == IntPtr.Zero)
            {
                scrollTarget = selectedWindow.Handle;
            }

            // The stitched image covers exactly the region the user outlined: the selection clamped to the target
            // window and the visible screen, so fixed chrome such as title bars and toolbars around the frame is
            // never stitched in.
            Rectangle captureBounds = Rectangle.Intersect(selectedWindow.Rectangle, CaptureHelpers.GetScreenBounds());
            captureRectangle = Rectangle.Intersect(selectedRectangle, captureBounds);
            if (captureRectangle.Width <= 0 || captureRectangle.Height <= 0)
            {
                captureRectangle = Rectangle.Intersect(selectedRectangle, CaptureHelpers.GetScreenBounds());
            }
            if (captureRectangle.Width <= 0 || captureRectangle.Height <= 0)
            {
                captureRectangle = selectedRectangle;
            }

            if (Options.StartDelay > 0)
            {
                await Task.Delay(Math.Min(Options.StartDelay, 800));
            }

            Bitmap initial = await CaptureSettledAsync();

            if (initial == null)
            {
                IsCapturing = false;
                return null;
            }

            Result = initial;
            previousFrame = initial.Copy();
            Status = ScrollingCaptureStatus.Successful;
            return Result;
        }

        /// <summary>
        /// Advances the target by one scroll step and merges the settled frame. <paramref name="scrollDown"/> is
        /// true when the content should move up (dragging the frame upwards reveals what is below).
        /// </summary>
        public async Task<ScrollingCaptureStepOutcome> StepAsync(bool scrollDown)
        {
            if (!IsCapturing || Result == null)
            {
                return new ScrollingCaptureStepOutcome(ScrollingCaptureStepResult.Failed, 0, 0);
            }

            SendScroll(scrollDown);
            Bitmap frame = await CaptureSettledAsync();

            if (frame != null && IsUnchanged(frame) && scrollTarget != selectedWindow.Handle)
            {
                // Some applications only handle wheel/key messages on their top-level frame.
                IntPtr originalTarget = scrollTarget;
                scrollTarget = selectedWindow.Handle;
                SendScroll(scrollDown);
                Bitmap retry = await CaptureSettledAsync();

                if (retry != null && !IsUnchanged(retry))
                {
                    frame.Dispose();
                    frame = retry;
                }
                else
                {
                    retry?.Dispose();
                    scrollTarget = originalTarget;
                }
            }

            if (frame == null)
            {
                return new ScrollingCaptureStepOutcome(ScrollingCaptureStepResult.Failed, 0, Result.Height);
            }

            if (IsUnchanged(frame))
            {
                frame.Dispose();
                return new ScrollingCaptureStepOutcome(ScrollingCaptureStepResult.NoChange, 0, Result.Height);
            }

            Bitmap merged = TryMerge(Result, frame, out int appended);

            if (merged != null)
            {
                Result.Dispose();
                Result = merged;
                Status = ScrollingCaptureStatus.Successful;
                ReplacePreviousFrame(frame);
                return new ScrollingCaptureStepOutcome(ScrollingCaptureStepResult.Appended, appended, Result.Height);
            }

            ReplacePreviousFrame(frame);
            return new ScrollingCaptureStepOutcome(ScrollingCaptureStepResult.NotOverlapping, 0, Result.Height);
        }

        /// <summary>Ends the manual capture and hands the stitched image to the caller.</summary>
        public Bitmap FinishManualCapture()
        {
            if (IsCapturing)
            {
                IsCapturing = false;
                if (previousFrame != null)
                {
                    previousFrame.Dispose();
                    previousFrame = null;
                }

                if (Result != null)
                {
                    Status = ScrollingCaptureStatus.Successful;
                }
            }

            return Result;
        }

        public void CancelManualCapture()
        {
            IsCapturing = false;
            Reset();
            Status = ScrollingCaptureStatus.Failed;
        }

        private void ReplacePreviousFrame(Bitmap frame)
        {
            previousFrame?.Dispose();
            previousFrame = frame;
        }

        private bool IsUnchanged(Bitmap frame)
        {
            return previousFrame != null && frame != null && SkiaImageHelpers.CompareImages(frame, previousFrame);
        }

        /// <summary>
        /// Captures the selection until two consecutive frames are identical (an animation or smooth scroll has
        /// settled), or until the safety timeout is reached.
        /// </summary>
        private async Task<Bitmap> CaptureSettledAsync()
        {
            const int initialDelay = 55;
            const int pollInterval = 45;
            const int maxWait = 900;
            const int requiredStableFrames = 2;

            Screenshot screenshot = new Screenshot() { CaptureCursor = false };
            Bitmap frame = null;
            int stableFrames = 0;
            Stopwatch timer = Stopwatch.StartNew();

            await Task.Delay(initialDelay);

            while (true)
            {
                Bitmap current = screenshot.CaptureRectangle(captureRectangle);

                if (current == null)
                {
                    frame?.Dispose();
                    return null;
                }

                if (frame == null)
                {
                    frame = current;
                }
                else if (SkiaImageHelpers.CompareImages(frame, current))
                {
                    current.Dispose();
                    stableFrames++;

                    if (stableFrames >= requiredStableFrames)
                    {
                        break;
                    }
                }
                else
                {
                    frame.Dispose();
                    frame = current;
                    stableFrames = 0;
                }

                if (timer.ElapsedMilliseconds >= maxWait)
                {
                    break;
                }

                await Task.Delay(pollInterval);
            }

            return frame;
        }

        private void SendScroll(bool scrollDown)
        {
            if (selectedWindow == null)
            {
                return;
            }

            IntPtr target = scrollTarget != IntPtr.Zero ? scrollTarget : selectedWindow.Handle;
            SendMessageTimeoutFlags flags = SendMessageTimeoutFlags.SMTO_ABORTIFHUNG;
            int centerX = selectedRectangle.X + selectedRectangle.Width / 2;
            int centerY = selectedRectangle.Y + selectedRectangle.Height / 2;

            switch (Options.ScrollMethod)
            {
                case ScrollMethod.DownArrow:
                    SendKey(target, (int)VirtualKeyCode.DOWN);
                    break;
                case ScrollMethod.PageDown:
                    SendKey(target, (int)VirtualKeyCode.NEXT);
                    break;
                case ScrollMethod.ScrollMessage:
                    NativeMethods.SendMessageTimeout(target, (int)WindowsMessages.VSCROLL,
                        (int)(scrollDown ? ScrollBarCommands.SB_LINEDOWN : ScrollBarCommands.SB_LINEUP), 0,
                        flags, 250, out _);
                    break;
                default:
                    int delta = scrollDown ? -WheelDelta : WheelDelta;
                    IntPtr wParam = (IntPtr)((delta & 0xFFFF) << 16);
                    IntPtr lParam = (IntPtr)(((centerY & 0xFFFF) << 16) | (centerX & 0xFFFF));
                    IntPtr sr = NativeMethods.SendMessageTimeout(target, WM_MOUSEWHEEL, wParam, lParam, flags, 250, out _);
                    break;
            }
        }

        private void SendKey(IntPtr target, int virtualKey)
        {
            NativeMethods.SendMessageTimeout(target, (int)KeyEvent.WM_KEYDOWN, virtualKey, 0,
                SendMessageTimeoutFlags.SMTO_ABORTIFHUNG, 250, out _);
            NativeMethods.SendMessageTimeout(target, (int)KeyEvent.WM_KEYUP, virtualKey, 0,
                SendMessageTimeoutFlags.SMTO_ABORTIFHUNG, 250, out _);
        }

        /// <summary>
        /// Finds how <paramref name="currentImage"/> overlaps the bottom of <paramref name="result"/> and appends the
        /// new rows. Unlike the old automatic capture this never guesses a match: without a real overlap the frame is
        /// rejected, so scrolling back up (or past unrendered content) cannot corrupt the stitched result.
        /// </summary>
        private unsafe Bitmap TryMerge(Bitmap result, Bitmap currentImage, out int appendedHeight)
        {
            appendedHeight = 0;

            if (currentImage.Width != result.Width || currentImage.Height > result.Height)
            {
                return null;
            }

            int matchCount = 0;
            int matchIndex = 0;
            int matchLimit = Math.Max(1, currentImage.Height / 2);
            int minimumMatch = Math.Min(Math.Max(4, currentImage.Height / 16), matchLimit);

            int ignoreSideOffset = Math.Max(50, currentImage.Width / 20);
            ignoreSideOffset = Math.Min(ignoreSideOffset, currentImage.Width / 3);

            Rectangle rect = new Rectangle(ignoreSideOffset, result.Height - currentImage.Height, currentImage.Width - ignoreSideOffset * 2, currentImage.Height);

            using SkiaPixelBuffer bdResult = new(result, true, PixelAccess.ReadOnly);
            using SkiaPixelBuffer bdCurrentImage = new(currentImage, true, PixelAccess.ReadOnly);
            int stride = result.Width * 4;
            int pixelSize = stride / result.Width;
            IntPtr resultScan0 = (IntPtr)bdResult.Pointer + pixelSize * ignoreSideOffset;
            IntPtr currentImageScan0 = (IntPtr)bdCurrentImage.Pointer + pixelSize * ignoreSideOffset;
            int compareLength = pixelSize * rect.Width;

            int ignoreBottomOffsetMax = currentImage.Height / 3;
            int ignoreBottomOffset = Math.Max(50, currentImage.Height / 10);

            if (Options.AutoIgnoreBottomEdge)
            {
                IntPtr resultScan0Last = resultScan0 + (result.Height - 1) * stride;
                IntPtr currentImageScan0Last = currentImageScan0 + (currentImage.Height - 1) * stride;

                for (int i = 0; i <= ignoreBottomOffsetMax; i++)
                {
                    if (CompareRows(resultScan0Last - i * stride, currentImageScan0Last - i * stride, compareLength) != 0)
                    {
                        ignoreBottomOffset += i;
                        break;
                    }
                }
            }

            ignoreBottomOffset = Math.Min(ignoreBottomOffset, ignoreBottomOffsetMax);

            int rectBottom = rect.Bottom - ignoreBottomOffset - 1;

            for (int currentImageY = currentImage.Height - 1; currentImageY >= 0 && matchCount < matchLimit; currentImageY--)
            {
                int currentMatchCount = 0;

                for (int y = 0; currentImageY - y >= 0 && currentMatchCount < matchLimit; y++)
                {
                    if (CompareRows(resultScan0 + ((rectBottom - y) * stride), currentImageScan0 + ((currentImageY - y) * stride), compareLength) == 0)
                    {
                        currentMatchCount++;
                    }
                    else
                    {
                        break;
                    }
                }

                if (currentMatchCount > matchCount)
                {
                    matchCount = currentMatchCount;
                    matchIndex = currentImageY;
                }
            }

            if (matchCount < minimumMatch)
            {
                return null;
            }

            int matchHeight = currentImage.Height - matchIndex - 1;

            if (matchHeight <= 0)
            {
                return null;
            }

            Bitmap newResult = SkiaImageHelpers.CreateBitmap(result.Width, result.Height - ignoreBottomOffset + matchHeight);

            using (SKCanvas g = new(newResult))
            using (SKPaint paint = new() { BlendMode = SKBlendMode.Src })
            {
                g.DrawBitmap(result, SKRect.Create(0, 0, result.Width, result.Height - ignoreBottomOffset),
                    SKRect.Create(0, 0, result.Width, result.Height - ignoreBottomOffset), paint);
                g.DrawBitmap(currentImage, SKRect.Create(0, matchIndex + 1, currentImage.Width, matchHeight),
                    SKRect.Create(0, result.Height - ignoreBottomOffset, currentImage.Width, matchHeight), paint);
            }

            appendedHeight = Math.Max(0, matchHeight - ignoreBottomOffset);
            return newResult;
        }

        private static unsafe int CompareRows(IntPtr first, IntPtr second, int count)
            => new ReadOnlySpan<byte>(first.ToPointer(), count).SequenceEqual(new ReadOnlySpan<byte>(second.ToPointer(), count)) ? 0 : 1;

        [DllImport("user32.dll")]
        private static extern IntPtr WindowFromPoint(Point point);
    }
}
