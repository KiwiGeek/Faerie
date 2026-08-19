using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;

namespace Faerie.Terminal.Avalonia;

/// <summary>
/// A ready-made window that hosts a <see cref="TerminalControl"/> filling the client area.
/// F11 (or Alt+Enter) toggles fullscreen. Clicking a location still opens a lightbox.
/// </summary>
public class TerminalWindow : Window
{
    private readonly ImageLightbox _lightbox = new();
    private readonly Border _maximizeHitTarget = new()
    {
        Background = Brushes.Transparent,
        HorizontalAlignment = HorizontalAlignment.Left,
        VerticalAlignment = VerticalAlignment.Top,
        IsHitTestVisible = false,
        IsVisible = false,
        ZIndex = 1,
    };
    private bool _useTuiWindowChrome = true;
    private bool _adjustingSize;   // guards re-entrant Width/Height writes while snapping
    private bool _chromeReady;     // true once the constructor has wired up Terminal (OnPropertyChanged fires during the base ctor, before that)

    public TerminalWindow()
    {
        Background = Brushes.Black;
        Title = "Text Adventure";
        Width = 960;
        Height = 600;
        MinWidth = 480;
        MinHeight = 300;

        Win32Properties.SetNonClientHitTestResult(_maximizeHitTarget, Win32Properties.Win32HitTestValue.MaxButton);

        Terminal = new TerminalControl();
        Grid root = new();
        root.Children.Add(Terminal);
        root.Children.Add(_maximizeHitTarget);
        root.Children.Add(_lightbox);
        Content = root;

        Terminal.WindowControlInvoked += OnWindowControlInvoked;
        Terminal.WindowMoveRequested += OnWindowMoveRequested;
        Terminal.WindowResizeRequested += OnWindowResizeRequested;
        Terminal.CellMetricsChanged += OnCellMetricsChanged;
        Terminal.Resized += UpdateMaximizeHitTarget;
        Terminal.LayoutUpdated += (_, _) => UpdateMaximizeHitTarget();
        Terminal.IllustrationActivated += OnIllustrationActivated;
        _lightbox.Closed += RestoreTerminalFocus;

        ApplyWindowChromeMode();
        _chromeReady = true;
    }

    private void RestoreTerminalFocus()
    {
        // Pointer-close runs inside the overlay's press handler; wait until that event finishes
        // or Avalonia will drop the focus we just set.
        Dispatcher.UIThread.Post(() => Terminal.Focus(), DispatcherPriority.Input);
    }

    private void OnIllustrationActivated(string spec)
    {
        Bitmap? bmp = Terminal.IllustrationBitmap(spec);
        if (bmp is not null)
            _lightbox.Show(bmp);
    }

    private void OnWindowControlInvoked(WindowControlKind kind)
    {
        switch (kind)
        {
            case WindowControlKind.Minimize:
                WindowState = WindowState.Minimized;
                break;
            case WindowControlKind.Maximize:
                WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
                break;
            case WindowControlKind.Close:
                Close();
                break;
        }
    }

    private void OnWindowMoveRequested(PointerPressedEventArgs e) => BeginMoveDrag(e);

    private void OnWindowResizeRequested((WindowEdge Edge, PointerPressedEventArgs Args) request) =>
        BeginResizeDrag(request.Edge, request.Args);

    private void OnCellMetricsChanged()
    {
        SnapToCellGrid();
        UpdateMaximizeHitTarget();
    }

    // ---- cell-snapped sizing (issue #116) + Aero Snap (issue #124) ------------------------

    /// <summary>
    /// Reacts to client-size / window-state changes by snapping the window to a whole number of cells so
    /// the grid meets the window edges with no black border. Skipped when native chrome is used, the
    /// window is maximized/fullscreen (where a centred border is acceptable to preserve font fidelity),
    /// or Windows has Aero-snapped the window to a half/quarter of the work area.
    /// </summary>
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ClientSizeProperty || change.Property == WindowStateProperty)
        {
            SnapToCellGrid();
            UpdateMaximizeHitTarget();
        }
        if (change.Property == TitleProperty && _chromeReady)
            Terminal.WindowTitle = Title;
    }

    private void SnapToCellGrid()
    {
        if (!_chromeReady || _adjustingSize || !_useTuiWindowChrome || WindowState != WindowState.Normal)
            return;
        if (IsOsDocked()) return;

        double cellW = Terminal.CellPixelWidth, cellH = Terminal.CellPixelHeight;
        if (cellW <= 0 || cellH <= 0) return;

        (double w, double h) = WindowCellSnap.Snap(
            ClientSize.Width, ClientSize.Height, cellW, cellH, MinWidth, MinHeight);
        SetClientPixelSize(w, h);
    }

    private bool IsOsDocked()
    {
        Screen? screen = Screens?.ScreenFromWindow(this);
        if (screen is null) return false;

        double scale = DesktopScaling;
        if (scale <= 0) scale = 1;

        PixelPoint pos = Position;
        int width = Math.Max(1, (int)Math.Round(ClientSize.Width * scale));
        int height = Math.Max(1, (int)Math.Round(ClientSize.Height * scale));
        PixelRect work = screen.WorkingArea;
        return WindowOsSnap.IsDocked(
            pos.X, pos.Y, width, height, work.X, work.Y, work.Width, work.Height);
    }

    private void SetClientPixelSize(double width, double height)
    {
        if (Math.Abs(Width - width) < 0.5 && Math.Abs(Height - height) < 0.5) return;

        _adjustingSize = true;
        try
        {
            Width = width;
            Height = height;
        }
        finally
        {
            _adjustingSize = false;
        }
    }

    public TerminalControl Terminal { get; }

    /// <summary>
    /// When true (the default), the native OS title bar and borders are removed and the window
    /// controls (close/minimize/maximize) are drawn inside the TUI on row 0, with platform-appropriate
    /// placement. Set to false to keep the standard native window chrome. Must be set before the
    /// window is opened.
    /// </summary>
    public bool UseTuiWindowChrome
    {
        get => _useTuiWindowChrome;
        set
        {
            if (_useTuiWindowChrome == value) return;
            _useTuiWindowChrome = value;
            ApplyWindowChromeMode();
        }
    }

    private void ApplyWindowChromeMode()
    {
        if (_useTuiWindowChrome)
        {
            // Full decorations keep WS_CAPTION / WS_THICKFRAME / WS_MAXIMIZEBOX so Aero Snap works;
            // extend-client + NoChrome hide the OS caption so the TUI still owns the chrome (#124).
            SystemDecorations = SystemDecorations.Full;
            ExtendClientAreaToDecorationsHint = true;
            ExtendClientAreaChromeHints = ExtendClientAreaChromeHints.NoChrome;
            ExtendClientAreaTitleBarHeightHint = 0;
        }
        else
        {
            SystemDecorations = SystemDecorations.Full;
            ExtendClientAreaToDecorationsHint = false;
            ExtendClientAreaChromeHints = ExtendClientAreaChromeHints.Default;
            ExtendClientAreaTitleBarHeightHint = -1;
        }

        Terminal.ShowWindowControls = _useTuiWindowChrome;
        Terminal.WindowControlPlatform = HostPlatformDetector.Current;
        Terminal.WindowTitle = Title;
        UpdateMaximizeHitTarget();
    }

    private void UpdateMaximizeHitTarget()
    {
        if (_chromeReady
            && _useTuiWindowChrome
            && OperatingSystem.IsWindows()
            && WindowState != WindowState.FullScreen
            && Terminal.TryGetWindowControlBounds(WindowControlKind.Maximize, out Rect bounds))
        {
            if (_maximizeHitTarget.IsVisible
                && Math.Abs(_maximizeHitTarget.Width - bounds.Width) < 0.5
                && Math.Abs(_maximizeHitTarget.Height - bounds.Height) < 0.5
                && Math.Abs(_maximizeHitTarget.Margin.Left - bounds.X) < 0.5
                && Math.Abs(_maximizeHitTarget.Margin.Top - bounds.Y) < 0.5)
                return;

            _maximizeHitTarget.Width = bounds.Width;
            _maximizeHitTarget.Height = bounds.Height;
            _maximizeHitTarget.Margin = new Thickness(bounds.X, bounds.Y, 0, 0);
            _maximizeHitTarget.IsVisible = true;
            _maximizeHitTarget.IsHitTestVisible = true;
            return;
        }

        if (!_maximizeHitTarget.IsVisible && !_maximizeHitTarget.IsHitTestVisible)
            return;

        _maximizeHitTarget.IsVisible = false;
        _maximizeHitTarget.IsHitTestVisible = false;
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        Terminal.Focus();
        UpdateMaximizeHitTarget();
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        Terminal.Shutdown();
        base.OnClosing(e);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (_lightbox.IsOpen && e.Key is Key.Escape or Key.Enter or Key.Space or Key.Back)
        {
            _lightbox.Hide();
            e.Handled = true;
            return;
        }

        bool altEnter = e.Key == Key.Enter && e.KeyModifiers.HasFlag(KeyModifiers.Alt);
        if (e.Key == Key.F11 || altEnter)
        {
            WindowState = WindowState == WindowState.FullScreen ? WindowState.Normal : WindowState.FullScreen;
            e.Handled = true;
            return;
        }

        base.OnKeyDown(e);
    }
}
