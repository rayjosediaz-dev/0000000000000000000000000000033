using System.Numerics;
using UABEAvalonia.BoneEditor;
using UABEAvalonia.Studio;
using System.Text;
using System.Text.Json;
using System.Buffers.Binary;

int passed = 0;
var original = new BonePose(new Vector3(1, 2, 3), Quaternion.Identity, new Vector3(2, 3, 4));

void Require(bool condition, string message)
{
    if (!condition) throw new Exception(message);
    passed++;
}
BonePose Preview(string input, BonePose? from = null)
{
    if (!BoneCommands.TryPreview(input, from ?? original, out var next, out var reason))
        throw new Exception($"Expected valid instruction: {input}. {reason}");
    return next;
}
void Reject(string input, BonePose? from = null)
{
    var pose = from ?? original;
    Require(!BoneCommands.TryPreview(input, pose, out var result, out _), $"Should reject: {input}");
    Require(result == pose, $"Invalid instruction altered state: {input}");
}

var moved = Preview("mueve en el eje Y 0,2 unidades");
Require(Math.Abs(moved.Position.Y - 2.2f) < 1e-6 && moved.Position.X == 1 && moved.Position.Z == 3, "relative move");
Require(moved.Rotation == original.Rotation && moved.Scale == original.Scale, "move preserves rotation/scale");
Require(Preview("desplaza x -0.5").Position == new Vector3(.5f,2,3), "signed move");
Require(Preview("Fija la posición X a 1,5").Position == new Vector3(1.5f,2,3), "absolute position");
Require(Preview("pon posición z = 0").Position == new Vector3(1,2,0), "set via equals");
Require(Preview("mueve x 2", moved).Position == new Vector3(3,2.2f,3), "use current, not baseline");

var turned = Preview("gira alrededor del eje Z 90 grados");
Require(Vector3.Distance(Vector3.Transform(Vector3.UnitX, turned.Rotation), Vector3.UnitY) < 1e-5, "degrees to quaternion");
Require(turned.Position == original.Position && turned.Scale == original.Scale, "rotation preserves other fields");
Require(Math.Abs(turned.Rotation.LengthSquared() - 1f) < 1e-5, "normalized rotation");
Require(Preview("rota z 360 grados", turned) == turned, "full revolution no change");
var sequential = Preview("gira X 90 grados", turned);
Require(Vector3.Distance(Vector3.Transform(Vector3.UnitY, sequential.Rotation), Vector3.UnitZ) < 1e-5, "rotation about own axis");

Require(Preview("escala uniformemente por 1,2").Scale == original.Scale * 1.2f, "uniform factor");
Require(Preview("multiplica la escala X por 0.5").Scale == new Vector3(1,3,4), "axis factor");
Require(Preview("fija la escala Z a 1").Scale == new Vector3(2,3,1), "absolute scale axis");
Require(Preview("fija la escala todos los ejes a 2").Scale == new Vector3(2), "absolute uniform scale");
Require(original == new BonePose(new Vector3(1,2,3),Quaternion.Identity,new Vector3(2,3,4)), "original remains immutable");

Reject("");
Reject("mueve 2");
Reject("gira 5 grados");
Reject("escala x 0");
Reject("escala y -3");
Reject("mueve x 2 y z 4");
Reject("mueve x 2; escala y 1.2");
Reject("mueve x 1,2,3");
Reject("mueve x NaN");
Reject("mueve x 99999999999999999999999999999999999999999999999");
Reject("gira x 45", original with { Rotation = new Quaternion(0,0,0,0) });
Reject("escala x 2", original with { Scale = new Vector3(float.MaxValue,1,1) });
Require(Preview("mueve x 0") == original, "no-op");

Require(BoneCommands.TryPreviewSeries("mueve x 2; escala uniformemente por 2", original, out var compound, out _)
    && compound.Position.X == 3 && compound.Scale == original.Scale * 2, "compound commands");
Require(!BoneCommands.TryPreviewSeries("mueve x 2; texto inválido", original, out var rejected, out _)
    && rejected == original, "compound preview is atomic");

var points = new[] { new Vector3(0,0,1), new Vector3(1,0,1), new Vector3(0,1,1) };
var faces = new[] { 0,1,2 };
using var obj = new MemoryStream();
MeshExport.Obj(points,faces,obj);
string objText = Encoding.UTF8.GetString(obj.ToArray());
Require(objText.Contains("v 0 0 -1") && objText.Contains("f 1 3 2"), "OBJ coordinate conversion / winding");
using var gltf = new MemoryStream();
MeshExport.Gltf(points,faces,gltf);
gltf.Position=0;
using var document = JsonDocument.Parse(gltf);
var json = document.RootElement;
Require(json.GetProperty("asset").GetProperty("version").GetString()=="2.0", "glTF version");
var rawBuffer = json.GetProperty("buffers")[0];
Require(rawBuffer.GetProperty("byteLength").GetInt32()==48, "glTF buffer length");
byte[] binary = Convert.FromBase64String(rawBuffer.GetProperty("uri").GetString()!.Split(',')[1]);
Require(binary.Length==48 && BinaryPrimitives.ReadInt32LittleEndian(binary.AsSpan(40,4))==2, "glTF triangle winding");
Require(BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(binary.AsSpan(8,4)))==-1, "glTF right-handed coordinates");
try { MeshExport.Obj(points,new[]{0,1,3},new MemoryStream()); throw new Exception("Expected rejected index."); }
catch (InvalidDataException) { passed++; }
// Synthetic rig (not copied from a game or user resource).
var rigRoot = new BonePose(Vector3.Zero, Quaternion.Identity, Vector3.One);
var rigChild = rigRoot with { Position = new Vector3(2, 0, 0) };
var rigGrandchild = rigRoot with { Position = new Vector3(0, 1, 0) };
var syntheticRig = new[]
{
    new UmaJoint(0, 100, 0, "DemoRoot", rigRoot),
    new UmaJoint(1, 200, 100, "DemoJointA", rigChild),
    new UmaJoint(2, 300, 200, "DemoJointB", rigGrandchild)
};
var originalPositions = UmaHierarchy.Positions(syntheticRig);
Require(originalPositions[100] == Vector3.Zero, "UMA external parent treated as root");
Require(originalPositions[200] == new Vector3(2,0,0), "UMA child position");
Require(originalPositions[300] == new Vector3(2,1,0), "UMA nested position");
var proposedPositions = UmaHierarchy.Positions(syntheticRig,
    new Dictionary<int, BonePose> { [100] = rigRoot with { Position = new Vector3(1,0,0) } });
Require(proposedPositions[300] == new Vector3(3,1,0), "UMA parent preview propagates");
Require(UmaHierarchy.Positions(syntheticRig)[300] == originalPositions[300], "UMA preview does not mutate rig");
var turnedRoot = rigRoot with { Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2) };
var turnedPositions = UmaHierarchy.Positions(syntheticRig, new Dictionary<int, BonePose> { [100] = turnedRoot });
Require(Vector3.Distance(turnedPositions[200], new Vector3(0,2,0)) < 1e-5f, "UMA rotation hierarchy");
try { UmaHierarchy.Positions(new[] { syntheticRig[0] with { ParentHash = 200 }, syntheticRig[1] }); throw new Exception("Expected cycle rejection."); }
catch (InvalidDataException) { passed++; }
try { UmaHierarchy.Positions(new[] { syntheticRig[0] with { Pose = rigRoot with { Rotation = default } } }); throw new Exception("Expected quaternion rejection."); }
catch (InvalidDataException) { passed++; }
try { UmaHierarchy.Positions(new[] { syntheticRig[0], syntheticRig[0] }); throw new Exception("Expected duplicate hash rejection."); }
catch (ArgumentException) { passed++; }

// Parent changes on a completely fabricated rig.
var reparented = UmaHierarchy.WithParents(syntheticRig, new Dictionary<int, int> { [300] = 100 });
Require(reparented[2].ParentHash == 100 && syntheticRig[2].ParentHash == 200, "UMA reparent is detached");
Require(UmaHierarchy.Positions(reparented)[300] == new Vector3(0,1,0), "reparent affects world pose");
Require(reparented[2].Pose == syntheticRig[2].Pose, "reparent preserves local pose");
try { UmaHierarchy.WithParents(syntheticRig, new Dictionary<int, int> { [200] = 999 }); throw new Exception("Expected foreign parent rejection."); }
catch (InvalidDataException) { passed++; }
try { UmaHierarchy.WithParents(syntheticRig, new Dictionary<int, int> { [200] = 200 }); throw new Exception("Expected self parent rejection."); }
catch (InvalidDataException) { passed++; }
try { UmaHierarchy.WithParents(syntheticRig, new Dictionary<int, int> { [100] = 300, [300] = 200 }); throw new Exception("Expected combined cycle rejection."); }
catch (InvalidDataException) { passed++; }
var independent = new[]
{
    syntheticRig[0], syntheticRig[1] with { ParentHash = 0 }
};
var attached = UmaHierarchy.WithParents(independent, new Dictionary<int, int> { [200] = 100 });
var restored = UmaHierarchy.WithParents(attached, new Dictionary<int, int> { [200] = 0 },
    new Dictionary<int, int> { [200] = 0 });
Require(restored[1].ParentHash == independent[1].ParentHash, "verified baseline external parent restoration");
try { UmaHierarchy.WithParents(attached, new Dictionary<int, int> { [200] = 0 }); throw new Exception("Expected unverified external parent rejection."); }
catch (InvalidDataException) { passed++; }

Console.WriteLine($"Editor: {passed} comprobaciones correctas.");
