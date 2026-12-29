using System.IO;
using System.Windows;
using Scout;
using Scout.Glass;

/// <summary>What is sent somewhere else, or closed, before it arrived keeps the speed it had. Nothing of this waits for the screen.</summary>
static class MotionChecks
{
    const double Frame = 1 / 144d;

    internal static void Run(Action<bool, string> check)
    {
        Leaving(check);
        Drifting(check);
        Turning(check);
        Folding(check);
        OneTable(check);
    }

    static void Leaving(Action<bool, string> check)
    {
        check(Spring.Leave(0.6, 1.2, 0) == 0.6 && Spring.Leave(0.6, 1.2, 1) == 0, "motion: what closes half way starts where it was and ends gone");
        double first = (Spring.Leave(0.6, 1.2, 0.001) - 0.6) / 0.001;
        check(Math.Abs(first - 1.2) < 0.01, $"motion: and with the speed it had ({first:F2})");
        check(Enumerable.Range(0, 101).All(i => Spring.Leave(0.3, -4, i / 100d) >= 0), "motion: it never goes past nothing, however fast it was going back");
    }

    static void Drifting(Action<bool, string> check)
    {
        var drift = new Drift();
        drift.Leave(new Vector(200, 0));
        var before = drift.Behind;
        for (int i = 0; i < 8; i++)
        {
            before = drift.Behind;
            drift.Step(Frame, Spring.Shape);
        }
        double pace = drift.Behind.X - before.X, at = drift.Behind.X;
        drift.Leave(new Vector(0, 90));
        check(at is < -5 and > -195 && drift.Behind == new Vector(at, -90), "motion: a new place does not move what is seen");
        double now = drift.Behind.X;
        drift.Step(Frame, Spring.Shape);
        check((drift.Behind.X - now) / pace is > 0.7 and < 1.3, $"motion: and it goes on as fast as it went ({pace:F1}, then {drift.Behind.X - now:F1})");
        for (int i = 0; i < 300 && drift.Moving; i++)
            drift.Step(Frame, Spring.Shape);
        check(!drift.Moving && drift.Behind == default, "motion: it ends exactly in its place");
    }

    static void Turning(Action<bool, string> check)
    {
        var still = new TurnSwing(default);
        check(still.Settled && still.Now == default && still.Around(new(10, 10, 50, 50), 1) == new Rect(10, 10, 50, 50), "motion: a glass that was still turns as always");
        var pace = new Swing(-900, 0, 900, 1500);
        var swing = new TurnSwing(pace);
        check(swing.Now == default, "motion: a glass that turns round does not jump");
        swing.Step(0.001);
        check(Math.Abs(swing.Now.Height / 0.001 - 1500) < 60, $"motion: it leaves with the speed it had ({swing.Now.Height / 0.001:F0})");
        var way = new Rect(100, 100, 300, 300);
        var room = swing.Around(way, 1);
        bool inside = true;
        for (int i = 0; i < 400 && !swing.Settled; i++)
        {
            var off = swing.Now;
            inside &= way.Left + off.X >= room.Left - 0.5 && way.Right + off.X + off.Width <= room.Right + 0.5 && way.Bottom + off.Y + off.Height <= room.Bottom + 0.5;
            swing.Step(Frame);
        }
        check(inside && swing.Settled && swing.Now == default, "motion: its window has room for it, and nothing of that speed is left at the end");
    }

    static void Folding(Action<bool, string> check)
    {
        double Back(double time, double pace) => LiquidMenuMorph.Back(0.5, pace, time, 0.2);
        check(Back(0, 3) == 0.5 && Back(0.2, 3) == 0, "motion: a menu closed half way folds from where it was");
        check(Math.Abs((Back(0.0002, 3) - 0.5) / 0.0002 - 3) < 0.1, "motion: and turns round with the speed it had");
        check(Enumerable.Range(0, 100).All(i => LiquidMenuMorph.Back(1, 0, (i + 1) / 500d, 0.2) <= LiquidMenuMorph.Back(1, 0, i / 500d, 0.2)), "motion: an open one folds without a bounce");
    }

    /// <summary>Durations live in one table. The mascot keeps its own, which nobody asked to change.</summary>
    static void OneTable(Action<bool, string> check)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Scout.slnx")))
            root = root.Parent;
        if (root is null)
            throw new DirectoryNotFoundException("Scout.slnx not found above " + AppContext.BaseDirectory);
        var own = Directory.EnumerateFiles(Path.Combine(root.FullName, "src", "Scout.App"), "*.cs", SearchOption.AllDirectories)
            .Where(file => !file.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar) && Path.GetFileName(file) is not ("Motion.cs" or "MascotView.cs"))
            .SelectMany(file => File.ReadLines(file).Where(line => line.Contains("Animation(") && line.Contains("FromMilliseconds")).Select(_ => Path.GetFileName(file)))
            .Distinct().ToArray();
        check(own.Length == 0, "motion: every animation takes its time from the table" + (own.Length == 0 ? "" : ", but not " + string.Join(", ", own)));
    }
}
