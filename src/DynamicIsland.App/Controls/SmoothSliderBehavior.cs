using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace DynamicIsland.App.Controls;

/// <summary>
/// Attached behavior providing buttery-smooth press-anywhere-and-drag scrubbing,
/// full mouse capture (even when the cursor drifts vertically off the bar),
/// wheel nudging, and global active-drag tracking so overlays never collapse mid-drag.
/// </summary>
public static class SmoothSliderBehavior
{
    private static int _activeDragCount;

    public static bool IsAnyDragging => Volatile.Read(ref _activeDragCount) > 0;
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

    private static void OnEnableSmoothDragChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not Slider slider) return;

        if ((bool)e.NewValue)
        {
            slider.PreviewMouseLeftButtonDown += OnPreviewMouseLeftButtonDown;
            slider.PreviewMouseMove += OnPreviewMouseMove;
            slider.PreviewMouseLeftButtonUp += OnPreviewMouseLeftButtonUp;
            slider.LostMouseCapture += OnLostMouseCapture;
            slider.PreviewMouseWheel += OnPreviewMouseWheel;
            slider.Unloaded += OnUnloaded;
        }
        else
        {
            slider.PreviewMouseLeftButtonDown -= OnPreviewMouseLeftButtonDown;
            slider.PreviewMouseMove -= OnPreviewMouseMove;
            slider.PreviewMouseLeftButtonUp -= OnPreviewMouseLeftButtonUp;
            slider.LostMouseCapture -= OnLostMouseCapture;
            slider.PreviewMouseWheel -= OnPreviewMouseWheel;
            slider.Unloaded -= OnUnloaded;
            EndDrag(slider);
        }
    }

    private static readonly Dictionary<Slider, Window> HookedWindows = [];

    private static void OnPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Slider slider || !slider.IsEnabled) return;

        e.Handled = true;

        // If an earlier capture drop left IsDragging stuck true, reset it cleanly before starting a fresh drag.
        if (GetIsDragging(slider) && !slider.IsMouseCaptured && !HookedWindows.ContainsKey(slider))
        {
            EndDrag(slider, releaseCapture: false);
        }

        if (!GetIsDragging(slider))
        {
            SetIsDragging(slider, true);

            var count = Interlocked.Increment(ref _activeDragCount);
            if (count == 1)
                DragStateChanged?.Invoke(true);

            // Raise DragStarted BEFORE moving Value so listeners (e.g. SeekSlider) enter dragging state first.
            slider.RaiseEvent(new RoutedEventArgs(DragStartedEvent, slider));

            slider.CaptureMouse();

            // Safety net for WS_EX_NOACTIVATE windows: also track release/move on host Window while dragging.
            var win = Window.GetWindow(slider);
            if (win is not null && !HookedWindows.ContainsKey(slider))
            {
                HookedWindows[slider] = win;
                win.PreviewMouseMove += OnWindowPreviewMouseMove;
                win.PreviewMouseLeftButtonUp += OnWindowPreviewMouseLeftButtonUp;
            }
        }

        UpdateValueFromPointer(slider, e.GetPosition(slider).X);
    }

    private static void OnWindowPreviewMouseMove(object sender, MouseEventArgs e)
    {
        foreach (var kv in HookedWindows.ToList())
        {
            var slider = kv.Key;
            if (!GetIsDragging(slider)) continue;

            if (e.LeftButton != MouseButtonState.Pressed)
            {
                EndDrag(slider);
                continue;
            }

            UpdateValueFromPointer(slider, e.GetPosition(slider).X);
        }
    }

    private static void OnWindowPreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        foreach (var kv in HookedWindows.ToList())
        {
            var slider = kv.Key;
            if (!GetIsDragging(slider)) continue;

            UpdateValueFromPointer(slider, e.GetPosition(slider).X);
            EndDrag(slider);
        }
    }

    private static void OnPreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (sender is not Slider slider || !GetIsDragging(slider)) return;

        if (e.LeftButton != MouseButtonState.Pressed)
        {
            EndDrag(slider);
            return;
        }

        UpdateValueFromPointer(slider, e.GetPosition(slider).X);
        e.Handled = true;
    }

    private static void OnPreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Slider slider || !GetIsDragging(slider)) return;

        UpdateValueFromPointer(slider, e.GetPosition(slider).X);
        EndDrag(slider);
        e.Handled = true;
    }

    private static void OnLostMouseCapture(object sender, MouseEventArgs e)
    {
        if (sender is Slider slider && GetIsDragging(slider))
        {
            if (Mouse.LeftButton != MouseButtonState.Pressed || !HookedWindows.ContainsKey(slider))
                EndDrag(slider, releaseCapture: false);
        }
    }

    private static void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (sender is Slider slider && GetIsDragging(slider))
        {
            EndDrag(slider);
        }
    }

    private static void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (sender is not Slider slider || !slider.IsEnabled) return;

        var range = slider.Maximum - slider.Minimum;
        if (range <= 0) return;

        // Smooth 3% step on wide scrubbers (0..1000), 5% step on volume/brightness (0..100)
        var stepFraction = range >= 500 ? 0.03 : 0.05;
        var direction = e.Delta > 0 ? 1.0 : -1.0;
        var next = Math.Clamp(slider.Value + direction * range * stepFraction, slider.Minimum, slider.Maximum);
        slider.Value = next;

        // Fire drag completed hook so SeekSlider commits wheel scrubs cleanly too.
        slider.RaiseEvent(new RoutedEventArgs(DragCompletedEvent, slider));
        e.Handled = true;
    }

    private static void EndDrag(Slider slider, bool releaseCapture = true)
    {
        if (!GetIsDragging(slider)) return;

        SetIsDragging(slider, false);

        if (HookedWindows.Remove(slider, out var win))
        {
            win.PreviewMouseMove -= OnWindowPreviewMouseMove;
            win.PreviewMouseLeftButtonUp -= OnWindowPreviewMouseLeftButtonUp;
        }

        if (releaseCapture && slider.IsMouseCaptured)
            slider.ReleaseMouseCapture();

        var count = Interlocked.Decrement(ref _activeDragCount);
        if (count < 0)
        {
            Interlocked.Exchange(ref _activeDragCount, 0);
            count = 0;
        }

        if (count == 0)
            DragStateChanged?.Invoke(false);

        slider.RaiseEvent(new RoutedEventArgs(DragCompletedEvent, slider));
    }

    private static void UpdateValueFromPointer(Slider slider, double x)
    {
        var width = slider.ActualWidth;
        var range = slider.Maximum - slider.Minimum;
        if (width <= 0 || range <= 0) return;

        // Account for half thumb width so 0% and 100% map precisely to the thumb centers.
        const double edgePad = 6.0;
        var usable = Math.Max(1.0, width - edgePad * 2.0);
        var ratio = Math.Clamp((x - edgePad) / usable, 0.0, 1.0);
        slider.Value = slider.Minimum + ratio * range;
    }
}
