namespace TinyClips.Core.Editing;

/// <summary>Initial body and pointer placement in source-image pixels.</summary>
public readonly record struct CalloutCreationPlacement(RectD Body, PointD Tip, bool HasVisiblePointer)
{
    /// <summary>
    /// Chooses a body near the requested location and a visible pointer where space permits.
    /// The supplied measurement only receives a width: no provisional pointer is needed.
    /// </summary>
    public static bool TryCreate(
        double imageWidth, double imageHeight, PointD requested,
        double outlineWidth, double padding, double cornerRadius, double pointerWidth,
        Func<double, double?> measureHeight, out CalloutCreationPlacement placement,
        CalloutShape shape = CalloutShape.Rectangle, double preferredWidth = 240,
        double maximumWidth = double.PositiveInfinity, bool centerAtRequest = false, double tailLength = 40)
    {
        placement = default;
        if (!double.IsFinite(imageWidth) || !double.IsFinite(imageHeight)
            || !double.IsFinite(requested.X) || !double.IsFinite(requested.Y)
            || !double.IsFinite(outlineWidth) || !double.IsFinite(padding)
            || !double.IsFinite(cornerRadius) || !double.IsFinite(pointerWidth)
            || !double.IsFinite(tailLength) || tailLength < 0
            || outlineWidth < 0 || padding < 0 || cornerRadius < 0 || pointerWidth < 0)
            return false;

        var availableWidth = Math.Min(imageWidth - outlineWidth, maximumWidth);
        var availableHeight = imageHeight - outlineWidth;
        var minimumWidth = (2 * padding + outlineWidth) / CalloutGeometry.TextFactor(shape);
        if (availableHeight <= 0 || availableWidth <= minimumWidth)
            return false;
        var width = Math.Min(Math.Max(preferredWidth, minimumWidth + 1), availableWidth);

        bool TryWidth(double candidateWidth, out CalloutCreationPlacement result)
        {
            var measured = measureHeight(candidateWidth);
            if (measured is { } height && TryPlace(imageWidth, imageHeight, centerAtRequest
                ? new(requested.X - candidateWidth / 2, requested.Y - height / 2) : requested,
                candidateWidth, height, outlineWidth, cornerRadius, pointerWidth, shape, tailLength, out result))
                return true;
            result = default;
            return false;
        }

        if (!TryWidth(width, out placement))
        {
            // Text that overflows the default width may fit in a wider body. Find a fitting
            // width without making the default bubble wider than necessary.
            if (width >= availableWidth || !TryWidth(availableWidth, out placement))
                return false;
            var tooNarrow = width;
            var fits = availableWidth;
            for (var i = 0; i < 10; i++)
            {
                var middle = (tooNarrow + fits) / 2;
                if (TryWidth(middle, out var candidate))
                {
                    fits = middle;
                    placement = candidate;
                }
                else
                {
                    tooNarrow = middle;
                }
            }
            width = fits;
        }
        if (placement.HasVisiblePointer || pointerWidth <= 0)
            return true;

        // If the original body fills the image, a slightly narrower body may still fit the
        // wrapped text and leave room for a side pointer. Try larger gaps first, then smaller
        // ones; keep the original valid body if none of the reflows fit.
        var maxReduction = Math.Min(40, width - minimumWidth);
        for (var reduction = maxReduction; reduction >= 0.001; reduction /= 2)
        {
            var candidateWidth = width - reduction;
            if (candidateWidth <= minimumWidth) continue;
            if (TryWidth(candidateWidth, out var candidate) && candidate.HasVisiblePointer)
            {
                placement = candidate;
                break;
            }
        }

        // A wider body can also make wrapped text shorter, opening space above or below a
        // fully rounded bubble whose side edges cannot accept a pointer.
        if (!placement.HasVisiblePointer)
        {
            for (var increase = 40.0; width < availableWidth; increase *= 2)
            {
                var candidateWidth = Math.Min(availableWidth, width + increase);
                if (TryWidth(candidateWidth, out var candidate) && candidate.HasVisiblePointer)
                {
                    placement = candidate;
                    break;
                }
                if (candidateWidth >= availableWidth) break;
            }
        }
        return true;
    }

    private static bool TryPlace(
        double imageWidth, double imageHeight, PointD requested, double width, double height,
        double outlineWidth, double cornerRadius, double pointerWidth, CalloutShape shape, double tailLength,
        out CalloutCreationPlacement placement)
    {
        placement = default;
        var half = outlineWidth / 2;
        if (!double.IsFinite(height) || height <= 0
            || width > imageWidth - outlineWidth || height > imageHeight - outlineWidth)
            return false;

        var minX = half;
        var minY = half;
        // Full-width/full-height bodies can differ from the inset by roundoff.
        var maxX = Math.Max(minX, imageWidth - half - width);
        var maxY = Math.Max(minY, imageHeight - half - height);
        var x = Math.Clamp(requested.X, minX, maxX);
        var y = Math.Clamp(requested.Y, minY, maxY);
        var initialBody = new RectD(x, y, width, height);
        placement = new(initialBody, initialBody.Center, false);
        if (pointerWidth <= 0) return true;

        CalloutCreationPlacement? best = null;
        var bestMovement = double.PositiveInfinity;
        var bestLength = 0.0;

        void Consider(RectD body, PointD tip, double length)
        {
            // Tips are stored as Vector2 in the editor. Test the actual representable point,
            // nudging inward if a cast rounds the centered outline beyond an image edge.
            var tx = (float)tip.X;
            var ty = (float)tip.Y;
            if (tx < half) tx = MathF.BitIncrement(tx);
            if (ty < half) ty = MathF.BitIncrement(ty);
            if (tx > imageWidth - half) tx = MathF.BitDecrement(tx);
            if (ty > imageHeight - half) ty = MathF.BitDecrement(ty);
            var actualTip = new PointD(tx, ty);
            if (!CalloutGeometry.HasPointer(body, actualTip, cornerRadius, pointerWidth, shape))
                return;
            var visual = CalloutGeometry.VisualBounds(body, actualTip, cornerRadius, pointerWidth, 0, outlineWidth, shape);
            const double tolerance = 0.0000001;
            if (visual.Left < -tolerance || visual.Top < -tolerance
                || visual.Right > imageWidth + tolerance || visual.Bottom > imageHeight + tolerance)
                return;

            var movement = Math.Pow(body.X - x, 2) + Math.Pow(body.Y - y, 2);
            if (movement < bestMovement || (movement == bestMovement && length > bestLength))
            {
                best = new(body, actualTip, true);
                bestMovement = movement;
                bestLength = length;
            }
        }

        var verticalGap = Math.Min(tailLength, maxY - minY);
        if (verticalGap > 0)
        {
            var belowY = Math.Clamp(y, minY, Math.Max(minY, maxY - verticalGap));
            Consider(new RectD(x, belowY, width, height), new PointD(x + width / 2, belowY + height + verticalGap), verticalGap);
            var aboveY = Math.Clamp(y, Math.Min(maxY, minY + verticalGap), maxY);
            Consider(new RectD(x, aboveY, width, height), new PointD(x + width / 2, aboveY - verticalGap), verticalGap);
        }
        var horizontalGap = Math.Min(tailLength, maxX - minX);
        if (horizontalGap > 0)
        {
            var rightX = Math.Clamp(x, minX, Math.Max(minX, maxX - horizontalGap));
            Consider(new RectD(rightX, y, width, height), new PointD(rightX + width + horizontalGap, y + height / 2), horizontalGap);
            var leftX = Math.Clamp(x, Math.Min(maxX, minX + horizontalGap), maxX);
            Consider(new RectD(leftX, y, width, height), new PointD(leftX - horizontalGap, y + height / 2), horizontalGap);
        }
        if (best is { } visible) placement = visible;
        return true;
    }
}
