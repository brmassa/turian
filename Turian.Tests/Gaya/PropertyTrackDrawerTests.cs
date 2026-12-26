namespace Turian.Tests;

/// <summary>Checks the lists a property track's fields are picked from.</summary>
[Collection(SerialTests.Name)]
public sealed class PropertyTrackDrawerTests
{
    static FormField Field(PropertyTrack track, string name) =>
        InspectorForms.Build(track).Sections.SelectMany(static section => section.Fields)
            .Single(field => field.Name == name);

    /// <summary>Component, member and bone each offer their own choices, and picking one writes the track.</summary>
    [Fact]
    public void FieldsOfferTheirChoices()
    {
        var light = TypeRegistry.GetIdOrThrow(typeof(LightComponent));
        var track = new PropertyTrack { ComponentType = light };
        var drawer = new PropertyTrackDrawer(static source => source);
        var bone = Field(track, nameof(PropertyTrack.Bone));
        var member = Field(track, nameof(PropertyTrack.Member));
        var component = Field(track, nameof(PropertyTrack.ComponentType));
        Assert.True(PropertyTrackDrawer.Handles(member));

        var bones = drawer.Choices(bone);
        Assert.Equal("None", bones.Labels[0]);
        Assert.Null(bones.Values[0]);
        Assert.Equal(Enum.GetValues<HumanoidBone>().Length + 1, bones.Values.Length);
        Assert.Contains("Intensity", drawer.Choices(member).Values);
        Assert.Contains(light, drawer.Choices(component).Values.Cast<Guid>());
        Assert.Contains(light, drawer.Choices(component).Values.Cast<Guid>());
        Assert.Empty(drawer.Choices(Field(new PropertyTrack(), nameof(PropertyTrack.Member))).Values);

        var input = Substitute.For<IInputHandler>();
        input.MousePosition.Returns(new Vector2(-1));
        input.GetTypedCharacters().Returns("");
        var gui = new Gui { Input = input };
        using var surface = SKSurface.Create(new SKImageInfo(400, 400));
        var font = Font.FromFamilyName("sans-serif", 14);
        var drawn = false;
        void Draw() => InspectorFormsRenderingTests.Frame(gui, surface, font, current =>
        {
            using (current.Node().Expand().Direction(Axis.Vertical).Enter())
            {
                drawer.Draw(current, member, "member", new FormRenderContext());
                drawn = drawer.DrawValue(current, bone, "bone", new FormRenderContext());
            }
        });

        Draw();
        Draw();
        Assert.True(drawn);
        DropdownPicker.PickAnother(gui, input, "bone/track/button", Draw);
        Assert.NotNull(track.Bone);
    }
}
