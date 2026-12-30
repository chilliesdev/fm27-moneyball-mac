namespace AdvancedInvertedWingBack;

// Coordinates are metres in the attacking direction. The preview needs room
// for the role badge and player name. During play only the passing lane matters.
public static class HalfSpace
{
    public static double Progression(double goal, double pivot, double ball) =>
        Math.Min(goal - 23, Math.Max(Math.Max(8, pivot + 10), ball + 6));

    public static Point Separate(Point desired, double width, double length, double pivot,
        ReadOnlySpan<Point> teammates, bool preview, bool final, double limit = double.PositiveInfinity)
    {
        double dx = preview ? width * .16 : 4;
        double dy = preview ? length * .06 : 5;
        if (Clearance(desired, teammates, dx, dy) >= 1) return desired;

        // The nearest free point is on the edge of a teammate's exclusion
        // rectangle or on the desired axis. Intersect those edges with the
        // half-space. At most 21 x 21 candidates for an XI, no allocations.
        double top = Math.Min(limit, length / 2 - (final ? (preview ? 11.5 : 16.5) : 20));
        double bottom = preview ? (final ? length / 6 : 4) : Math.Min(top, Math.Max(pivot + 4, desired.Depth - 14));
        Point best = desired;
        double bestCost = double.PositiveInfinity;
        for (int i = -1; i < teammates.Length * 2; i++)
        {
            double x = i < 0 ? desired.Across : Edge(teammates[i / 2].Across, dx, i);
            double lateral = x * Math.Sign(desired.Across);
            if (lateral <= width * .10 || lateral >= width * .30) continue;
            for (int j = -1; j < teammates.Length * 2; j++)
            {
                double y = j < 0 ? desired.Depth : Edge(teammates[j / 2].Depth, dy, j);
                if (y < bottom || y > top) continue;
                double cost = Math.Abs(y - desired.Depth) + Math.Abs(x - desired.Across);
                if (y < desired.Depth) cost += 1;
                // Only fall behind an advanced pivot or enter the box in a
                // packed preview when no normal stagger remains.
                if (y < pivot + 4) cost += 30;
                if (y > length / 2 - 16.5) cost += 20;
                if (cost >= bestCost) continue;
                var candidate = new Point(x, y);
                double clearance = Clearance(candidate, teammates, dx, dy);
                if (clearance < 1) cost += 100 + 1000 * (1 - clearance);
                if (cost >= bestCost) continue;
                best = candidate;
                bestCost = cost;
            }
        }
        return best;
    }

    // Small margin for FM's conversion back to single precision.
    private static double Edge(double coordinate, double radius, int index) =>
        coordinate + (index % 2 == 0 ? 1 : -1) * (radius + .001);

    private static double Clearance(Point target, ReadOnlySpan<Point> teammates, double dx, double dy)
    {
        double nearest = 1;
        foreach (var p in teammates)
        {
            double x = Math.Abs(p.Across - target.Across);
            double y = Math.Abs(p.Depth - target.Depth);
            if (x < dx && y < dy) nearest = Math.Min(nearest, Math.Max(x / dx, y / dy));
        }
        return nearest;
    }
}
