namespace Turian.Tests;

/// <summary>Checks that values survive the four floats keys are made of.</summary>
public class PropertyValuesTests
{
    enum Small : byte
    {
        Two = 2,
    }

    enum Medium : short
    {
        Two = 2,
    }

    enum Large : long
    {
        Two = 2,
    }

    static void RoundTrips<T>(T value) where T : struct =>
        Assert.Equal(value, PropertyValues.Unpack<T>(PropertyValues.Pack(value)));

    /// <summary>Every supported kind reads back, enums of any width among them.</summary>
    [Fact]
    public void EveryKindRoundTrips()
    {
        RoundTrips(Small.Two);
        RoundTrips(Medium.Two);
        RoundTrips(Large.Two);
        RoundTrips(DayOfWeek.Friday);
        RoundTrips(2.5f);
        RoundTrips(2.5d);
        RoundTrips(7);
        RoundTrips(true);
        RoundTrips(new Vector2(1, 2));
        RoundTrips(new Vector3(1, 2, 3));
        RoundTrips(new Vector4(1, 2, 3, 4));
        RoundTrips(Quaternion.Identity);
        RoundTrips(Color.White);
    }
}
