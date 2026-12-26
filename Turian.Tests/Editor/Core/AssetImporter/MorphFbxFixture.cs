namespace Turian.Tests;

/// <summary>
/// Writes a tiny ASCII FBX: one triangle with blend shapes <c>lift</c> and <c>push</c>, and a take that drives
/// <c>lift</c> from 0 to 100 percent.
/// </summary>
static class MorphFbxFixture
{
    const string Text = """
        ; FBX 7.4.0 project file
        FBXHeaderExtension:  {
            FBXHeaderVersion: 1003
            FBXVersion: 7400
        }
        Objects:  {
            Geometry: 100, "Geometry::Face", "Mesh" {
                Vertices: *9 {
                    a: 0,0,0,1,0,0,0,1,0
                }
                PolygonVertexIndex: *3 {
                    a: 0,1,-3
                }
                GeometryVersion: 124
            }
            Model: 200, "Model::Face", "Mesh" {
                Version: 232
            }
            Deformer: 300, "Deformer::Shapes", "BlendShape" {
                Version: 100
            }
            Deformer: 401, "SubDeformer::push", "BlendShapeChannel" {
                Version: 100
                DeformPercent: 0
                FullWeights: *1 {
                    a: 100
                }
            }
            Deformer: 400, "SubDeformer::lift", "BlendShapeChannel" {
                Version: 100
                DeformPercent: 0
                FullWeights: *1 {
                    a: 100
                }
            }
            Geometry: 501, "Geometry::push", "Shape" {
                Version: 100
                Indexes: *1 {
                    a: 1
                }
                Vertices: *3 {
                    a: 2,0,0
                }
                Normals: *3 {
                    a: 0,0,0
                }
            }
            Geometry: 500, "Geometry::lift", "Shape" {
                Version: 100
                Indexes: *1 {
                    a: 2
                }
                Vertices: *3 {
                    a: 0,0,1
                }
                Normals: *3 {
                    a: 0,0,0
                }
            }
            AnimationStack: 600, "AnimStack::Take", "" {
            }
            AnimationLayer: 700, "AnimLayer::Base", "" {
            }
            AnimationCurveNode: 800, "AnimCurveNode::DeformPercent", "" {
                Properties70:  {
                    P: "d|DeformPercent", "Number", "", "A",0
                }
            }
            AnimationCurve: 900, "AnimCurve::", "" {
                KeyTime: *2 {
                    a: 0,46186158000
                }
                KeyValueFloat: *2 {
                    a: 0,100
                }
                KeyAttrFlags: *1 {
                    a: 24836
                }
                KeyAttrDataFloat: *4 {
                    a: 0,0,0,0
                }
                KeyAttrRefCount: *1 {
                    a: 2
                }
            }
        }
        Connections:  {
            C: "OO",200,0
            C: "OO",100,200
            C: "OO",300,100
            C: "OO",401,300
            C: "OO",400,300
            C: "OO",501,401
            C: "OO",500,400
            C: "OO",700,600
            C: "OO",800,700
            C: "OP",800,400, "DeformPercent"
            C: "OP",900,800, "d|DeformPercent"
        }
        """;

    internal static void Save(string path) => File.WriteAllText(path, Text);

    /// <summary>
    /// Writes the face with normals, UVs, shape normals and a rotation pivot, which makes the importer add helper nodes.
    /// </summary>
    internal static void SavePivotedWithNormals(string path) => File.WriteAllText(path,
        Regex.Replace(Text, @"(Normals: \*3 \{\s+a: )0,0,0", "${1}0,1,0")
        .Replace("GeometryVersion: 124", """
            GeometryVersion: 124
                    LayerElementNormal: 0 {
                        Version: 101
                        Name: ""
                        MappingInformationType: "ByPolygonVertex"
                        ReferenceInformationType: "Direct"
                        Normals: *9 {
                            a: 0,0,1,0,0,1,0,0,1
                        }
                    }
                    LayerElementUV: 0 {
                        Version: 101
                        Name: "UVChannel_1"
                        MappingInformationType: "ByPolygonVertex"
                        ReferenceInformationType: "Direct"
                        UV: *6 {
                            a: 0,0,1,0,0,1
                        }
                    }
                    Layer: 0 {
                        Version: 100
                        LayerElement:  {
                            Type: "LayerElementNormal"
                            TypedIndex: 0
                        }
                        LayerElement:  {
                            Type: "LayerElementUV"
                            TypedIndex: 0
                        }
                    }
            """, StringComparison.Ordinal)
        .Replace("Version: 232", """
            Version: 232
                    Properties70:  {
                        P: "RotationPivot", "Vector3D", "Vector", "",1,0,0
                    }
            """, StringComparison.Ordinal));

    /// <summary>
    /// Writes the face as a quad that is concave at its third corner. Triangulation starts there, so the exporter's
    /// second joining of vertices reorders them.
    /// </summary>
    internal static void SaveConcaveQuad(string path) => File.WriteAllText(path, Text
        .Replace("Vertices: *9 {", "Vertices: *12 {", StringComparison.Ordinal)
        .Replace("a: 0,0,0,1,0,0,0,1,0", "a: 0,0,0,2,0,0,0.5,0.5,0,0,2,0", StringComparison.Ordinal)
        .Replace("PolygonVertexIndex: *3 {", "PolygonVertexIndex: *4 {", StringComparison.Ordinal)
        .Replace("a: 0,1,-3", "a: 0,1,2,-4", StringComparison.Ordinal));
}
