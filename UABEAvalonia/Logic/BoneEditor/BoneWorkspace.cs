using AssetsTools.NET;
using AssetsTools.NET.Extra;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using UABEAvalonia.Studio;

namespace UABEAvalonia.BoneEditor
{
    public sealed record BoneEntry(AssetsFileInstance File, long PathId, string Name,
        int InlineIndex = -1, int InlineHash = 0, int ParentHash = 0, string Model = "",
        string? ReadOnlyReason = null)
    {
        public bool IsUma => InlineIndex >= 0;
        public bool Editable => ReadOnlyReason == null;
        public string ModelGroup => IsUma ? $"{Model} · {File.path} · {PathId}" : "Unity · Transform";
        public override string ToString() => IsUma
            ? $"{Name} · {Model} · UMA [{InlineIndex}]" + (Editable ? "" : " · solo lectura")
            : $"{Name} · {File.name} · ID {PathId}" + (Editable ? "" : " · solo lectura");
    }
    public sealed record SkeletonJoint(BoneEntry Entry, BoneEntry? Parent, Vector3 Position);
    public sealed record BoneScan(IReadOnlyList<BoneEntry> Bones, int Renderers,
        int UnresolvedReferences, int UnsupportedRenderers, int UmaModels,
        int UnreadableScripts, int InvalidUma, bool ScanLimited);
    public sealed record BoneEditSnapshot(BonePose Pose, byte[] SerializedBytes, int? ParentHash = null);
    public sealed record BonePlan(BoneEntry Entry, BoneEditSnapshot Before, BonePose Next, int? NextParent = null)
    {
        public bool HasChange => Before.Pose != Next || (NextParent.HasValue && Before.ParentHash != NextParent);
    }

    public sealed class BoneWorkspace
    {
        private readonly AssetWorkspace workspace;
        private readonly Dictionary<(string File, long Path, int Index, int Hash), BonePose> originals = new();
        private readonly Dictionary<(string File, long Path, int Index, int Hash), int> originalParents = new();
        public ResourceHistory History { get; }
        public BoneWorkspace(AssetWorkspace workspace, ResourceHistory? history = null)
        {
            this.workspace = workspace;
            History = history ?? new ResourceHistory(workspace);
        }
        private static (string, long, int, int) Key(BoneEntry e) =>
            (e.File.path, e.PathId, e.InlineIndex, e.InlineHash);
        private static (string, long) ResourceKey(AssetContainer c) => (c.FileInstance.path, c.PathId);
        private static (string, long) ResourceKey(BoneEntry e) => (e.File.path, e.PathId);
        private bool CanEdit(AssetsFileInstance file) =>
            !workspace.fromBundle ||
            (workspace.LoadedFiles.Count > 0 && workspace.LoadedFiles[0].parentBundle != null &&
             ReferenceEquals(file.parentBundle, workspace.LoadedFiles[0].parentBundle));
        private static bool IsScript(AssetContainer c) => c.ClassId == (int)AssetClassID.MonoBehaviour || c.ClassId < 0;

        public BoneScan Scan()
        {
            var found = new Dictionary<(string, long, int, int), BoneEntry>();
            var renderers = workspace.GetAssetsOfType(AssetClassID.SkinnedMeshRenderer);
            int unresolved = 0, unsupported = 0, umaModels = 0, unreadable = 0, invalid = 0;
            foreach (var renderer in renderers)
            {
                try
                {
                    var bones = ReadField(renderer)["m_Bones"]["Array"];
                    if (bones.IsDummy) { unsupported++; continue; }
                    foreach (var pointer in bones.Children)
                    {
                        try
                        {
                            var transform = Resolve(renderer.FileInstance, pointer);
                            if (transform == null || transform.ClassId != (int)AssetClassID.Transform)
                            { unresolved++; continue; }
                            var baseField = ReadField(transform);
                            string name = $"Transform {transform.PathId}";
                            try
                            {
                                var go = Resolve(transform.FileInstance, baseField["m_GameObject"]);
                                if (go != null && go.ClassId == (int)AssetClassID.GameObject)
                                {
                                    var n = ReadField(go)["m_Name"];
                                    if (!n.IsDummy && !string.IsNullOrWhiteSpace(n.AsString)) name = n.AsString;
                                }
                            }
                            catch { }
                            var entry = new BoneEntry(transform.FileInstance, transform.PathId, name);
                            if (found.ContainsKey(Key(entry))) continue;
                            var pose = ReadUnityPose(baseField);
                            string? reason = EditReason(transform, baseField);
                            entry = entry with { ReadOnlyReason = reason };
                            originals.TryAdd(Key(entry), pose);
                            found.Add(Key(entry), entry);
                        }
                        catch { unresolved++; }
                    }
                }
                catch { unsupported++; }
            }

            var scripts = workspace.LoadedAssets.Values.Where(c => c != null && IsScript(c)).ToList();
            const int maxScripts = 10000;
            long scannedBytes = 0;
            bool limited = scripts.Count > maxScripts;
            foreach (var script in scripts.Take(maxScripts))
            {
                // Keep auto-detection bounded; never try to interpret a raw or unknown layout.
                if (script.Size > 16 * 1024 * 1024) { unreadable++; continue; }
                scannedBytes += script.Size;
                if (scannedBytes > 256L * 1024 * 1024) { limited = true; break; }
                AssetTypeValueField field;
                try { field = ReadField(script); }
                catch { unreadable++; continue; }
                if (!UmaBoneSchema.HasShape(field))
                {
                    // Missing type trees can expose only the base MonoBehaviour fields.
                    if (!script.FileInstance.file.Metadata.TypeTreeEnabled) unreadable++;
                    continue;
                }
                try
                {
                    var rig = UmaBoneSchema.Read(field);
                    umaModels++;
                    string? reason = EditReason(script, field);
                    foreach (var joint in rig.Joints)
                    {
                        var entry = new BoneEntry(script.FileInstance, script.PathId, joint.Name,
                            joint.Index, joint.Hash, joint.ParentHash, rig.Name, reason);
                        originals.TryAdd(Key(entry), joint.Pose);
                        originalParents.TryAdd(Key(entry), joint.ParentHash);
                        found.TryAdd(Key(entry), entry);
                    }
                }
                catch { invalid++; }
            }
            return new BoneScan(found.Values.OrderBy(b => b.ModelGroup, StringComparer.OrdinalIgnoreCase)
                .ThenBy(b => b.IsUma ? b.InlineIndex : 0).ThenBy(b => b.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(b => b.PathId).ToList(), renderers.Count, unresolved, unsupported, umaModels,
                unreadable, invalid, limited);
        }

        private AssetContainer? Resolve(AssetsFileInstance file, AssetTypeValueField pointer)
        {
            if (pointer.IsDummy || pointer["m_FileID"].IsDummy || pointer["m_PathID"].IsDummy) return null;
            int fileId = pointer["m_FileID"].AsInt; long pathId = pointer["m_PathID"].AsLong;
            return fileId < 0 || pathId == 0 ? null : workspace.GetAssetContainer(file, fileId, pathId);
        }
        private AssetTypeValueField ReadField(AssetContainer container)
        {
            var reader = container.FileReader ?? throw new InvalidDataException("No hay lector del recurso.");
            var template = workspace.GetTemplateField(container);
            var refMan = IsScript(container) ? workspace.am.GetRefTypeManager(container.FileInstance) : null;
            long pos = reader.BaseStream.Position;
            try { return template.MakeValue(reader, container.FilePosition, refMan); }
            finally { reader.BaseStream.Position = pos; }
        }
        private string? EditReason(AssetContainer c, AssetTypeValueField field)
        {
            try
            {
                if (!CanEdit(c.FileInstance)) return "Dependencia externa al archivo abierto.";
                if (c.FileInstance.file.Reader.BigEndian || c.FileReader?.BigEndian != false)
                    return "Serialización big-endian no compatible con escritura.";
                if (c.Size == 0 || c.Size > 16 * 1024 * 1024)
                    return "Tamaño de recurso fuera del límite.";
                byte[] bytes = ResourceHistory.Bytes(c, 16 * 1024 * 1024);
                if (!field.WriteToByteArray(false).AsSpan().SequenceEqual(bytes))
                    return "La serialización no coincide exactamente con el original.";
                return null;
            }
            catch (Exception ex) { return "No se pudo validar la escritura: " + ex.Message; }
        }
        private (AssetTypeValueField Field, byte[] Before) Validate(AssetContainer c)
        {
            if (!CanEdit(c.FileInstance) || c.FileInstance.file.Reader.BigEndian ||
                c.FileReader?.BigEndian != false || c.Size == 0 || c.Size > 16 * 1024 * 1024)
                throw new InvalidDataException("El recurso no es editable de forma segura.");
            byte[] raw = ResourceHistory.Bytes(c, 16 * 1024 * 1024);
            var field = ReadField(c);
            if (!field.WriteToByteArray(false).AsSpan().SequenceEqual(raw))
                throw new InvalidDataException("La serialización no coincide exactamente con el original.");
            return (field, raw);
        }
        private AssetContainer GetResource(BoneEntry entry)
        {
            var c = workspace.GetAssetContainer(entry.File, 0, entry.PathId);
            if (c == null || (entry.IsUma ? !IsScript(c) : c.ClassId != (int)AssetClassID.Transform))
                throw new InvalidDataException("El recurso del hueso ya no está disponible.");
            return c;
        }
        private static float ReadFloat(AssetTypeValueField parent, string name)
        {
            var f = parent[name];
            if (f.IsDummy || f.Value?.ValueType != AssetValueType.Float)
                throw new InvalidDataException($"El campo {name} no es un float compatible.");
            return f.AsFloat;
        }
        private static Vector3 ReadVector(AssetTypeValueField field) =>
            new(ReadFloat(field, "x"), ReadFloat(field, "y"), ReadFloat(field, "z"));
        private static BonePose ReadUnityPose(AssetTypeValueField field)
        {
            var rot = field["m_LocalRotation"];
            var pose = new BonePose(ReadVector(field["m_LocalPosition"]),
                new Quaternion(ReadFloat(rot, "x"), ReadFloat(rot, "y"), ReadFloat(rot, "z"), ReadFloat(rot, "w")),
                ReadVector(field["m_LocalScale"]));
            if (!pose.IsFinite) throw new InvalidDataException("La transformación contiene valores no finitos.");
            return pose;
        }
        private static UmaJoint Joint(UmaRig rig, BoneEntry e)
        {
            if (e.InlineIndex < 0 || e.InlineIndex >= rig.Joints.Count)
                throw new InvalidDataException("Índice UMA no disponible.");
            var j = rig.Joints[e.InlineIndex];
            if (j.Hash != e.InlineHash || j.Name != e.Name)
                throw new InvalidOperationException("La identidad del hueso cambió. Vuelve a detectar.");
            return j;
        }
        public BonePose Original(BoneEntry entry) => originals[Key(entry)];
        public int? OriginalParent(BoneEntry e) => originalParents.TryGetValue(Key(e), out int p) ? p : null;
        public (BonePose Pose, int? Parent) ReadCurrent(BoneEntry e)
        {
            var f = ReadField(GetResource(e));
            if (!e.IsUma) return (ReadUnityPose(f), null);
            var j = Joint(UmaBoneSchema.Read(f), e);
            return (j.Pose, j.ParentHash);
        }
        public BonePose ReadCurrentPose(BoneEntry e) => ReadCurrent(e).Pose;
        public BoneEditSnapshot ReadSnapshot(BoneEntry entry) => ReadSnapshots(new[] { entry })[entry];
        public IReadOnlyDictionary<BoneEntry, BoneEditSnapshot> ReadSnapshots(IEnumerable<BoneEntry> entries)
        {
            var result = new Dictionary<BoneEntry, BoneEditSnapshot>();
            long total = 0;
            foreach (var g in entries.GroupBy(ResourceKey))
            {
                var first = g.First();
                if (g.Any(e => !e.Editable)) throw new InvalidOperationException("La selección incluye huesos de solo lectura.");
                var c = GetResource(first);
                var (f, bytes) = Validate(c);
                total += bytes.Length;
                if (total > 128L * 1024 * 1024) throw new InvalidDataException("Selección demasiado grande.");
                var rig = first.IsUma ? UmaBoneSchema.Read(f) : null;
                foreach (var e in g)
                {
                    var joint = e.IsUma ? Joint(rig!, e) : null;
                    var pose = joint?.Pose ?? ReadUnityPose(f);
                    result.Add(e, new BoneEditSnapshot(pose, bytes, joint?.ParentHash));
                }
            }
            return result;
        }
        public bool Apply(BoneEntry entry, BoneEditSnapshot expected, BonePose next) =>
            ApplyBatch(new[] { new BonePlan(entry, expected, next) }, "Editar hueso " + entry.Name) > 0;

        public int ValidatePreview(IEnumerable<BonePlan> edits) => PrepareChanges(edits).Count;

        public int ApplyBatch(IEnumerable<BonePlan> edits, string description)
        {
            var prepared = PrepareChanges(edits);
            History.Apply(description, prepared.Changes);
            return prepared.Count;
        }

        private (List<ResourceChange> Changes, int Count) PrepareChanges(IEnumerable<BonePlan> edits)
        {
            var changes = new List<ResourceChange>();
            var seen = new HashSet<(string, long, int, int)>();
            int changed = 0;
            foreach (var group in edits.GroupBy(e => ResourceKey(e.Entry)))
            {
                var first = group.First().Entry;
                var c = GetResource(first);
                var (field, before) = Validate(c);
                var rig = first.IsUma ? UmaBoneSchema.Read(field) : null;
                if (rig != null)
                {
                    var requested = new Dictionary<int, int>();
                    var restoration = new Dictionary<int, int>();
                    foreach (var edit in group)
                    {
                        var joint = Joint(rig, edit.Entry);
                        if (!edit.NextParent.HasValue) continue;
                        if (!requested.TryAdd(joint.Hash, edit.NextParent.Value))
                            throw new InvalidOperationException("Hueso repetido.");
                        var original = OriginalParent(edit.Entry);
                        if (original.HasValue) restoration[joint.Hash] = original.Value;
                    }
                    var hierarchy = UmaHierarchy.WithParents(rig.Joints, requested, restoration);
                    if (group.Any(edit => edit.NextParent.HasValue && edit.NextParent != edit.Before.ParentHash))
                        UmaHierarchy.Positions(hierarchy, group.ToDictionary(edit => edit.Entry.InlineHash, edit => edit.Next));
                }
                int resourceChanges = 0;
                foreach (var edit in group)
                {
                    var e = edit.Entry;
                    if (!e.Editable || !edit.Next.IsFinite || !seen.Add(Key(e)) ||
                        !before.AsSpan().SequenceEqual(edit.Before.SerializedBytes))
                        throw new InvalidOperationException("Selección no válida o recurso modificado desde la vista previa.");
                    UmaJoint? j = e.IsUma ? Joint(rig!, e) : null;
                    var pose = j?.Pose ?? ReadUnityPose(field);
                    if (pose != edit.Before.Pose || j?.ParentHash != edit.Before.ParentHash)
                        throw new InvalidOperationException("La pose o el padre cambió desde la vista previa.");
                    if (!e.IsUma && edit.NextParent.HasValue)
                        throw new InvalidOperationException("Esta edición de padre solo admite esqueletos UMA.");
                    if (!edit.HasChange) continue;
                    if (j != null) UmaBoneSchema.WritePose(field, j, edit.Next, edit.NextParent);
                    else WriteUnityPose(field, pose, edit.Next);
                    resourceChanges++;
                }
                if (resourceChanges == 0) continue;
                byte[] after = field.WriteToByteArray(false);
                if (after.Length != before.Length)
                    throw new InvalidDataException("El tamaño serializado cambiaría; no se aplicó nada.");
                changes.Add(new ResourceChange(c.FileInstance, c.PathId, c.ClassId, before, after));
                changed += resourceChanges;
            }
            return (changes, changed);
        }
        private static void WriteUnityPose(AssetTypeValueField field, BonePose from, BonePose next)
        {
            if (from.Position != next.Position) WriteVector(field["m_LocalPosition"], next.Position);
            if (from.Scale != next.Scale) WriteVector(field["m_LocalScale"], next.Scale);
            if (from.Rotation != next.Rotation)
            {
                var q = field["m_LocalRotation"];
                q["x"].AsFloat = next.Rotation.X; q["y"].AsFloat = next.Rotation.Y;
                q["z"].AsFloat = next.Rotation.Z; q["w"].AsFloat = next.Rotation.W;
            }
        }
        private static void WriteVector(AssetTypeValueField field, Vector3 v)
        {
            field["x"].AsFloat = v.X; field["y"].AsFloat = v.Y; field["z"].AsFloat = v.Z;
        }

        public IReadOnlyList<SkeletonJoint> BuildSkeleton(IReadOnlyList<BoneEntry> entries,
            IReadOnlyDictionary<BoneEntry, BonePose>? proposed = null,
            IReadOnlyDictionary<BoneEntry, int>? parentOverrides = null)
        {
            var result = new List<SkeletonJoint>();
            foreach (var group in entries.Where(e => e.IsUma).GroupBy(ResourceKey))
            {
                try
                {
                    var rig = UmaBoneSchema.Read(ReadField(GetResource(group.First())));
                    var byHash = group.ToDictionary(e => e.InlineHash);
                    var overrides = new Dictionary<int, BonePose>();
                    foreach (var e in group)
                    {
                        Joint(rig, e);
                        if (proposed != null && proposed.TryGetValue(e, out var p)) overrides[e.InlineHash] = p;
                    }
                    var requested = new Dictionary<int, int>();
                    var restoration = new Dictionary<int, int>();
                    foreach (var e in group)
                    {
                        if (parentOverrides != null && parentOverrides.TryGetValue(e, out int parent))
                            requested[e.InlineHash] = parent;
                        var original = OriginalParent(e);
                        if (original.HasValue) restoration[e.InlineHash] = original.Value;
                    }
                    var hierarchy = UmaHierarchy.WithParents(rig.Joints, requested, restoration);
                    var parents = hierarchy.ToDictionary(j => j.Hash, j => j.ParentHash);
                    var positions = UmaHierarchy.Positions(hierarchy, overrides);
                    foreach (var e in group)
                    {
                        byHash.TryGetValue(parents[e.InlineHash], out var parent);
                        result.Add(new SkeletonJoint(e, parent, positions[e.InlineHash]));
                    }
                }
                catch { /* Do not invent coordinates for an unsupported hierarchy. */ }
            }

            var normal = entries.Where(e => !e.IsUma).ToList();
            var byId = normal.ToDictionary(ResourceKey);
            var transforms = proposed?.Where(e => !e.Key.IsUma).ToDictionary(e => ResourceKey(e.Key), e => e.Value)
                ?? new Dictionary<(string, long), BonePose>();
            var matrices = new Dictionary<(string, long), Matrix4x4>();
            var active = new HashSet<(string, long)>();
            Matrix4x4 World(AssetContainer c, int depth)
            {
                var k = ResourceKey(c);
                if (matrices.TryGetValue(k, out var cached)) return cached;
                if (depth > 128 || !active.Add(k)) throw new InvalidDataException("Jerarquía circular o demasiado profunda.");
                try
                {
                    var field = ReadField(c);
                    var p = transforms.TryGetValue(k, out var edit) ? edit : ReadUnityPose(field);
                    if (p.Rotation.LengthSquared() < 1e-12f || !float.IsFinite(p.Rotation.LengthSquared()))
                        throw new InvalidDataException("Rotación no válida.");
                    Matrix4x4 m = Matrix4x4.CreateScale(p.Scale) *
                        Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(p.Rotation)) *
                        Matrix4x4.CreateTranslation(p.Position);
                    var ptr = field["m_Father"];
                    var father = Resolve(c.FileInstance, ptr);
                    if (!ptr.IsDummy && !ptr["m_PathID"].IsDummy && ptr["m_PathID"].AsLong != 0)
                    {
                        if (father == null || father.ClassId != (int)AssetClassID.Transform)
                            throw new InvalidDataException("Padre no disponible.");
                        m *= World(father, depth + 1);
                    }
                    matrices.Add(k, m);
                    return m;
                }
                finally { active.Remove(k); }
            }
            foreach (var e in normal)
            {
                try
                {
                    var c = GetResource(e);
                    var pos = Vector3.Transform(Vector3.Zero, World(c, 0));
                    if (!float.IsFinite(pos.X) || !float.IsFinite(pos.Y) || !float.IsFinite(pos.Z) ||
                        Math.Max(Math.Abs(pos.X), Math.Max(Math.Abs(pos.Y), Math.Abs(pos.Z))) > 1e12f) continue;
                    var father = Resolve(c.FileInstance, ReadField(c)["m_Father"]);
                    BoneEntry? parent = null;
                    if (father != null) byId.TryGetValue(ResourceKey(father), out parent);
                    result.Add(new SkeletonJoint(e, parent, pos));
                }
                catch { }
            }
            return result;
        }
    }
}
