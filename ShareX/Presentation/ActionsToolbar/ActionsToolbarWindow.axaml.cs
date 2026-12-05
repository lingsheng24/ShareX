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
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Platform;
using Avalonia.Threading;
using ShareX.AvaloniaUI.Controls;
using ShareX.AvaloniaUI.Theming;
using ShareX.HelpersLib;
using ShareX.Localization;
using System;
using System.Linq;
using DrawingPoint = System.Drawing.Point;

namespace ShareX;

public partial class ActionsToolbarWindow : Window
{
    private bool _positionReady;
    private bool _adjustingPosition;
    private bool _closing;

    // ===== 自定义：贴边自动隐藏状态 =====
    private DispatcherTimer? _autoHideTimer;
    private Point? _expandedPosition;       // 展开时的位置（逻辑像素）
    private bool _autoHideCollapsed;
    private bool _autoHideAnimating;
    private DateTime _lastNearTime;
    private HotkeyEdge _dockEdge = HotkeyEdge.Bottom;
    private const int AutoHideTickMs = 60;

    private enum HotkeyEdge { Top, Bottom, Left, Right }

    public ActionsToolbarWindow()
    {
        InitializeComponent();
        RequestedThemeVariant = ThemeManager.GetCurrentTheme();
        Topmost = ApplicationState.Settings.ActionsToolbarStayTopMost;
        ApplicationState.Settings.ActionsToolbarList ??= [];
        InitAutoHide();

        ToolTip.SetTip(TitleHandle, Strings.ActionsToolbarWindow_Tip);
        ToolTip.SetPlacement(TitleHandle, PlacementMode.Top);
        ToolTip.SetVerticalOffset(TitleHandle, -4);
        ToolTip.SetShowDelay(TitleHandle, 400);
        ToolTip.SetBetweenShowDelay(TitleHandle, 100);
        TitleHandle.ContextMenu = CreateToolbarMenu();
        UpdateTitleCursor();
        RefreshToolbar();

        Opened += OnOpened;
        PositionChanged += OnPositionChanged;
        Closed += (_, _) => _closing = true;
    }

    // ===== 自定义：贴边自动隐藏实现 =====
    private void InitAutoHide()
    {
        if (!ApplicationState.Settings.ActionsToolbarAutoHide)
        {
            return;
        }

        _autoHideTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(AutoHideTickMs)
        };
        _autoHideTimer.Tick += OnAutoHideTick;
        // 延迟到 OnOpened（窗口位置恢复完成）后再 Start，否则会记录到默认位置
    }

    private void SetAutoHideEnabled(bool enabled)
    {
        if (enabled)
        {
            if (_autoHideTimer == null)
            {
                InitAutoHide();
            }
            Screen? screen = Screens.ScreenFromPoint(Position) ?? Screens.Primary;
            double scale = screen?.Scaling ?? 1;
            _expandedPosition = new Point(Position.X / scale, Position.Y / scale);
            if (screen != null)
            {
                _dockEdge = DetermineEdge(screen.WorkingArea, PixelSize.FromSize(ClientSize, scale));
            }
            _lastNearTime = DateTime.Now;
            _autoHideTimer?.Start();
        }
        else
        {
            _autoHideTimer?.Stop();
            // 恢复到展开位置
            if (_autoHideCollapsed && _expandedPosition is Point p)
            {
                Position = PixelPointFromLogical(p);
                ApplicationState.Settings.ActionsToolbarPosition = new DrawingPoint((int)p.X, (int)p.Y);
            }
            _autoHideCollapsed = false;
        }
    }

    private PixelPoint PixelPointFromLogical(Point p)
    {
        Screen? screen = Screens.ScreenFromPoint(Position) ?? Screens.Primary;
        double scale = screen?.Scaling ?? 1;
        return new PixelPoint((int)(p.X * scale), (int)(p.Y * scale));
    }

    private HotkeyEdge DetermineEdge(PixelRect area, PixelSize size)
    {
        // 根据工作栏中心相对屏幕各边的距离，判定停靠边
        int cx = Position.X + size.Width / 2;
        int cy = Position.Y + size.Height / 2;
        int dLeft = cx - area.X;
        int dRight = area.Right - cx;
        int dTop = cy - area.Y;
        int dBottom = area.Bottom - cy;
        int min = Math.Min(Math.Min(dLeft, dRight), Math.Min(dTop, dBottom));
        if (min == dBottom) return HotkeyEdge.Bottom;
        if (min == dTop) return HotkeyEdge.Top;
        if (min == dLeft) return HotkeyEdge.Left;
        return HotkeyEdge.Right;
    }

    private bool CursorNearEdge(PixelRect area)
    {
        DrawingPoint cursor = CaptureHelpers.GetCursorPosition();
        int zone = ApplicationState.Settings.ActionsToolbarAutoHideHotZone;
        double scale = Screens.Primary?.Scaling ?? 1;
        int w = (int)(ClientSize.Width * scale);
        int h = (int)(ClientSize.Height * scale);
        // 以工作栏当前矩形向外扩展 zone 像素作为热区。
        // 不依赖 _dockEdge：收起后 Position 可能位于屏幕外（负坐标），按边分支判定会失效。
        return cursor.X >= Position.X - zone && cursor.X <= Position.X + w + zone
            && cursor.Y >= Position.Y - zone && cursor.Y <= Position.Y + h + zone;
    }

    private PixelPoint GetCollapsedPosition(PixelRect area, PixelSize size)
    {
        int exposed = ApplicationState.Settings.ActionsToolbarAutoHideEdge;
        switch (_dockEdge)
        {
            case HotkeyEdge.Top: return new PixelPoint(Position.X, area.Y - size.Height + exposed);
            case HotkeyEdge.Left: return new PixelPoint(area.X - size.Width + exposed, Position.Y);
            case HotkeyEdge.Right: return new PixelPoint(area.Right - exposed, Position.Y);
            default: return new PixelPoint(Position.X, area.Bottom - exposed);
        }
    }

    private void AnimateTo(PixelPoint target, Action? onDone)
    {
        if (_autoHideAnimating) return;
        _autoHideAnimating = true;
        PixelPoint start = Position;
        const int steps = 8;
        int i = 0;
        DispatcherTimer anim = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        anim.Tick += (_, _) =>
        {
            i++;
            double k = (double)i / steps;
            int x = (int)(start.X + (target.X - start.X) * k);
            int y = (int)(start.Y + (target.Y - start.Y) * k);
            _adjustingPosition = true;
            Position = new PixelPoint(x, y);
            _adjustingPosition = false;
            if (i >= steps)
            {
                anim.Stop();
                _autoHideAnimating = false;
                onDone?.Invoke();
            }
        };
        anim.Start();
    }

    private void OnAutoHideTick(object? sender, EventArgs e)
    {
        if (_closing || !ApplicationState.Settings.ActionsToolbarAutoHide || _autoHideAnimating)
        {
            return;
        }

        Screen? screen = Screens.ScreenFromPoint(Position) ?? Screens.Primary;
        if (screen == null) return;
        PixelRect area = screen.WorkingArea;
        PixelSize size = PixelSize.FromSize(ClientSize, screen.Scaling);

        // 用户手动拖动时重新记录展开位置与停靠边
        if (!_autoHideCollapsed && !_adjustingPosition)
        {
            _expandedPosition = new Point(Position.X / screen.Scaling, Position.Y / screen.Scaling);
            _dockEdge = DetermineEdge(area, size);
        }

        bool near = CursorNearEdge(area);
        if (near)
        {
            _lastNearTime = DateTime.Now;
            if (_autoHideCollapsed && _expandedPosition is Point p)
            {
                PixelPoint target = PixelPointFromLogical(p);
                _autoHideCollapsed = false;
                AnimateTo(target, () => { });
            }
        }
        else if (!_autoHideCollapsed)
        {
            double delay = ApplicationState.Settings.ActionsToolbarAutoHideDelay;
            if ((DateTime.Now - _lastNearTime).TotalMilliseconds >= delay)
            {
                _expandedPosition = new Point(Position.X / screen.Scaling, Position.Y / screen.Scaling);
                PixelPoint collapsed = GetCollapsedPosition(area, size);
                _autoHideCollapsed = true;
                AnimateTo(collapsed, () => { });
            }
        }
    }

    internal void RefreshToolbar()
    {
        while (ToolbarItems.Children.Count > 1)
        {
            ToolbarItems.Children.RemoveAt(1);
        }

        foreach (HotkeyType action in ApplicationState.Settings.ActionsToolbarList)
        {
            if (action == HotkeyType.None)
            {
                ToolbarItems.Children.Add(new Border
                {
                    Width = 1,
                    Height = 22,
                    Margin = new Thickness(3, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    Background = this.FindResource("ShareX.Brush.Border") as Avalonia.Media.IBrush
                });
                continue;
            }

            IconPresenter icon = new()
            {
                Icon = TaskHelpers.FindMenuIcon(action),
                FontSize = 17,
                IsHitTestVisible = false
            };
            // Icons sit on the toolbar surface, so they use the accent icon color and follow accent changes.
            icon.Bind(IconPresenter.ForegroundProperty, icon.GetResourceObservable("ShareX.Brush.Accent.Icon"));

            Button button = new()
            {
                Content = icon,
                Tag = action
            };
            button.Classes.Add("toolbar-action");
            ToolTip.SetTip(button, action.GetLocalizedDescription());
            ToolTip.SetPlacement(button, PlacementMode.Top);
            ToolTip.SetVerticalOffset(button, -4);
            ToolTip.SetShowDelay(button, 400);
            ToolTip.SetBetweenShowDelay(button, 100);
            button.Click += OnActionClick;
            ToolbarItems.Children.Add(button);
        }

        Dispatcher.UIThread.Post(ClampAndSavePosition, DispatcherPriority.Loaded);
    }

    private async void OnActionClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: HotkeyType action })
        {
            return;
        }

        bool restoreTopmost = ApplicationState.Settings.ActionsToolbarStayTopMost;
        if (restoreTopmost)
        {
            Topmost = false;
        }

        try
        {
            await TaskHelpers.ExecuteJob(action);
        }
        finally
        {
            if (!_closing)
            {
                Topmost = ApplicationState.Settings.ActionsToolbarStayTopMost;
            }
        }
    }

    private ContextMenu CreateToolbarMenu()
    {
        ContextMenu menu = new()
        {
            Cursor = new Cursor(StandardCursorType.Arrow)
        };

        MenuItem close = new() { Header = Strings.ActionsToolbarWindow_Close };
        close.Click += (_, _) => Close();
        menu.Items.Add(close);
        menu.Items.Add(new Separator());

        MenuItem lockPosition = new()
        {
            Header = Strings.ActionsToolbarWindow_LockPosition,
            ToggleType = MenuItemToggleType.CheckBox,
            IsChecked = ApplicationState.Settings.ActionsToolbarLockPosition
        };
        lockPosition.Click += (_, _) =>
        {
            ApplicationState.Settings.ActionsToolbarLockPosition = lockPosition.IsChecked;
            UpdateTitleCursor();
            SaveSettings();
        };
        menu.Items.Add(lockPosition);

        MenuItem stayTopmost = new()
        {
            Header = Strings.ActionsToolbarWindow_StayOnTop,
            ToggleType = MenuItemToggleType.CheckBox,
            IsChecked = ApplicationState.Settings.ActionsToolbarStayTopMost
        };
        stayTopmost.Click += (_, _) =>
        {
            ApplicationState.Settings.ActionsToolbarStayTopMost = stayTopmost.IsChecked;
            Topmost = stayTopmost.IsChecked;
            SaveSettings();
        };
        menu.Items.Add(stayTopmost);

        MenuItem autoHide = new()
        {
            Header = "贴边自动隐藏",
            ToggleType = MenuItemToggleType.CheckBox,
            IsChecked = ApplicationState.Settings.ActionsToolbarAutoHide
        };
        autoHide.Click += (_, _) =>
        {
            ApplicationState.Settings.ActionsToolbarAutoHide = autoHide.IsChecked;
            SetAutoHideEnabled(autoHide.IsChecked);
            SaveSettings();
        };
        menu.Items.Add(autoHide);

        MenuItem runAtStartup = new()
        {
            Header = Strings.ActionsToolbarWindow_OpenAtStartup,
            ToggleType = MenuItemToggleType.CheckBox,
            IsChecked = ApplicationState.Settings.ActionsToolbarRunAtStartup
        };
        runAtStartup.Click += (_, _) =>
        {
            ApplicationState.Settings.ActionsToolbarRunAtStartup = runAtStartup.IsChecked;
            SaveSettings();
        };
        menu.Items.Add(runAtStartup);
        menu.Items.Add(new Separator());

        MenuItem edit = new() { Header = Strings.ActionsToolbarWindow_Edit };
        edit.Click += async (_, _) => await ShowEditorAsync();
        menu.Items.Add(edit);

        return menu;
    }

    private async System.Threading.Tasks.Task ShowEditorAsync()
    {
        bool restoreTopmost = ApplicationState.Settings.ActionsToolbarStayTopMost;
        Topmost = false;

        try
        {
            ActionsToolbarEditorWindow editor = new(RefreshToolbar);
            await editor.ShowDialog(this);
        }
        finally
        {
            if (!_closing)
            {
                Topmost = restoreTopmost;
                RefreshToolbar();
            }
        }
    }

    private void OnTitlePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        PointerUpdateKind kind = e.GetCurrentPoint(TitleHandle).Properties.PointerUpdateKind;
        if (kind == PointerUpdateKind.LeftButtonPressed && !ApplicationState.Settings.ActionsToolbarLockPosition)
        {
            BeginMoveDrag(e);
            e.Handled = true;
        }
        else if (kind == PointerUpdateKind.MiddleButtonPressed)
        {
            Close();
            e.Handled = true;
        }
    }

    private void UpdateTitleCursor()
    {
        TitleHandle.Cursor = new Cursor(ApplicationState.Settings.ActionsToolbarLockPosition
            ? StandardCursorType.Arrow
            : StandardCursorType.SizeAll);
    }

    private void OnOpened(object? sender, EventArgs e)
    {
        RestorePosition();
        _positionReady = true;
        ClampAndSavePosition();
        Activate();

        // 位置就绪后再初始化自动隐藏状态并启动定时器，避免竞态
        if (ApplicationState.Settings.ActionsToolbarAutoHide && _autoHideTimer != null)
        {
            Screen? screen = Screens.ScreenFromPoint(Position) ?? Screens.Primary;
            double scale = screen?.Scaling ?? 1;
            _expandedPosition = new Point(Position.X / scale, Position.Y / scale);
            if (screen != null)
            {
                _dockEdge = DetermineEdge(screen.WorkingArea, PixelSize.FromSize(ClientSize, scale));
            }
            _lastNearTime = DateTime.Now;
            _autoHideTimer.Start();
        }
    }

    private void RestorePosition()
    {
        DrawingPoint saved = ApplicationState.Settings.ActionsToolbarPosition;
        if (!saved.IsEmpty)
        {
            PixelPoint point = new(saved.X, saved.Y);
            if (Screens.All.Any(screen => screen.WorkingArea.Contains(point)))
            {
                Position = point;
                return;
            }
        }

        DrawingPoint cursor = CaptureHelpers.GetCursorPosition();
        Screen? screen = Screens.ScreenFromPoint(new PixelPoint(cursor.X, cursor.Y)) ?? Screens.Primary;
        if (screen == null)
        {
            return;
        }

        PixelRect area = screen.WorkingArea;
        PixelSize size = PixelSize.FromSize(ClientSize, screen.Scaling);
        Position = new PixelPoint(area.Right - size.Width, area.Bottom - size.Height);
    }

    private void OnPositionChanged(object? sender, PixelPointEventArgs e)
    {
        if (_positionReady)
        {
            ClampAndSavePosition();
        }
    }

    private void ClampAndSavePosition()
    {
        if (!_positionReady || _adjustingPosition)
        {
            return;
        }

        // 自动隐藏收起时窗口故意露出屏幕边缘，跳过位置钳制
        if (_autoHideCollapsed || _autoHideAnimating)
        {
            return;
        }

        Screen? screen = Screens.ScreenFromPoint(Position) ?? Screens.Primary;
        if (screen == null)
        {
            return;
        }

        PixelRect area = screen.WorkingArea;
        PixelSize size = PixelSize.FromSize(ClientSize, screen.Scaling);
        int maxX = Math.Max(area.X, area.Right - size.Width);
        int maxY = Math.Max(area.Y, area.Bottom - size.Height);
        PixelPoint adjusted = new(
            Math.Clamp(Position.X, area.X, maxX),
            Math.Clamp(Position.Y, area.Y, maxY));

        if (adjusted != Position)
        {
            _adjustingPosition = true;
            Position = adjusted;
            _adjustingPosition = false;
        }

        ApplicationState.Settings.ActionsToolbarPosition = new DrawingPoint(adjusted.X, adjusted.Y);
    }

    private void OnDragEnter(object? sender, DragEventArgs e) => UpdateDragState(e);

    private void OnDragOver(object? sender, DragEventArgs e) => UpdateDragState(e);

    private void UpdateDragState(DragEventArgs e)
    {
        bool supported = e.DataTransfer.TryGetFiles()?.Any() == true ||
            !string.IsNullOrEmpty(e.DataTransfer.TryGetText());
        e.DragEffects = supported ? DragDropEffects.Copy : DragDropEffects.None;
        DropOverlay.IsVisible = supported;
        e.Handled = true;
    }

    private void OnDragLeave(object? sender, DragEventArgs e)
    {
        DropOverlay.IsVisible = false;
        e.Handled = true;
    }

    private void OnDrop(object? sender, DragEventArgs e)
    {
        DropOverlay.IsVisible = false;

        UploadManager.DragDropUpload(e.DataTransfer);
        e.DragEffects = DragDropEffects.Copy;
        e.Handled = true;
    }

    private static void SaveSettings() => SettingManager.SaveApplicationConfigAsync();
}
