using System;
using System.Diagnostics;

namespace MacishWindows;

/// <summary>
/// Decides whether a window that's being dragged is meant for the sidebar. It has to get there, or almost.
/// How fast it's going says nothing, because people also move windows quickly to a spot nearby.
/// Distances are in pixels at 100% scale.
/// </summary>
internal sealed class DropAim
{
    private const double Slack = 20;          // How much further away it lets go again, so it doesn't flicker.
    private const double Retreat = 60;        // Moving back this far means it's not for the sidebar after all.
    private const double DriftingSpeed = 100; // Pixels a second. Slower than this is as good as standing still.
    private const double LeavingSpeed = 300;  // Passing through, such as when coming from the next monitor.
    private const double SmoothingSeconds = 0.04;
    private const double WatchSeconds = 0.08; // Long enough to tell the direction.

    private readonly Stopwatch _clock = new();
    private double _distance, _along, _speed, _speedAlong, _closest, _watched;

    /// <summary>This close to the sidebar counts, when moving toward it.</summary>
    public double Near { get; set; }

    /// <summary>Whether the window would go into the sidebar if it were let go now.</summary>
    public bool IsCaught { get; private set; }

    /// <summary>Forgets the movement so far, such as when the mouse is on another monitor.</summary>
    public void Reset()
    {
        _clock.Reset();
        _speed = _speedAlong = _watched = 0;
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

        if (IsCaught)
        {
            _closest = Math.Min(_closest, distance);
            IsCaught = distance <= Near + Slack && distance <= Math.Max(_closest, 0) + Retreat;
            return;
        }
        _closest = distance;
        bool movingIn = _speed > DriftingSpeed && _speed > Math.Abs(_speedAlong); // And not just past it.
        IsCaught = _watched >= WatchSeconds && (distance <= 0 ? _speed > -LeavingSpeed : distance <= Near && movingIn);
    }
}
