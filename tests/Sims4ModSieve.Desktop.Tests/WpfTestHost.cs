using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Sims4ModSieve.Desktop.Tests;

internal static class WpfTestHost
{
    private static readonly SemaphoreSlim Gate = new(1);
    private static readonly Lazy<Task<Dispatcher>> DispatcherTask = new(Start);

    [DllImport("user32.dll")]
    internal static extern bool GetCursorPos(out System.Drawing.Point point);
    [DllImport("user32.dll")]
    internal static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")]
    internal static extern void mouse_event(uint flags, uint dx, uint dy, uint data, UIntPtr extraInfo);

    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(System.Drawing.Point point);
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr window, System.Text.StringBuilder name, int capacity);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    private static readonly TimeSpan WaitLimit = TimeSpan.FromSeconds(5);

    private static string DescribeWindow(IntPtr window)
    {
        var thread = GetWindowThreadProcessId(window, out var process);
        var name = new System.Text.StringBuilder(256);
        GetClassName(window, name, name.Capacity);
        return $"hwnd={window}; class={name}; pid={process}; tid={thread}";
    }

    public static string DescribeForegroundWindow() => DescribeWindow(GetForegroundWindow());

    private static string DescribeTargetWindow(FrameworkElement element, Point target)
    {
        var hit = WindowFromPoint(new System.Drawing.Point((int)target.X, (int)target.Y));
        var expected = (PresentationSource.FromVisual(element) as System.Windows.Interop.HwndSource)?.Handle ?? IntPtr.Zero;
        return $"hit=[{DescribeWindow(hit)}]; expectedHwnd={expected}; foreground=[{DescribeForegroundWindow()}]; testPid={Environment.ProcessId}";
    }

    private static Task<Dispatcher> Start()
    {
        var ready = new TaskCompletionSource<Dispatcher>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                var application = new App(startUserInterface: false) { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                application.InitializeComponent();
                application.Dispatcher.BeginInvoke(() =>
                {
                    foreach (Window window in application.Windows.Cast<Window>().ToArray()) window.Close();
                    ready.SetResult(application.Dispatcher);
                }, DispatcherPriority.ApplicationIdle);
                Dispatcher.Run();
            }
            catch (Exception exception) { ready.TrySetException(exception); }
        }) { IsBackground = true, Name = "WPF test host" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return ready.Task;
    }

    public static Task RunAsync(Action action) => RunAsync(() => { action(); return Task.CompletedTask; });

    public static async Task RunAsync(Func<Task> action)
    {
        await Gate.WaitAsync();
        try
        {
            var dispatcher = await DispatcherTask.Value;
            await dispatcher.InvokeAsync(async () =>
            {
                try { await action(); }
                catch
                {
                    SaveFailure();
                    throw;
                }
                finally
                {
                    foreach (Window window in Application.Current.Windows.Cast<Window>().ToArray()) window.Close();
                }
            }).Task.Unwrap();
        }
        finally { Gate.Release(); }
    }

    public static async Task LayoutAsync(Window window)
    {
        window.UpdateLayout();
        await window.Dispatcher.InvokeAsync(() => window.UpdateLayout(), DispatcherPriority.ApplicationIdle);
    }

    public static void ShowOffScreen(Window window)
    {
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = -10000;
        window.Top = -10000;
        window.ShowActivated = false;
        window.ShowInTaskbar = false;
        window.StateChanged += HideMaximizedWindow;
        window.Show();
        window.UpdateLayout();
    }

    private static void HideMaximizedWindow(object? sender, EventArgs args)
    {
        // 最大化会把屏外窗口移回显示器，透明度避免布局测试遮住桌面。
        var window = (Window)sender!;
        window.Opacity = window.WindowState == WindowState.Maximized ? 0 : 1;
    }

    // 仅真实鼠标输入、键盘焦点或前台激活测试使用；其余窗口用 ShowOffScreen。
    public static void PlaceOnScreen(Window window, double width = 1180, double height = 780, Rect? workArea = null)
    {
        var area = workArea ?? SystemParameters.WorkArea;
        window.StateChanged -= HideMaximizedWindow;
        window.Opacity = 1;
        window.ShowInTaskbar = false;
        window.WindowState = WindowState.Normal;
        var availableWidth = Math.Min(width, area.Width - 32);
        var availableHeight = Math.Min(height, area.Height - 32);
        window.MinWidth = Math.Min(window.MinWidth, availableWidth);
        window.MinHeight = Math.Min(window.MinHeight, availableHeight);
        window.Width = availableWidth;
        window.Height = availableHeight;
        window.Left = area.Left + (area.Width - availableWidth) / 2;
        window.Top = area.Top + (area.Height - availableHeight) / 2;
        window.Topmost = true;
        window.Activate();
        window.UpdateLayout();
        var dpi = VisualTreeHelper.GetDpi(window);
        Console.WriteLine($"Native input window: workArea={area}; bounds={new Rect(window.Left, window.Top, window.Width, window.Height)}; dpi={dpi.PixelsPerInchX}x{dpi.PixelsPerInchY}");
    }

    public static async Task MoveMouseAsync(FrameworkElement element, Point? point = null)
    {
        var target = element.PointToScreen(point ?? new Point(element.ActualWidth / 2, element.ActualHeight / 2));
        GetCursorPos(out var before);
        // 光标原本就在目标点、或窗口移到静止光标下方时，SetCursorPos 到同一点不会产生 WM_MOUSEMOVE，
        // WPF 收不到移动就不会更新 DirectlyOver。先偏移 1 像素再回到目标，确保产生真实移动。
        NudgeCursor(target);
        Assert.IsTrue(SetCursorPos((int)target.X, (int)target.Y), DescribeInput(element, target, before));
        for (var attempt = 0; attempt < 40; attempt++)
        {
            await Task.Delay(25);
            if (attempt is 10 or 20 or 30)
            {
                NudgeCursor(target);
                SetCursorPos((int)target.X, (int)target.Y);
            }
            Mouse.Synchronize();
            if (GetCursorPos(out var actual) && Math.Abs(actual.X - target.X) <= 1 && Math.Abs(actual.Y - target.Y) <= 1
                && IsWithin(Mouse.DirectlyOver as DependencyObject, element)) return;
        }
        Assert.Fail("鼠标定位后未实际命中目标；" + DescribeInput(element, target, before) + "; " + DescribeTargetWindow(element, target));
    }

    private static void NudgeCursor(Point target)
    {
        var x = (int)target.X;
        var y = (int)target.Y;
        SetCursorPos(x > 0 ? x - 1 : x + 1, y);
    }

    public static async Task ClickAsync(FrameworkElement element, Point? point = null)
    {
        await MoveMouseAsync(element, point);
        await LeftClickAsync();
        await Task.Delay(150);
    }

    // 以下几个在光标当前位置发送输入，等 WPF 处理到它才返回；之后留给动画的时间由调用方决定。
    public static Task LeftClickAsync() => SendMouseAsync("左键单击", Mouse.PreviewMouseUpEvent, () =>
    {
        mouse_event(0x0002, 0, 0, 0, UIntPtr.Zero);
        mouse_event(0x0004, 0, 0, 0, UIntPtr.Zero);
    });

    public static Task RightClickAsync() => SendMouseAsync("右键单击", Mouse.PreviewMouseUpEvent, () =>
    {
        mouse_event(0x0008, 0, 0, 0, UIntPtr.Zero);
        mouse_event(0x0010, 0, 0, 0, UIntPtr.Zero);
    });

    public static Task WheelAsync(int delta) => SendMouseAsync("滚轮", Mouse.PreviewMouseWheelEvent,
        () => mouse_event(0x0800, 0, 0, unchecked((uint)delta), UIntPtr.Zero));

    private static async Task SendMouseAsync(string description, RoutedEvent last, Action send)
    {
        // mouse_event 只把输入放进系统队列就返回，界面线程忙时，固定等待可能先于输入到期。
        // 在 PreProcessInput 里记下最后一个事件，续体排在它的处理之后；点击打开模态窗口时也不会卡住。
        var processed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Observe(object sender, PreProcessInputEventArgs args)
        {
            if (args.StagingItem.Input.RoutedEvent == last) processed.TrySetResult();
        }
        var input = InputManager.Current;
        input.PreProcessInput += Observe;
        try
        {
            send();
            await processed.Task.WaitAsync(WaitLimit);
        }
        catch (TimeoutException)
        {
            GetCursorPos(out var actual);
            Assert.Fail($"{description}在 {WaitLimit.TotalSeconds} 秒内没有送达测试窗口；actual={actual}; over={Mouse.DirectlyOver}; capture={Mouse.Captured}; "
                + $"hit=[{DescribeWindow(WindowFromPoint(actual))}]; foreground=[{DescribeForegroundWindow()}]; testPid={Environment.ProcessId}");
        }
        finally { input.PreProcessInput -= Observe; }
    }

    public static async Task WaitForAsync(Func<bool> condition, string description)
    {
        var waited = Stopwatch.StartNew();
        while (!condition())
        {
            if (waited.Elapsed >= WaitLimit)
                Assert.Fail($"等待 {WaitLimit.TotalSeconds} 秒后仍未成立：{description}；over={Mouse.DirectlyOver}; capture={Mouse.Captured}; foreground=[{DescribeForegroundWindow()}]");
            await Task.Delay(20);
        }
    }

    public static async Task BeginDragAsync(Thumb thumb, Point? point = null)
    {
        await MoveMouseAsync(thumb, point);
        mouse_event(0x0002, 0, 0, 0, UIntPtr.Zero);
        for (var attempt = 0; attempt < 40; attempt++)
        {
            await Task.Delay(25);
            if (thumb.IsDragging && IsWithin(Mouse.Captured as DependencyObject, thumb)) return;
        }
        Assert.Fail("拖动开始后滑块未捕获鼠标；" + DescribeInput(thumb, thumb.PointToScreen(new Point())));
    }

    public static void EndDrag() => mouse_event(0x0004, 0, 0, 0, UIntPtr.Zero);

    internal static bool IsWithin(DependencyObject? current, DependencyObject ancestor)
    {
        while (current is not null)
        {
            if (ReferenceEquals(current, ancestor)) return true;
            current = VisualTreeHelper.GetParent(current);
        }
        return false;
    }

    private static string DescribeInput(FrameworkElement element, Point target, System.Drawing.Point? before = null)
    {
        GetCursorPos(out var actual);
        var window = Window.GetWindow(element);
        var dpi = VisualTreeHelper.GetDpi(element);
        return $"workArea={SystemParameters.WorkArea}; dpi={dpi.PixelsPerInchX}x{dpi.PixelsPerInchY}; target={target}; before={(before is { } b ? b.ToString() : "-")}; actual={actual}; element={element.GetType().Name}/{element.Name}; over={Mouse.DirectlyOver}; capture={Mouse.Captured}; active={window?.IsActive}";
    }

    internal static void SavePng(BitmapSource bitmap, string path)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    private static void SaveFailure()
    {
        var output = Environment.GetEnvironmentVariable("SIMS4_WPF_FAILURE_DIR");
        if (string.IsNullOrWhiteSpace(output)) return;
        try
        {
            Directory.CreateDirectory(output);
            foreach (Window window in Application.Current.Windows)
            {
                if (!window.IsVisible || window.Content is not FrameworkElement content) continue;
                window.UpdateLayout();
                Console.WriteLine("WPF failure: " + DescribeInput(window, window.PointToScreen(new Point())));
                var bitmap = new RenderTargetBitmap((int)Math.Ceiling(content.ActualWidth), (int)Math.Ceiling(content.ActualHeight), 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(content);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using var stream = File.Create(Path.Combine(output, $"failure-{DateTime.UtcNow:yyyyMMdd-HHmmss-fffffff}-{window.GetType().Name}.png"));
                encoder.Save(stream);
            }
        }
        catch (Exception exception) { Console.WriteLine("Failed to capture WPF diagnostics: " + exception); }
    }
}
