namespace Turian.Engine.Core;

/// <summary>Recognises the body parts of a rig from its node names, for the common naming conventions.</summary>
[PublicAPI]
public static partial class HumanoidMapper
{
    static readonly HumanoidBone[] required =
    [
        HumanoidBone.Hips, HumanoidBone.Spine, HumanoidBone.Head,
        HumanoidBone.LeftUpperArm, HumanoidBone.LeftLowerArm, HumanoidBone.LeftHand,
        HumanoidBone.RightUpperArm, HumanoidBone.RightLowerArm, HumanoidBone.RightHand,
        HumanoidBone.LeftUpperLeg, HumanoidBone.LeftLowerLeg, HumanoidBone.LeftFoot,
        HumanoidBone.RightUpperLeg, HumanoidBone.RightLowerLeg, HumanoidBone.RightFoot,
    ];

    static readonly string[] prefixes = ["mixamorig", "def", "bip", "j", "c", "f"];

    /// <summary>Gets the parts a rig needs to be a humanoid.</summary>
    public static IReadOnlyList<HumanoidBone> Required => required;

    /// <summary>Finds the node that plays each <see cref="HumanoidBone"/>.</summary>
    /// <param name="names">The node names.</param>
    /// <param name="parents">Each node's parent index, or -1; a parent precedes its children.</param>
    /// <returns>
    /// The list for <see cref="SkeletonAsset.Humanoid"/>, or an empty one when the rig is not a whole humanoid.
    /// </returns>
    public static List<int> Detect(IReadOnlyList<string> names, IReadOnlyList<int> parents) =>
        Detect(names, parents, []);

    /// <summary>Finds the node that plays each <see cref="HumanoidBone"/>, keeping the parts set by hand.</summary>
    /// <param name="names">The node names.</param>
    /// <param name="parents">Each node's parent index, or -1; a parent precedes its children.</param>
    /// <param name="overrides">The parts set by hand; one naming a node the rig lacks is ignored.</param>
    /// <returns>The same list as <see cref="Detect(IReadOnlyList{string}, IReadOnlyList{int})"/>.</returns>
    public static List<int> Detect(IReadOnlyList<string> names, IReadOnlyList<int> parents,
        IReadOnlyList<HumanoidBoneOverride> overrides)
    {
        var bones = Guess(names, parents, overrides);
        return Missing(bones).Any() ? [] : [.. bones];
    }

    /// <summary>Maps as many parts as the rig allows, whether or not it is a whole humanoid.</summary>
    /// <param name="names">The node names.</param>
    /// <param name="parents">Each node's parent index, or -1; a parent precedes its children.</param>
    /// <param name="overrides">The parts set by hand; one naming a node the rig lacks is ignored.</param>
    /// <returns>The node of each <see cref="HumanoidBone"/>, or -1.</returns>
    public static int[] Guess(IReadOnlyList<string> names, IReadOnlyList<int> parents,
        IReadOnlyList<HumanoidBoneOverride> overrides)
    {
        ArgumentNullException.ThrowIfNull(names);
        ArgumentNullException.ThrowIfNull(parents);
        ArgumentNullException.ThrowIfNull(overrides);
        return new Guesser(names, parents, overrides).Run();
    }

    /// <summary>Gets the required parts that <paramref name="bones"/> leaves without a node.</summary>
    /// <param name="bones">A result of <see cref="Guess"/>.</param>
    /// <returns>The missing parts.</returns>
    public static IEnumerable<HumanoidBone> Missing(IReadOnlyList<int> bones)
    {
        ArgumentNullException.ThrowIfNull(bones);
        return required.Where(bone => bones[(int)bone] < 0);
    }

    static bool Descends(IReadOnlyList<int> parents, int node, int ancestor)
    {
        for (node = parents[node]; node >= 0; node = parents[node])
        {
            if (node == ancestor)
            {
                return true;
            }
        }

        return false;
    }

    static bool IsSpine(string name)
    {
        var stem = name.TrimEnd('0', '1', '2', '3', '4', '5', '6', '7', '8', '9');
        return stem is "spine" or "chest" or "upperchest" or "abdomen" or "torso" or "waist";
    }

    // Splits at separators, capitals and digits, pulls out the side marker and rig prefixes, and joins the rest.
    static (string Name, int Side) Normalize(string name)
    {
        var text = name.AsSpan(name.LastIndexOf(':') + 1);
        var result = new StringBuilder();
        var token = new StringBuilder();
        var side = 0;

        void Flush()
        {
            var word = token.ToString();
            token.Clear();
            if (word is "l" or "left")
            {
                side = -1;
            }
            else if (word is "r" or "right")
            {
                side = 1;
            }
            else if (word.Length > 0 && !(result.Length == 0 && IsPrefix(word)))
            {
                result.Append(char.IsAsciiDigit(word[0]) ? word.TrimStart('0') : word);
            }
        }

        var skipNumber = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (!char.IsLetterOrDigit(c))
            {
                Flush();
                continue;
            }

            if (i > 0 && ((char.IsUpper(c) && (char.IsLower(text[i - 1])
                        || (i + 1 < text.Length && char.IsLower(text[i + 1]))))
                    || char.IsDigit(c) != char.IsDigit(text[i - 1])))
            {
                Flush();
            }

            // The number in "Bip01" belongs to the prefix.
            skipNumber = char.IsDigit(c) && result.Length == 0
                && (skipNumber || (i >= 3 && text[..i].EndsWith("bip", StringComparison.OrdinalIgnoreCase)));
            if (!skipNumber)
            {
                token.Append(char.ToLowerInvariant(c));
            }
        }

        Flush();
        return (result.ToString(), side);
    }

    static bool IsPrefix(string word) => Array.IndexOf(prefixes, word) >= 0;
}
