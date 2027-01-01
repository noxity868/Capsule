using System.Diagnostics;
using System.Windows;
using System.Windows.Media;

namespace DynamicIsland.Controls;

/// <summary>
/// Damped harmonic springs for the pill's width and height, driven by the render loop only while they move.
/// A change of size also gives the pill a small liquid squash and stretch that settles with the spring.
/// </summary>
public sealed class SpringDriver
{
    private sealed class Axis
    {
        public double Value, Velocity, Target, Stiffness, Damping;
        public bool Active;
        public bool Settled => Math.Abs(Value - Target) < 0.35 && Math.Abs(Velocity) < 8;
    }

    private readonly FrameworkElement _element;
    private readonly Axis _w = new(), _h = new();
    private readonly ScaleTransform _squash = new(1, 1);
    private readonly Stopwatch _clock = new();
    private bool _running, _squashed;

    public SpringDriver(FrameworkElement element)
    {
        _element = element;
        element.RenderTransformOrigin = new Point(0.5, 0.5);
        element.RenderTransform = _squash;
    }

    /// <param name="bouncy">Pill morphs overshoot a little; opening and closing the panel settle softly.</param>
    public void To(DependencyProperty property, double target, bool bouncy)
    {
        var axis = property == FrameworkElement.WidthProperty ? _w : _h;
        double current = (double)_element.GetValue(property);
        _element.BeginAnimation(property, null);
        if (double.IsNaN(current)) current = target;
        if (!axis.Active) { axis.Value = current; axis.Velocity = 0; }
        axis.Target = target;
        // zeta ~0.72 bouncy, ~1.0 critically damped (silky organic open/close)
        axis.Stiffness = bouncy ? 340 : 520;
        axis.Damping = bouncy ? 27 : 46;
        axis.Active = true;
        if (Math.Abs(axis.Value - target) < 0.15 && Math.Abs(axis.Velocity) < 0.15) { Finish(axis, property); return; }
        Start();
    }

    private void Start()
    {
        if (_running) return;
        _running = true;
        _clock.Restart();
        CompositionTarget.Rendering += OnFrame;
    }

    private void Stop()
    {
        if (!_running) return;
        _running = false;
        CompositionTarget.Rendering -= OnFrame;
        _clock.Stop();
    }

    private void Finish(Axis axis, DependencyProperty property)
    {
        axis.Value = axis.Target;
        axis.Velocity = 0;
        axis.Active = false;
        _element.SetValue(property, axis.Target);
    }

    private bool StepAxis(Axis axis, DependencyProperty property, double dt)
    {
        if (!axis.Active) return false;
        Step(axis, dt);
        if (axis.Settled) { Finish(axis, property); return false; }
        _element.SetValue(property, Math.Max(1, axis.Value));
        return true;
    }

    private static void Step(Axis axis, double dt)
    {
        // Semi-implicit Euler in small slices keeps stiff springs stable after a hitch.
        for (double left = dt; left > 0; left -= 1.0 / 240)
        {
            double h = Math.Min(left, 1.0 / 240);
            axis.Velocity += (-axis.Stiffness * (axis.Value - axis.Target) - axis.Damping * axis.Velocity) * h;
            axis.Value += axis.Velocity * h;
        }
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        double dt = Math.Min(_clock.Elapsed.TotalSeconds, 0.25);
        _clock.Restart();
        if (dt <= 0) return;
        bool moving = StepAxis(_w, FrameworkElement.WidthProperty, dt);
        moving |= StepAxis(_h, FrameworkElement.HeightProperty, dt);

        // Stretch along the direction that moves faster, squash the other way; capped so text stays readable.
        double sx = _w.Active ? Math.Clamp(_w.Velocity / 9000, -0.035, 0.035) : 0;
        double sy = _h.Active ? Math.Clamp(_h.Velocity / 6000, -0.035, 0.035) : 0;
        double x = 1 + sx - sy * 0.6, y = 1 + sy - sx * 0.6;
        if (moving && (Math.Abs(x - 1) > 0.002 || Math.Abs(y - 1) > 0.002))
        {
            _squash.ScaleX = x;
            _squash.ScaleY = y;
            _squashed = true;
        }
        else if (_squashed)
        {
            _squash.ScaleX = _squash.ScaleY = 1;
            _squashed = false;
        }
        if (!moving) Stop();
    }
}
