namespace GameLocker.Services;

/// <summary>A drag stays a drag even if the contact returns to its starting point.</summary>
internal sealed class DockTouchGesture
{
    public bool Active { get; private set; }
    public bool Dragged { get; private set; }
    public int StartX { get; private set; }
    public int StartY { get; private set; }
    private double _thresholdSquared;

    public void Begin(int x, int y, double scale)
    {
        Active = true;
        Dragged = false;
        StartX = x;
        StartY = y;
        var threshold = 12 * scale;
        _thresholdSquared = threshold * threshold;
    }

    public bool Update(int x, int y)
    {
        if (!Active) return false;
        double dx = (double)x - StartX;
        double dy = (double)y - StartY;
        Dragged |= dx * dx + dy * dy >= _thresholdSquared;
        return Dragged;
    }

    public void Cancel() => Active = false;
}
