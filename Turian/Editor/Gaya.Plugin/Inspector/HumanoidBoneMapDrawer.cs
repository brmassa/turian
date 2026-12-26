namespace Gaya.Plugin.Turian;

/// <summary>
/// Edits a model's humanoid bone map: one row per body part offering the automatic guess, none, or a node of the
/// imported skeleton, so no name is typed. <paramref name="skeletonOf"/> gives the skeleton of the model owning the
/// drawn settings, or null when there is none.
/// </summary>
sealed class HumanoidBoneMapDrawer(Func<object, SkeletonAsset?> skeletonOf, StudioLocalization text) : IPropertyDrawer
{
    const int firstFingerGroup = 5;

    static readonly HumanoidBone[][] groups =
    [
        [.. Range(HumanoidBone.Hips, HumanoidBone.Head)],
        [.. Range(HumanoidBone.LeftShoulder, HumanoidBone.LeftHand)],
        [.. Range(HumanoidBone.RightShoulder, HumanoidBone.RightHand)],
        [.. Range(HumanoidBone.LeftUpperLeg, HumanoidBone.LeftToes)],
        [.. Range(HumanoidBone.RightUpperLeg, HumanoidBone.RightToes)],
        [.. Range(HumanoidBone.LeftThumb1, HumanoidBone.LeftLittle3)],
        [.. Range(HumanoidBone.RightThumb1, HumanoidBone.RightLittle3)],
    ];

    readonly Dictionary<string, int> frameSelections = new(StringComparer.Ordinal);
    readonly HashSet<int> openFingers = [];
    (SkeletonAsset Skeleton, List<HumanoidBoneOverride> Map, int[] Bones, int[] Automatic)? guessed;

    /// <summary>Whether the field is a model's bone map.</summary>
    public static bool Handles(FormField field) =>
        field.Target is ModelImportSettings && field.Name == nameof(ModelImportSettings.BoneMap);

    /// <inheritdoc />
    public bool DrawValue(Gui gui, FormField field, string id, FormRenderContext context)
    {
        Draw(gui, field, id, context);
        return true;
    }

    /// <inheritdoc />
    public void Draw(Gui gui, FormField field, string id, FormRenderContext context)
    {
        using var column = gui.Node(-1, -1, id).ExpandWidth().Direction(Axis.Vertical).Gap(2f).Enter();
        var theme = ThemeTokens.Current;
        gui.DrawText(text.T("Bone Map"), theme.Text(12), theme.Ink, centerInRect: false);
        var settings = (ModelImportSettings)field.Target;
        if (field.HasMixedValue || skeletonOf(settings) is not { } skeleton)
        {
            gui.DrawText(text.T("Select one imported model with a skeleton to map its bones."), theme.Text(11),
                theme.InkDim, centerInRect: false);
            return;
        }

        var (bones, automatic) = Guess(skeleton, settings.BoneMap);
        var whole = !HumanoidMapper.Missing(bones).Any();
        gui.DrawText(whole
                ? text.T("This model is a whole humanoid.")
                : text.T("Not a humanoid: required body parts are missing."),
            theme.Text(11), whole ? theme.InkDim : theme.Warning, centerInRect: false);
        for (var group = 0; group < groups.Length; group++)
        {
            if (DrawGroup(gui, group, id))
            {
                DrawRows(gui, field, id, skeleton, groups[group], bones, automatic);
            }
        }
    }

    void DrawRows(Gui gui, FormField field, string id, SkeletonAsset skeleton, HumanoidBone[] group, int[] bones,
        int[] automatic)
    {
        var map = ((ModelImportSettings)field.Target).BoneMap;
        foreach (var bone in group)
        {
            var missing = bones[(int)bone] < 0 && HumanoidMapper.Required.Contains(bone);
            var label = missing ? text.T("{0} (missing)", Label(bone)) : Label(bone);
            FormControls.Row(gui, label, $"{id}/{bone}",
                () => DrawChoice(gui, field, $"{id}/{bone}", skeleton, bone, automatic[(int)bone]),
                map.Any(item => item.Bone == bone));
        }
    }

    // Draws a group's title; the finger groups fold, and start folded.
    bool DrawGroup(Gui gui, int group, string id)
    {
        var theme = ThemeTokens.Current;
        var folds = group >= firstFingerGroup;
        var open = !folds || openFingers.Contains(group);
        using (gui.Node(-1, theme.Scale(theme.RowHeight), $"{id}/group{group}").ExpandWidth()
                   .Direction(Axis.Horizontal).Gap(4f).AlignContentY(0.5f).Enter())
        {
            if (folds)
            {
                using (gui.Node(theme.Scale(10f), theme.Scale(theme.RowHeight), $"{id}/group{group}/arrow").Enter())
                {
                    FormControls.FoldArrow(gui, open);
                }

                if (gui.Pass == Pass.Pass2Render && gui.GetInteractable().OnClick() && !openFingers.Remove(group))
                {
                    openFingers.Add(group);
                }
            }

            gui.DrawText(Title(group), theme.Text(11), theme.InkDim, centerInRect: false);
        }

        return open;
    }

    string Title(int group) => group switch
    {
        0 => text.T("Body"),
        1 => text.T("Left arm"),
        2 => text.T("Right arm"),
        3 => text.T("Left leg"),
        4 => text.T("Right leg"),
        5 => text.T("Left fingers"),
        _ => text.T("Right fingers"),
    };

    void DrawChoice(Gui gui, FormField field, string id, SkeletonAsset skeleton, HumanoidBone bone, int automatic)
    {
        var map = ((ModelImportSettings)field.Target).BoneMap;
        var (labels, values) = Choices(skeleton, map, bone, automatic);
        var chosen = map.LastOrDefault(item => item.Bone == bone)?.Node;
        var current = Array.IndexOf(values, chosen);
        var next = gui.Pass == Pass.Pass2Render && frameSelections.TryGetValue(id, out var selection)
            ? selection
            : current;

        var theme = ThemeTokens.Current;
        gui.Dropdown([.. labels], ref next, enabled: !field.IsReadOnly, id: $"{id}/node")
            .ExpandWidth().Height(theme.Scale(theme.RowHeight));
        if (gui.Pass == Pass.Pass1Build)
        {
            frameSelections[id] = next;
            return;
        }

        frameSelections.Remove(id);
        if (next >= 0 && next != current)
        {
            field.SetValue(With(map, bone, values[next]));
        }
    }

    /// <summary>The labels and values a row offers: null is automatic, empty is none, else a node name.</summary>
    internal (string[] Labels, string?[] Values) Choices(
        SkeletonAsset skeleton, List<HumanoidBoneOverride> map, HumanoidBone bone, int automatic)
    {
        var guess = automatic < 0 ? text.T("None") : skeleton.Names[automatic];
        List<string> labels = [text.T("Automatic ({0})", guess), text.T("None"), .. skeleton.Names];
        List<string?> values = [null, string.Empty, .. skeleton.Names];
        // A name the model no longer has stays listed, so the row still shows what is stored.
        if (map.LastOrDefault(item => item.Bone == bone)?.Node is { Length: > 0 } stored && !values.Contains(stored))
        {
            labels.Add(text.T("{0} (missing)", stored));
            values.Add(stored);
        }

        return ([.. labels], [.. values]);
    }

    /// <summary>The map with one part set to <paramref name="node"/>, or left to the guess when it is null.</summary>
    internal static List<HumanoidBoneOverride> With(List<HumanoidBoneOverride> map, HumanoidBone bone, string? node)
    {
        List<HumanoidBoneOverride> result = [.. map.Where(item => item.Bone != bone)];
        if (node is not null)
        {
            result.Add(new HumanoidBoneOverride { Bone = bone, Node = node });
        }

        return [.. result.OrderBy(static item => item.Bone)];
    }

    // The mapping in effect, and what each part would get if it alone were automatic. Redone when the map changes.
    (int[] Bones, int[] Automatic) Guess(SkeletonAsset skeleton, List<HumanoidBoneOverride> map)
    {
        if (guessed is { } known && ReferenceEquals(known.Skeleton, skeleton) && ReferenceEquals(known.Map, map))
        {
            return (known.Bones, known.Automatic);
        }

        var bones = HumanoidMapper.Guess(skeleton.Names, skeleton.Parents, map);
        var automatic = (int[])bones.Clone();
        foreach (var bone in map.Select(static item => item.Bone))
        {
            automatic[(int)bone] =
                HumanoidMapper.Guess(skeleton.Names, skeleton.Parents, With(map, bone, null))[(int)bone];
        }

        guessed = (skeleton, map, bones, automatic);
        return (bones, automatic);
    }

    static IEnumerable<HumanoidBone> Range(HumanoidBone first, HumanoidBone last) =>
        Enumerable.Range((int)first, last - first + 1).Select(static value => (HumanoidBone)value);

    string Label(HumanoidBone bone) => bone switch
    {
        HumanoidBone.Hips => text.T("Hips"),
        HumanoidBone.Spine => text.T("Spine"),
        HumanoidBone.Chest => text.T("Chest"),
        HumanoidBone.UpperChest => text.T("Upper chest"),
        HumanoidBone.Neck => text.T("Neck"),
        HumanoidBone.Head => text.T("Head"),
        >= HumanoidBone.LeftThumb1 => Finger(bone),
        >= HumanoidBone.LeftUpperLeg => Leg(bone),
        _ => Arm(bone),
    };

    string Arm(HumanoidBone bone) => bone switch
    {
        HumanoidBone.LeftShoulder or HumanoidBone.RightShoulder => text.T("Shoulder"),
        HumanoidBone.LeftUpperArm or HumanoidBone.RightUpperArm => text.T("Upper arm"),
        HumanoidBone.LeftLowerArm or HumanoidBone.RightLowerArm => text.T("Lower arm"),
        _ => text.T("Hand"),
    };

    string Leg(HumanoidBone bone) => bone switch
    {
        HumanoidBone.LeftUpperLeg or HumanoidBone.RightUpperLeg => text.T("Upper leg"),
        HumanoidBone.LeftLowerLeg or HumanoidBone.RightLowerLeg => text.T("Lower leg"),
        HumanoidBone.LeftFoot or HumanoidBone.RightFoot => text.T("Foot"),
        _ => text.T("Toes"),
    };

    string Finger(HumanoidBone bone)
    {
        var index = (bone - HumanoidBone.LeftThumb1) % 15;
        var finger = (index / 3) switch
        {
            0 => text.T("Thumb"),
            1 => text.T("Index finger"),
            2 => text.T("Middle finger"),
            3 => text.T("Ring finger"),
            _ => text.T("Little finger"),
        };
        return $"{finger} {(index % 3) + 1}";
    }
}
