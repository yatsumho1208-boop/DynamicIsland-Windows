using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace DynamicIsland.App.Controls;

/// <summary>
/// Attached behavior providing buttery-smooth 60–144 fps press-anywhere-and-drag scrubbing
/// that works reliably on WS_EX_NOACTIVATE overlays (where WPF CaptureMouse drops when another
/// window holds focus). Polls cursor position and left-button state via CompositionTarget.Rendering
/// strictly while a drag is active (0% idle CPU).
/// </summary>
public static class SmoothSliderBehavior
{
    private const int VK_LBUTTON = 0x01;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    private static Slider? _activeSlider;
    private static bool _renderingSubscribed;

    public static bool IsAnyDragging => _activeSlider is not null;
    public static event Action<bool>? DragStateChanged;

    public static readonly DependencyProperty EnableSmoothDragProperty =
        DependencyProperty.RegisterAttached(
            "EnableSmoothDrag",
            typeof(bool),
            typeof(SmoothSliderBehavior),
            new PropertyMetadata(false, OnEnableSmoothDragChanged));

    public static readonly DependencyProperty IsDraggingProperty =
        DependencyProperty.RegisterAttached(
            "IsDragging",
            typeof(bool),
            typeof(SmoothSliderBehavior),
            new PropertyMetadata(false));

    public static readonly RoutedEvent DragStartedEvent =
        EventManager.RegisterRoutedEvent(
            "DragStarted",
            RoutingStrategy.Bubble,
            typeof(RoutedEventHandler),
            typeof(SmoothSliderBehavior));

    public static readonly RoutedEvent DragCompletedEvent =
        EventManager.RegisterRoutedEvent(
            "DragCompleted",
            RoutingStrategy.Bubble,
            typeof(RoutedEventHandler),
            typeof(SmoothSliderBehavior));

    public static bool GetEnableSmoothDrag(DependencyObject obj) => (bool)obj.GetValue(EnableSmoothDragProperty);
    public static void SetEnableSmoothDrag(DependencyObject obj, bool value) => obj.SetValue(EnableSmoothDragProperty, value);

    public static bool GetIsDragging(DependencyObject obj) => (bool)obj.GetValue(IsDraggingProperty);
    private static void SetIsDragging(DependencyObject obj, bool value) => obj.SetValue(IsDraggingProperty, value);

    public static void AddDragStartedHandler(DependencyObject d, RoutedEventHandler handler)
    {
        if (d is UIElement el) el.AddHandler(DragStartedEvent, handler);
    }

    public static void RemoveDragStartedHandler(DependencyObject d, RoutedEventHandler handler)
    {
        if (d is UIElement el) el.RemoveHandler(DragStartedEvent, handler);
    }

    public static void AddDragCompletedHandler(DependencyObject d, RoutedEventHandler handler)
    {
        if (d is UIElement el) el.AddHandler(DragCompletedEvent, handler);
    }

    public static void RemoveDragCompletedHandler(DependencyObject d, RoutedEventHandler handler)
    {
        if (d is UIElement el) el.RemoveHandler(DragCompletedEvent, handler);
    }

    private static readonly MouseButtonEventHandler MouseDownHandler = OnPreviewMouseLeftButtonDown;

    private static void OnEnableSmoothDragChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not Slider slider) return;

        if ((bool)e.NewValue)
        {
            // handledEventsToo: true guarantees Slider's built-in class handler never blocks our smooth drag.
            slider.AddHandler(UIElement.PreviewMouseLeftButtonDownEvent, MouseDownHandler, handledEventsToo: true);
            slider.PreviewMouseWheel += OnPreviewMouseWheel;
            slider.Unloaded += OnUnloaded;
        }
        else
        {
            slider.RemoveHandler(UIElement.PreviewMouseLeftButtonDownEvent, MouseDownHandler);
            slider.PreviewMouseWheel -= OnPreviewMouseWheel;
            slider.Unloaded -= OnUnloaded;
            if (ReferenceEquals(_activeSlider, slider))
                EndActiveDrag();
        }
    }

    private static void OnPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Slider slider || !slider.IsEnabled) return;

        // End any stale previous drag before starting a fresh one.
        if (_activeSlider is not null)
            EndActiveDrag();

        e.Handled = true;
        _activeSlider = slider;
        SetIsDragging(slider, true);
        DragStateChanged?.Invoke(true);

        // Notify DragStarted BEFORE updating Value so listeners enter dragging mode immediately.
        slider.RaiseEvent(new RoutedEventArgs(DragStartedEvent, slider));
        UpdateValueFromLocalX(slider, e.GetPosition(slider).X);

        SubscribeRendering();
    }

    private static void OnRendering(object? sender, EventArgs e)
    {
        var slider = _activeSlider;
        if (slider is null || !slider.IsVisible || !slider.IsLoaded)
        {
            EndActiveDrag();
            return;
        }

        UpdateValueFromScreenCursor(slider);

        // High bit set (0x8000) means physical left mouse button is still held down.
        var isDown = (GetAsyncKeyState(VK_LBUTTON) & 0x8000) != 0;
        if (!isDown)
        {
            EndActiveDrag();
        }
    }

    private static void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (ReferenceEquals(_activeSlider, sender))
            EndActiveDrag();
    }

    private static void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (sender is not Slider slider || !slider.IsEnabled) return;

        var range = slider.Maximum - slider.Minimum;
        if (range <= 0) return;

        // Smooth 3% step on wide scrubbers (0..1000), 5% step on volume/brightness (0..100)
        var stepFraction = range >= 500 ? 0.03 : 0.05;
        var direction = e.Delta > 0 ? 1.0 : -1.0;
        slider.Value = Math.Clamp(slider.Value + direction * range * stepFraction, slider.Minimum, slider.Maximum);
        slider.RaiseEvent(new RoutedEventArgs(DragCompletedEvent, slider));
        e.Handled = true;
    }

    private static void EndActiveDrag()
    {
        UnsubscribeRendering();

        var slider = _activeSlider;
        _activeSlider = null;
        if (slider is null) return;

        SetIsDragging(slider, false);
        DragStateChanged?.Invoke(false);
        slider.RaiseEvent(new RoutedEventArgs(DragCompletedEvent, slider));
    }

    private static void SubscribeRendering()
    {
        if (_renderingSubscribed) return;
        _renderingSubscribed = true;
        CompositionTarget.Rendering += OnRendering;
    }

    private static void UnsubscribeRendering()
    {
        if (!_renderingSubscribed) return;
        _renderingSubscribed = false;
        CompositionTarget.Rendering -= OnRendering;
    }

    private static void UpdateValueFromScreenCursor(Slider slider)
    {
        try
        {
            if (!GetCursorPos(out var pt)) return;
            var local = slider.PointFromScreen(new Point(pt.X, pt.Y));
            UpdateValueFromLocalX(slider, local.X);
        }
        catch
        {
            // PresentationSource can briefly disappear during window hide/close.
        }
    }

    private static void UpdateValueFromLocalX(Slider slider, double localX)
    {
        var width = slider.ActualWidth;
        var range = slider.Maximum - slider.Minimum;
        if (width <= 0 || range <= 0) return;

        const double edgePad = 6.0;
        var usable = Math.Max(1.0, width - edgePad * 2.0);
        var ratio = Math.Clamp((localX - edgePad) / usable, 0.0, 1.0);
        var next = slider.Minimum + ratio * range;

        if (Math.Abs(slider.Value - next) > range * 0.0005)
            slider.Value = next;
    }
}
