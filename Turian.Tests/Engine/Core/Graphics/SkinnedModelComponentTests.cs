namespace Turian.Tests;

/// <summary>The CPU side of skinning: asset round trips, joint matrices and posed bounds.</summary>
[Collection(SerialTests.Name)]
public sealed class SkinnedModelComponentTests
{
    /// <summary>Matrices, bounds and rest transforms survive the serializer.</summary>
    [Fact]
    public void SkinAndSkeletonDataRoundTrip()
    {
        using var rig = new SkinnedModelRig();
        var matrix = Matrix4x4.CreateRotationY(0.5f) * Matrix4x4.CreateTranslation(1f, 2f, 3f);
        var bounds = new Bounds(new(-1f, -2f, -3f), new(1f, 2f, 3f));
        var rest = new Transform
        {
            Position = new(1f, 2f, 3f),
            Orientation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 1f),
            Scale = new(2f),
        };
        var skin = rig.Register(new SkinAsset
        {
            Id = Guid.NewGuid(),
            Joints = [3],
            InverseBinds = [matrix],
            JointBounds = [bounds],
        });
        var skeleton = rig.Register(new SkeletonAsset { Id = Guid.NewGuid(), Names = ["n"], Parents = [-1], Rest = [rest] });

        var loaded = SkinAsset.Resolve(rig.Database, skin)!;
        Assert.Equal([3], loaded.Joints);
        Assert.Equal(matrix, Assert.Single(loaded.InverseBinds));
        Assert.Equal(bounds, Assert.Single(loaded.JointBounds));
        Assert.Equal(rest, Assert.Single(SkeletonAsset.Resolve(rig.Database, skeleton)!.Rest));
    }

    /// <summary>At rest every joint matrix is the identity; a moved joint moves its matrix and the bounds.</summary>
    [Fact]
    public void JointMatricesAndBoundsFollowTheNodes()
    {
        using var rig = new SkinnedModelRig();
        var component = rig.AddStrip(new Node(), null, new Vector3(3f, 0f, 0f), 2f);
        Assert.True(component.TryBind());
        Assert.Equal(2, component.JointCount);
        var matrices = new Matrix4x4[2];

        component.WriteJointMatrices(matrices);
        Assert.All(matrices, static matrix => AssertClose(Matrix4x4.Identity, matrix));

        SkinnedModelRig.Joint(component, 1).Rotation = new Vector3(0f, 0f, 90f);
        component.WriteJointMatrices(matrices);
        var tip = Vector3.Transform(new Vector3(0.5f, 0f, 0f), matrices[1]);
        Assert.Equal(0f, tip.X, 1e-4f);
        Assert.Equal(0.5f, MathF.Abs(tip.Y), 1e-4f);
        var bounds = component.ComputePosedBounds();
        Assert.Equal(-0.5f, bounds.Min.X, 1e-4f);
        Assert.Equal(SkinnedModelRig.HalfHeight, bounds.Max.X, 1e-4f);
        Assert.Equal(0.5f, MathF.Max(bounds.Max.Y, -bounds.Min.Y), 1e-4f);
    }

    /// <summary>A destroyed joint node is unbound: its vertices stay in the bind pose.</summary>
    [Fact]
    public void DestroyedJointFallsBackToTheBindPose()
    {
        using var rig = new SkinnedModelRig();
        var component = rig.AddStrip(new Node(), null, Vector3.Zero);
        var joint = SkinnedModelRig.Joint(component, 1);
        joint.Position = new Vector3(0f, 1f, 0f);
        var matrices = new Matrix4x4[2];
        Assert.True(component.TryBind());
        component.WriteJointMatrices(matrices);
        Assert.Equal(1f, matrices[1].Translation.Y, 1e-4f);

        joint.DestroyImmediate();
        Assert.True(component.TryBind());
        component.WriteJointMatrices(matrices);

        Assert.Equal(Matrix4x4.Identity, matrices[1]);
        Assert.Equal(0.5f, component.ComputePosedBounds().Max.X, 1e-4f);
    }

    /// <summary>Without a set root, joints are found under the nearest animator, else under the top node.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void JointsAreFoundFromTheDefaultRoot(bool animated)
    {
        using var rig = new SkinnedModelRig();
        var component = rig.AddStrip(new Node(), null, Vector3.Zero);
        var holder = component.SkeletonRoot!;
        component.SkeletonRoot = null;
        if (animated)
        {
            holder.AddComponent(new AnimatorComponent());
        }
        else
        {
            holder.Parent = null;
        }

        Assert.True(component.TryBind());
        var matrices = new Matrix4x4[2];
        SkinnedModelRigJoint(holder).Position = new Vector3(0f, 1f, 0f);
        component.WriteJointMatrices(matrices);

        Assert.Equal(1f, matrices[1].Translation.Y, 1e-4f);
    }

    static Node SkinnedModelRigJoint(Node holder) => holder.Children[0].Children[0];

    /// <summary>A component without an asset database stays unbound.</summary>
    [Fact]
    public void WithoutAssetsNothingBinds()
    {
        var component = new SkinnedModelComponent { Skin = new AssetReference<SkinAsset>(Guid.NewGuid()) };
        new Node { Name = "loose" }.AddComponent(component);

        Assert.False(component.TryBind());
        Assert.Equal(0, component.JointCount);
    }

    /// <summary>The C# layout the skinning shader reads as raw words.</summary>
    [Fact]
    public void SkinVertexIsSixWords() => Assert.Equal(24, Unsafe.SizeOf<SkinVertex>());

    static void AssertClose(Matrix4x4 expected, Matrix4x4 actual)
    {
        for (var row = 0; row < 4; row++)
        {
            for (var column = 0; column < 4; column++)
            {
                Assert.Equal(expected[row, column], actual[row, column], 1e-5f);
            }
        }
    }
}
