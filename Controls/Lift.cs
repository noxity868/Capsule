using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace DynamicIsland.Controls;

/// <summary>Hover grows an element, pressing squeezes it. A short render transform only: no layout, no effects.</summary>
public static class Lift
{
    public static readonly DependencyProperty ScaleProperty =
        DependencyProperty.RegisterAttached("Scale", typeof(double), typeof(Lift), new PropertyMetadata(1.0, OnScale));
    /// <summary>For an icon inside a template: react to the pointer on the whole templated control.</summary>
    public static readonly DependencyProperty FromParentProperty =
        DependencyProperty.RegisterAttached("FromParent", typeof(bool), typeof(Lift), new PropertyMetadata(false));

    public static double GetScale(DependencyObject o) => (double)o.GetValue(ScaleProperty);
    public static void SetScale(DependencyObject o, double value) => o.SetValue(ScaleProperty, value);
    public static bool GetFromParent(DependencyObject o) => (bool)o.GetValue(FromParentProperty);
    public static void SetFromParent(DependencyObject o, bool value) => o.SetValue(FromParentProperty, value);

    private static void OnScale(DependencyObject o, DependencyPropertyChangedEventArgs e)
    {
        if (o is not FrameworkElement element || (double)e.OldValue != 1.0) return;
        element.Loaded += Attach;
    }

    private static void Attach(object sender, RoutedEventArgs e)
    {
        var element = (FrameworkElement)sender;
        element.Loaded -= Attach;
        var source = GetFromParent(element) && element.TemplatedParent is FrameworkElement parent ? parent : element;
        var transform = new ScaleTransform(1, 1);
        element.RenderTransformOrigin = new Point(0.5, 0.5);
        element.RenderTransform = transform;

        void To(double value)
        {
            var animation = new DoubleAnimation(value, TimeSpan.FromMilliseconds(130)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
            Timeline.SetDesiredFrameRate(animation, 60);
            transform.BeginAnimation(ScaleTransform.ScaleXProperty, animation);
            transform.BeginAnimation(ScaleTransform.ScaleYProperty, animation);
        }

        source.MouseEnter += (_, _) => To(GetScale(element));
        source.MouseLeave += (_, _) => To(1);
        source.AddHandler(UIElement.MouseLeftButtonDownEvent, new MouseButtonEventHandler((_, _) => To(0.93)), true);
        source.AddHandler(UIElement.PreviewMouseLeftButtonDownEvent, new MouseButtonEventHandler((_, _) => To(0.93)), true);
        source.AddHandler(UIElement.PreviewMouseLeftButtonUpEvent, new MouseButtonEventHandler((_, _) => To(source.IsMouseOver ? GetScale(element) : 1)), true);
    }
}
