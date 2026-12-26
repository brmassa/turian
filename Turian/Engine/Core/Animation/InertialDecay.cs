namespace Turian.Engine.Core;

/// <summary>
/// A distance that decays to zero within a time, starting at the speed it had, without passing zero. The curve is a
/// quintic whose value, speed and acceleration all end at zero.
/// </summary>
readonly struct InertialDecay
{
    const float smallest = 1e-6f;

    readonly float offset;
    readonly float velocity;
    readonly float acceleration;
    readonly float cubic;
    readonly float quartic;
    readonly float quintic;
    readonly float duration;

    /// <summary>Fits the curve.</summary>
    /// <param name="offset">The distance at the start; either sign.</param>
    /// <param name="velocity">Its change per second at the start.</param>
    /// <param name="duration">The longest it may take, in seconds; a fast approach arrives sooner.</param>
    public InertialDecay(float offset, float velocity, float duration)
    {
        var sign = offset < 0 ? -1f : 1f;
        var x = offset * sign;
        if (!(x > smallest) || !(duration > smallest) || !float.IsFinite(x))
        {
            return;
        }

        // Moving away would overshoot, so only an approach is carried over.
        var v = float.IsFinite(velocity) ? Math.Min(velocity * sign, 0) : 0;
        var t = v < 0 ? Math.Min(duration, -5 * x / v) : duration;
        var t2 = t * t;
        var a = Math.Max(((-8 * v * t) - (20 * x)) / t2, 0);
        this.offset = offset;
        this.velocity = v * sign;
        acceleration = a * sign;
        cubic = -((3 * a * t2) + (12 * v * t) + (20 * x)) / (2 * t2 * t) * sign;
        quartic = ((3 * a * t2) + (16 * v * t) + (30 * x)) / (2 * t2 * t2) * sign;
        quintic = -((a * t2) + (6 * v * t) + (12 * x)) / (2 * t2 * t2 * t) * sign;
        this.duration = t;
    }

    /// <summary>Gets the distance left after some seconds.</summary>
    /// <param name="t">Seconds since the start.</param>
    public float At(float t) => t >= duration
        ? 0
        : offset + (t * (velocity + (t * ((acceleration / 2) + (t * (cubic + (t * (quartic + (t * quintic)))))))));
}
