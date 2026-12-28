using System;
using System.Windows.Media;

namespace Scout.Glass;

/// <summary>One value that goes where it is told with a spring. Told of another place half way, it goes on from where it is and
/// with the speed it had; a WPF animation would stop there first. It only draws while it moves.</summary>
/// <param name="near">Closer than this to the target, in its own unit, it has arrived.</param>
internal sealed class SpringRun(Action<double> pose, double near = 0.0005, Action? arrived = null)
{
    IslandFrameClock clock;
    Spring spring;
    double target, speed;

    internal bool Running { get; private set; }
    internal double At { get; private set; }

    /// <param name="from">Where it is, when it is not already on its way.</param>
    internal void To(double target, Spring spring, double from)
    {
        this.target = target;
        this.spring = spring;
        if (Running)
            return;
        At = from;
        speed = 0;
        Running = true;
        clock.Reset();
        CompositionTarget.Rendering += OnFrame;
        pose(At);
    }

    /// <summary>What it measures was laid out again and this is where it is now. It keeps its speed.</summary>
    internal void Shift(double by) => At += by;

    /// <summary>Leaves it where it is, without telling that it arrived.</summary>
    internal void Stop()
    {
        if (!Running)
            return;
        Running = false;
        CompositionTarget.Rendering -= OnFrame;
    }

    void OnFrame(object? sender, EventArgs e)
    {
        double dt = clock.Advance(e);
        if (dt == 0)
            return;
        Step(dt);
    }

    internal void Step(double dt)
    {
        double at = At;
        LiquidSpring.Step(ref at, ref speed, target, spring, dt);
        bool there = Math.Abs(at - target) < near && Math.Abs(speed) < near * 40;
        At = there ? target : at;
        if (there)
            Stop();
        pose(At);
        if (there)
            arrived?.Invoke();
    }
}
