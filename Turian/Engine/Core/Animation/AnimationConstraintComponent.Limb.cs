namespace Turian.Engine.Core;

public abstract partial class AnimationConstraintComponent
{
    // A fully straight limb has no bend direction and snaps, so it stops just short of it.
    const float longestReach = 0.9995f;
    const float smallestLength = 1e-6f;

    /// <summary>Turns a limb's two bones so that its end arrives at a place, or as near as it reaches.</summary>
    /// <param name="upper">The first bone, an upper arm or thigh.</param>
    /// <param name="lower">The second bone, somewhere below the first.</param>
    /// <param name="tip">The end, somewhere below the second.</param>
    /// <param name="goal">Where the end goes, in world space.</param>
    /// <param name="pole">What the joint between the bones points at, or null to keep its side.</param>
    /// <param name="poleWeight">How far it turns towards <paramref name="pole"/>, from 0 to 1.</param>
    /// <param name="bendTowards">The way a limb with no bend starts to, in world space.</param>
    protected void SolveLimb(Node upper, Node lower, Node tip, Vector3 goal, Vector3? pole, float poleWeight,
        Vector3 bendTowards)
    {
        ArgumentNullException.ThrowIfNull(upper);
        ArgumentNullException.ThrowIfNull(lower);
        ArgumentNullException.ThrowIfNull(tip);
        var a = upper.GlobalTransform.Position;
        var b = lower.GlobalTransform.Position;
        var c = tip.GlobalTransform.Position;
        var first = Vector3.Distance(a, b);
        var second = Vector3.Distance(b, c);
        var reach = goal - a;
        if (!(first > smallestLength) || !(second > smallestLength) || !(reach.Length() > smallestLength))
        {
            return;
        }

        var distance = Math.Clamp(reach.Length(), MathF.Abs(first - second) + smallestLength,
            (first + second) * longestReach);

        // Opening the joint about the normal of the limb's plane changes how far the end is.
        var normal = Vector3.Cross(b - a, c - b);
        normal = normal.Length() > 1e-4f * first * second ? normal : StraightNormal(c - a, bendTowards);
        var bend = Angle(b - a, c - b);
        var wanted = MathF.PI - MathF.Acos(Math.Clamp(
            ((first * first) + (second * second) - (distance * distance)) / (2 * first * second), -1, 1));
        Turn(lower, Quaternion.CreateFromAxisAngle(Vector3.Normalize(normal), wanted - bend));
        Turn(upper, Arc(tip.GlobalTransform.Position - a, reach));
        if (pole is { } hint)
        {
            SwingToPole(upper, lower, reach, hint - a, poleWeight);
        }
    }

    // The bend axis of a limb with no bend, across its line and the wanted way.
    static Vector3 StraightNormal(Vector3 line, Vector3 bendTowards)
    {
        var normal = Vector3.Cross(bendTowards, line);
        return normal.Length() > smallestLength
            ? normal
            : Vector3.Cross(MathF.Abs(line.X) < MathF.Abs(line.Y) ? Vector3.UnitX : Vector3.UnitY, line);
    }

    // Swings the whole limb about the line to the goal, which leaves the end in place.
    void SwingToPole(Node upper, Node lower, Vector3 reach, Vector3 pole, float weight)
    {
        var axis = Vector3.Normalize(reach);
        var elbow = Flatten(lower.GlobalTransform.Position - upper.GlobalTransform.Position, axis);
        var side = Flatten(pole, axis);
        if (elbow.Length() > smallestLength && side.Length() > smallestLength)
        {
            var angle = MathF.Atan2(Vector3.Dot(Vector3.Cross(elbow, side), axis), Vector3.Dot(elbow, side));
            Turn(upper, Quaternion.CreateFromAxisAngle(axis, angle * weight));
        }
    }

    static Vector3 Flatten(Vector3 vector, Vector3 axis) => vector - (axis * Vector3.Dot(vector, axis));

    static float Angle(Vector3 from, Vector3 to) =>
        MathF.Atan2(Vector3.Cross(from, to).Length(), Vector3.Dot(from, to));
}
