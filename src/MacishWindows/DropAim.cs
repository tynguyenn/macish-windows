using System;
using System.Diagnostics;

namespace MacishWindows;

/// <summary>
/// Decides whether a window that's being dragged is meant for the sidebar. It goes by where the mouse
/// is heading, so the window can shrink before it gets there. Distances are in pixels at 100% scale.
/// </summary>
internal sealed class DropAim
{
    private const double LookAheadSeconds = 0.3; // It counts if the mouse would be there this soon.
    private const double Reach = 350;            // But never from further away from the sidebar than this.
    private const double Near = 80;              // This close, any movement toward it counts.
    private const double HeadingSpeed = 500;     // Pixels a second.
    private const double DriftingSpeed = 100;    // Slower than this is as good as standing still.
    private const double LeavingSpeed = 300;     // Passing through, such as when coming from the next monitor.
    private const double Retreat = 60;           // Moving back this far means it's not for the sidebar after all.
    private const double PauseSeconds = 0.25;    // The same for stopping on the way.
    private const double SmoothingSeconds = 0.04;
    private const double WatchSeconds = 0.08;    // Long enough to tell the direction.

    private readonly Stopwatch _clock = new();
    private double _distance, _along, _speed, _speedAlong, _closest, _paused, _watched;

    /// <summary>Whether the window would go into the sidebar if it were let go now.</summary>
    public bool IsCaught { get; private set; }

    /// <summary>Forgets the movement so far, such as when the mouse is on another monitor.</summary>
    public void Reset()
    {
        _clock.Reset();
        _speed = _speedAlong = _paused = _watched = 0;
        IsCaught = false;
    }

    /// <param name="distance">From the mouse to the sidebar. Zero or less is over it.</param>
    /// <param name="along">Where the mouse is in the other direction.</param>
    public void Update(double distance, double along)
    {
        double seconds = _clock.Elapsed.TotalSeconds;
        if (_clock.IsRunning && seconds > 0)
        {
            double blend = 1 - Math.Exp(-seconds / SmoothingSeconds);
            _speed += ((_distance - distance) / seconds - _speed) * blend;
            _speedAlong += ((along - _along) / seconds - _speedAlong) * blend;
        }
        _clock.Restart();
        _watched += seconds;
        _distance = distance;
        _along = along;

        if (!IsCaught)
        {
            IsCaught = _watched >= WatchSeconds && (distance <= 0 ? _speed > -LeavingSpeed : IsHeadingIn(distance));
            _closest = distance;
            _paused = 0;
            return;
        }
        _closest = Math.Min(_closest, distance);
        _paused = _speed < DriftingSpeed ? _paused + seconds : 0;
        bool turnedBack = distance > Math.Max(_closest, 0) + Retreat;
        if (distance > 0 && (turnedBack || (distance > Near && _paused > PauseSeconds)))
            IsCaught = false;
    }

    private bool IsHeadingIn(double distance)
    {
        if (_speed < Math.Abs(_speedAlong))
            return false; // Mostly moving past it.
        return (distance <= Near && _speed > DriftingSpeed)
            || (distance <= Reach && _speed > HeadingSpeed && distance <= _speed * LookAheadSeconds);
    }
}
