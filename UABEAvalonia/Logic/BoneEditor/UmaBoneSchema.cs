using AssetsTools.NET;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;

namespace UABEAvalonia.BoneEditor
{
    // An inline UMA rig is a list of serialized joint records, not Unity Transform PPtrs.
    // This adapter recognizes field shapes, never file names, model names, or hard-coded IDs.
    public sealed record UmaJoint(int Index, int Hash, int ParentHash, string Name, BonePose Pose);
    public sealed record UmaRig(string Name, IReadOnlyList<UmaJoint> Joints);

    public static class UmaBoneSchema
    {
        public const int MaxJoints = 4096;
        private static AssetTypeValueField Require(AssetTypeValueField f, AssetValueType type)
        {
            if (f.IsDummy || f.Value?.ValueType != type)
                throw new InvalidDataException("Campo UMA ausente o con tipo incompatible.");
            return f;
        }
        public static bool HasShape(AssetTypeValueField root)
        {
            var mesh = root["meshData"];
            if (mesh.IsDummy) return false;
            var list = mesh["umaBones"];
            return !list.IsDummy && !list["Array"].IsDummy;
        }
        private static int Int(AssetTypeValueField f) => Require(f, AssetValueType.Int32).AsInt;
        private static string Name(AssetTypeValueField f) => Require(f, AssetValueType.String).AsString;
        private static float Float(AssetTypeValueField f) => Require(f, AssetValueType.Float).AsFloat;
        private static Vector3 Vector(AssetTypeValueField f) => new(Float(f["x"]), Float(f["y"]), Float(f["z"]));
        private static BonePose Pose(AssetTypeValueField joint)
        {
            var q = joint["rotation"];
            var pose = new BonePose(Vector(joint["position"]),
                new Quaternion(Float(q["x"]), Float(q["y"]), Float(q["z"]), Float(q["w"])),
                Vector(joint["scale"]));
            if (!pose.IsFinite) throw new InvalidDataException("Pose UMA no finita.");
            return pose;
        }
        public static UmaRig Read(AssetTypeValueField root)
        {
            var mesh = root["meshData"];
            var array = mesh["umaBones"]["Array"];
            if (array.IsDummy || !array.TemplateField.IsArray)
                throw new InvalidDataException("No contiene una lista UMA compatible.");
            int count = Int(mesh["umaBoneCount"]);
            if (count < 1 || count > MaxJoints || array.Children.Count != count)
                throw new InvalidDataException("Cantidad de huesos UMA incoherente o no admitida.");
            var joints = new List<UmaJoint>(count);
            var hashes = new HashSet<int>();
            for (int i = 0; i < count; i++)
            {
                var item = array.Children[i];
                string name = Name(item["name"]);
                int hash = Int(item["hash"]), parent = Int(item["parent"]);
                if (string.IsNullOrWhiteSpace(name) || !hashes.Add(hash))
                    throw new InvalidDataException("Identidad de hueso UMA vacía o duplicada.");
                joints.Add(new UmaJoint(i, hash, parent, name, Pose(item)));
            }
            var rootName = root["m_Name"];
            string modelName = !rootName.IsDummy && rootName.Value?.ValueType == AssetValueType.String
                ? rootName.AsString : "Modelo UMA";
            return new UmaRig(string.IsNullOrWhiteSpace(modelName) ? "Modelo UMA" : modelName, joints);
        }
        public static void WritePose(AssetTypeValueField root, UmaJoint expected, BonePose next, int? nextParent = null)
        {
            if (!next.IsFinite) throw new InvalidDataException("Pose UMA no finita.");
            var joint = root["meshData"]["umaBones"]["Array"].Children[expected.Index];
            if (Int(joint["hash"]) != expected.Hash || Int(joint["parent"]) != expected.ParentHash ||
                Name(joint["name"]) != expected.Name || Pose(joint) != expected.Pose)
                throw new InvalidOperationException("El hueso UMA cambió; vuelve a detectar.");
            if (next.Position != expected.Pose.Position) WriteVector(joint["position"], next.Position);
            if (next.Scale != expected.Pose.Scale) WriteVector(joint["scale"], next.Scale);
            if (next.Rotation != expected.Pose.Rotation)
            {
                var q = joint["rotation"];
                q["x"].AsFloat = next.Rotation.X; q["y"].AsFloat = next.Rotation.Y;
                q["z"].AsFloat = next.Rotation.Z; q["w"].AsFloat = next.Rotation.W;
            }
            if (nextParent.HasValue && nextParent.Value != expected.ParentHash)
                joint["parent"].AsInt = nextParent.Value;
        }
        private static void WriteVector(AssetTypeValueField f, Vector3 v)
        {
            f["x"].AsFloat = v.X; f["y"].AsFloat = v.Y; f["z"].AsFloat = v.Z;
        }
    }

    public static class UmaHierarchy
    {
        // Validate the whole proposed graph, not individual edges in isolation.
        // A parent outside this model can only be preserved or restored from a known original.
        public static IReadOnlyList<UmaJoint> WithParents(IReadOnlyList<UmaJoint> joints,
            IReadOnlyDictionary<int, int> changes, IReadOnlyDictionary<int, int>? originalExternal = null)
        {
            var byHash = joints.ToDictionary(j => j.Hash);
            foreach (var pair in changes)
            {
                if (!byHash.TryGetValue(pair.Key, out var joint))
                    throw new InvalidDataException("El hueso no pertenece a este modelo.");
                if (pair.Value == joint.ParentHash) continue;
                if (!byHash.ContainsKey(pair.Value) &&
                    !(originalExternal != null && originalExternal.TryGetValue(pair.Key, out var original) && original == pair.Value))
                    throw new InvalidDataException("El padre no pertenece al mismo modelo.");
            }
            var updated = joints.Select(j => changes.TryGetValue(j.Hash, out int parent)
                ? j with { ParentHash = parent } : j).ToList();
            var parents = updated.ToDictionary(j => j.Hash, j => j.ParentHash);
            // Validate every connected component, even if it has no rendered joints.
            foreach (var j in updated)
            {
                var path = new HashSet<int>();
                int current = j.Hash;
                while (parents.TryGetValue(current, out int parent))
                {
                    if (!path.Add(current) || path.Count > 128)
                        throw new InvalidDataException("El cambio formaría una jerarquía circular o demasiado profunda.");
                    current = parent;
                }
            }
            return updated;
        }

        // Hash scope is the individual model. Missing external parents are displayed
        // as local roots; cycles, invalid quaternions and non-finite outputs are rejected.
        public static IReadOnlyDictionary<int, Vector3> Positions(IReadOnlyList<UmaJoint> joints,
            IReadOnlyDictionary<int, BonePose>? proposed = null)
        {
            var byHash = joints.ToDictionary(x => x.Hash);
            var cached = new Dictionary<int, Matrix4x4>();
            var active = new HashSet<int>();
            Matrix4x4 World(int hash, int depth)
            {
                if (cached.TryGetValue(hash, out var m)) return m;
                if (depth > 128 || !active.Add(hash))
                    throw new InvalidDataException("Jerarquía UMA circular o demasiado profunda.");
                try
                {
                    var j = byHash[hash];
                    var p = proposed != null && proposed.TryGetValue(hash, out var edit) ? edit : j.Pose;
                    if (!p.IsFinite || p.Rotation.LengthSquared() < 1e-12f ||
                        !float.IsFinite(p.Rotation.LengthSquared()))
                        throw new InvalidDataException("Rotación UMA no válida.");
                    m = Matrix4x4.CreateScale(p.Scale) *
                        Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(p.Rotation)) *
                        Matrix4x4.CreateTranslation(p.Position);
                    if (byHash.ContainsKey(j.ParentHash))
                        m *= World(j.ParentHash, depth + 1);
                    var pos = Vector3.Transform(Vector3.Zero, m);
                    if (!float.IsFinite(pos.X) || !float.IsFinite(pos.Y) || !float.IsFinite(pos.Z) ||
                        Math.Max(Math.Abs(pos.X), Math.Max(Math.Abs(pos.Y), Math.Abs(pos.Z))) > 1e12f)
                        throw new InvalidDataException("Coordenadas UMA fuera de rango.");
                    cached.Add(hash, m);
                    return m;
                }
                finally { active.Remove(hash); }
            }
            var result = new Dictionary<int, Vector3>();
            foreach (var j in joints)
                result.Add(j.Hash, Vector3.Transform(Vector3.Zero, World(j.Hash, 0)));
            return result;
        }
    }
}
