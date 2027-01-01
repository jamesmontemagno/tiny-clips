namespace TinyClips.Core.Editing;

/// <summary>Unequal circular puffs, spaced by distance along a rounded superellipse.
/// Coordinates and clockwise sweeps follow shared/screenshot/fixtures/callout/cloud.json.</summary>
internal static class ThoughtCloudGeometry
{
    private const int Samples = 720;
    private static readonly PointD[] Unit = Enumerable.Range(0, Samples + 1).Select(i =>
    {
        var (s, c) = Math.SinCos(Math.Tau * (i % Samples) / Samples);
        static double Axis(double v) => Math.CopySign(Math.Pow(Math.Abs(v), 2d / 3), v);
        return new PointD(Axis(c), Axis(s));
    }).ToArray();

    public static CalloutPath Build(RectD body)
    {
        ReadOnlySpan<double> cycle = [1.22, .82, 1.06, .88, 1.26, .76, 1, .84, 1.16, .94, .80, 1.20, .90, 1.10, .78, 1.02];
        var m = Math.Min(body.Width, body.Height) / 2;
        var depth = .2 * m;
        var ax = body.Width / 2 - depth;
        var ay = body.Height / 2 - depth;
        var center = body.Center;
        Span<double> lengths = stackalloc double[Samples + 1];
        lengths[0] = 0;
        for (var i = 1; i <= Samples; i++)
            lengths[i] = lengths[i - 1] + double.Hypot(ax * (Unit[i].X - Unit[i - 1].X), ay * (Unit[i].Y - Unit[i - 1].Y));
        var perimeter = lengths[^1];
        var count = Math.Clamp((int)Math.Floor(perimeter / (.62 * m) + .5), 10, 18);
        var total = 0d;
        for (var i = 0; i < count; i++) total += cycle[i % cycle.Length];
        Span<PointD> valleys = stackalloc PointD[count];
        var distance = .35 * cycle[0] / total * perimeter;
        var j = 0;
        for (var i = 0; i < count; i++)
        {
            while (j < Samples - 1 && lengths[j + 1] <= distance) j++;
            var f = (distance - lengths[j]) / (lengths[j + 1] - lengths[j]);
            valleys[i] = new(center.X + ax * (Unit[j].X + (Unit[j + 1].X - Unit[j].X) * f),
                center.Y + ay * (Unit[j].Y + (Unit[j + 1].Y - Unit[j].Y) * f));
            distance += cycle[i % cycle.Length] / total * perimeter;
        }
        var arcs = new CalloutPathSegment[count];
        for (var i = 0; i < count; i++)
        {
            var a = valleys[i];
            var b = valleys[(i + 1) % count];
            var dx = b.X - a.X;
            var dy = b.Y - a.Y;
            var chord = double.Hypot(dx, dy);
            var sagitta = Math.Min(depth, .4 * chord);
            var r = (chord * chord / 4 + sagitta * sagitta) / (2 * sagitta);
            var mid = new PointD((a.X + b.X) / 2, (a.Y + b.Y) / 2);
            var nx = dy / chord;
            var ny = -dx / chord;
            if (nx * (mid.X - center.X) + ny * (mid.Y - center.Y) < 0) (nx, ny) = (-nx, -ny);
            var o = new PointD(mid.X - nx * (r - sagitta), mid.Y - ny * (r - sagitta));
            arcs[i] = new(b, Arc: new(o, r, r, Math.Atan2(a.Y - o.Y, a.X - o.X), 2 * Math.Asin(Math.Min(1, chord / (2 * r)))));
        }
        return new(valleys[0], arcs);
    }
}
