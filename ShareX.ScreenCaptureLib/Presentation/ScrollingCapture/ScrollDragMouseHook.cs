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

using ShareX.HelpersLib;
using System;
using System.ComponentModel;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace ShareX.ScreenCaptureLib;

/// <summary>
/// Pointer state shared between the low-level mouse hook thread and the capture loop. Drag deltas are accumulated
/// with interlocked operations so the hook callback never blocks on the UI thread.
/// </summary>
internal sealed class ScrollDragState
{
    public const int WheelDelta = 120;

    private int _accumulatedDy;
    private int _wheelRemainder;
    private int _lastY;
    private volatile bool _dragging;

    public Rectangle Region { get; set; }
    public bool IsDragging => _dragging;

    public void Begin(int x, int y)
    {
        Interlocked.Exchange(ref _accumulatedDy, 0);
        _lastY = y;
        _dragging = true;
    }

    public void Move(int y)
    {
        int dy = y - _lastY;
        _lastY = y;

        if (dy != 0)
        {
            Interlocked.Add(ref _accumulatedDy, dy);
        }
    }

    public int TakeDelta() => Interlocked.Exchange(ref _accumulatedDy, 0);

    public void AddWheel(int delta)
    {
        if (delta != 0)
        {
            Interlocked.Add(ref _wheelRemainder, delta);
        }
    }

    /// <summary>
    /// Returns the signed number of full wheel notches collected since the last call. Positive means the wheel was
    /// rolled away from the user (scroll towards the top), negative means towards the user (scroll down). Sub-notch
    /// remainders from high-resolution wheels are kept for the next call.
    /// </summary>
    public int TakeWheelNotches()
    {
        int total = Interlocked.Exchange(ref _wheelRemainder, 0);

        if (total == 0)
        {
            return 0;
        }

        int notches = total / WheelDelta;
        int remainder = total - notches * WheelDelta;

        if (remainder != 0)
        {
            Interlocked.Add(ref _wheelRemainder, remainder);
        }

        return notches;
    }

    public void End()
    {
        _dragging = false;
        Interlocked.Exchange(ref _accumulatedDy, 0);
    }
}

/// <summary>
/// Swallows left-button drags that start inside the capture rectangle and reports them as vertical deltas. The
/// capture frame itself stays hollow (its window region excludes the aperture), so the hook is what turns the
/// interior of the frame into a drag surface without painting anything over the captured pixels.
/// </summary>
internal sealed class ScrollDragMouseHook : IDisposable
{
    private const int WM_MOUSEMOVE = 0x0200;
    private const int WM_LBUTTONDOWN = 0x0201;
    private const int WM_LBUTTONUP = 0x0202;
    private const int WM_RBUTTONDOWN = 0x0204;
    private const int WM_RBUTTONUP = 0x0205;
    private const int WM_MOUSEWHEEL = 0x020A;
    private const int WM_MOUSEHWHEEL = 0x020E;

    private readonly HookProc _callback;
    private readonly ScrollDragState _state;
    private readonly Thread _thread;
    private IntPtr _handle;
    private uint _threadId;
    private int _stopRequested;
    private int _disposed;
    private Exception? _failure;

    public Exception? Failure => Volatile.Read(ref _failure);

    public ScrollDragMouseHook(ScrollDragState state)
    {
        _state = state;
        _callback = OnMouseInput;

        TaskCompletionSource initialized = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _thread = new Thread(() => Run(initialized))
        {
            IsBackground = true,
            Name = "ShareX scroll capture drag hook"
        };
        _thread.Start();

        try
        {
            initialized.Task.GetAwaiter().GetResult();
        }
        catch
        {
            _thread.Join();
            throw;
        }
    }

    private void Run(TaskCompletionSource initialized)
    {
        try
        {
            _threadId = GetCurrentThreadId();
            PeekMessage(out _, IntPtr.Zero, 0, 0, 0);
            _handle = SetWindowsHookEx(NativeConstants.WH_MOUSE_LL, _callback, NativeMethods.GetModuleHandle(null), 0);

            if (_handle == IntPtr.Zero)
            {
                throw new Win32Exception(Marshal.GetLastWin32Error());
            }

            initialized.SetResult();

            while (Volatile.Read(ref _stopRequested) == 0)
            {
                int result = GetMessage(out NativeMessage message, IntPtr.Zero, 0, 0);

                if (result == -1)
                {
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                }

                if (result == 0)
                {
                    break;
                }

                TranslateMessage(ref message);
                DispatchMessage(ref message);
            }
        }
        catch (Exception ex)
        {
            Volatile.Write(ref _failure, ex);
            initialized.TrySetException(ex);
        }
        finally
        {
            if (_handle != IntPtr.Zero)
            {
                UnhookWindowsHookEx(_handle);
                _handle = IntPtr.Zero;
            }

            _state.End();
            GC.KeepAlive(_callback);
        }
    }

    private IntPtr OnMouseInput(int code, IntPtr message, IntPtr data)
    {
        if (code >= 0)
        {
            // The POINT is the first field of MSLLHOOKSTRUCT.
            int x = Marshal.ReadInt32(data);
            int y = Marshal.ReadInt32(data, 4);
            int mouseMessage = message.ToInt32();

            if (mouseMessage == WM_MOUSEWHEEL || mouseMessage == WM_MOUSEHWHEEL)
            {
                if (_state.Region.Contains(x, y))
                {
                    if (mouseMessage == WM_MOUSEWHEEL)
                    {
                        // MSLLHOOKSTRUCT.mouseData high word holds the signed wheel delta.
                        int wheelDelta = (short)(Marshal.ReadInt32(data, 8) >> 16);
                        _state.AddWheel(wheelDelta);
                    }

                    // Swallow the wheel inside the aperture so the capture loop owns the scroll and can stitch each frame.
                    return (IntPtr)1;
                }

                return CallNextHookEx(_handle, code, message, data);
            }

            if (!_state.IsDragging)
            {
                if (_state.Region.Contains(x, y))
                {
                    if (mouseMessage == WM_LBUTTONDOWN)
                    {
                        _state.Begin(x, y);
                        return (IntPtr)1;
                    }

                    if (mouseMessage == WM_RBUTTONDOWN || mouseMessage == WM_RBUTTONUP)
                    {
                        // Keep context menus from popping up over the capture area.
                        return (IntPtr)1;
                    }
                }
            }
            else
            {
                if (mouseMessage == WM_MOUSEMOVE)
                {
                    // Moves must reach the system so the pointer keeps moving; only the button events are swallowed.
                    _state.Move(y);
                }
                else if (mouseMessage == WM_LBUTTONUP)
                {
                    _state.End();
                    return (IntPtr)1;
                }
            }
        }

        return CallNextHookEx(_handle, code, message, data);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        Volatile.Write(ref _stopRequested, 1);

        if (_threadId != 0)
        {
            PostThreadMessage(_threadId, 0x0012, IntPtr.Zero, IntPtr.Zero); // WM_QUIT
        }

        if (Thread.CurrentThread != _thread)
        {
            _thread.Join();
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, HookProc callback, IntPtr module, uint threadId);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWindowsHookEx(IntPtr handle);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr handle, int code, IntPtr message, IntPtr data);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeMessage
    {
        public IntPtr Window;
        public uint Message;
        public IntPtr WParam;
        public IntPtr LParam;
        public uint Time;
        public POINT Position;
        public uint Private;
    }

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int GetMessage(out NativeMessage message, IntPtr window, uint min, uint max);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PeekMessage(out NativeMessage message, IntPtr window, uint min, uint max, uint remove);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostThreadMessage(uint threadId, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TranslateMessage(ref NativeMessage message);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr DispatchMessage(ref NativeMessage message);
}
