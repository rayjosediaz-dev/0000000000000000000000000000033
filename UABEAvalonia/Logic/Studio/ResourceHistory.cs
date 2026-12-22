using AssetsTools.NET;
using AssetsTools.NET.Extra;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace UABEAvalonia.Studio
{
    public sealed record ResourceChange(AssetsFileInstance File, long Id, int ClassId, byte[] Before, byte[] After, bool AllowSizeChange = false);
    public sealed record HistoryGroup(string Description, IReadOnlyList<ResourceChange> Changes);
    public sealed class ResourceHistory
    {
        private readonly AssetWorkspace workspace;
        private Stack<HistoryGroup> undo = new();
        private readonly Stack<HistoryGroup> redo = new();
        public bool CanUndo => undo.Count > 0;
        public bool CanRedo => redo.Count > 0;
        public string Description => $"Historial: {undo.Count} acciones · {redo.Count} para rehacer";
        public ResourceHistory(AssetWorkspace workspace) => this.workspace = workspace;

        public static byte[] Bytes(AssetContainer c, int max = 128 * 1024 * 1024)
        {
            if (c.Size > max) throw new InvalidDataException("Recurso demasiado grande para esta herramienta.");
            var stream = c.FileReader?.BaseStream ?? throw new InvalidDataException("Recurso no disponible.");
            var bytes = new byte[checked((int)c.Size)];
            long pos = stream.Position;
            try { stream.Position = c.FilePosition; stream.ReadExactly(bytes); }
            finally { stream.Position = pos; }
            return bytes;
        }

        public static AssetTypeValueField FreshField(AssetWorkspace workspace, AssetContainer c)
        {
            var reader = c.FileReader ?? throw new InvalidDataException("No hay lector.");
            return workspace.GetTemplateField(c).MakeValue(reader, c.FilePosition);
        }

        public static (AssetTypeValueField Field, byte[] Before) Validated(AssetWorkspace workspace, AssetContainer c)
        {
            if (c.FileInstance.file.Reader.BigEndian || c.FileReader?.BigEndian != false)
                throw new NotSupportedException("La edición big-endian no está admitida.");
            if (workspace.fromBundle && (workspace.LoadedFiles.Count == 0 ||
                workspace.LoadedFiles[0].parentBundle == null ||
                !ReferenceEquals(c.FileInstance.parentBundle, workspace.LoadedFiles[0].parentBundle)))
                throw new InvalidOperationException("No se editarán dependencias externas al bundle.");
            byte[] before = Bytes(c, 16 * 1024 * 1024);
            var f = FreshField(workspace, c);
            if (!f.WriteToByteArray(false).AsSpan().SequenceEqual(before))
                throw new InvalidDataException("No se pudo verificar la serialización original.");
            return (f, before);
        }

        public void Apply(string description, IEnumerable<ResourceChange> changes)
        {
            var list = changes.Where(x => !x.Before.AsSpan().SequenceEqual(x.After)).ToList();
            if (list.Count == 0) return;
            var group = new HistoryGroup(description, list);
            Commit(group, false);
            Remember(group);
        }

        // Texture edits are performed by the existing plugin. Record their
        // before/after bytes only after the plugin successfully returns.
        public void RecordApplied(string description, IEnumerable<ResourceChange> changes)
        {
            var list = changes.Where(x => !x.Before.AsSpan().SequenceEqual(x.After)).ToList();
            if (list.Count == 0) return;
            foreach (var change in list)
            {
                var c = workspace.GetAssetContainer(change.File, 0, change.Id);
                if (c == null || c.ClassId != change.ClassId || !Bytes(c).AsSpan().SequenceEqual(change.After))
                    throw new InvalidOperationException("No se pudo verificar el resultado del complemento.");
            }
            Remember(new HistoryGroup(description,list));
        }

        private void Remember(HistoryGroup group)
        {
            undo.Push(group);
            redo.Clear();
            // Keep recent history bounded, while retaining the newest action.
            var keep = new List<HistoryGroup>();
            long bytes = 0;
            foreach (var action in undo)
            {
                long current = action.Changes.Sum(x => (long)x.Before.Length + x.After.Length);
                if (keep.Count > 0 && (keep.Count >= 30 || bytes + current > 128L*1024*1024)) break;
                keep.Add(action); bytes += current;
            }
            undo = new Stack<HistoryGroup>(keep.AsEnumerable().Reverse());
        }

        public string Undo()
        {
            if (!undo.TryPeek(out var group)) return "Nada que deshacer.";
            Commit(group, true);
            undo.Pop(); redo.Push(group);
            return "Deshecho: " + group.Description;
        }

        public string Redo()
        {
            if (!redo.TryPeek(out var group)) return "Nada que rehacer.";
            Commit(group, false);
            redo.Pop(); undo.Push(group);
            return "Rehecho: " + group.Description;
        }

        private void Commit(HistoryGroup group, bool reverse)
        {
            // Validate the entire group before replacing any asset.
            var prepared = new List<(AssetContainer Container, byte[] Expected, byte[] Target)>();
            var seen = new HashSet<(string, long)>();
            foreach (var change in group.Changes)
            {
                if (!seen.Add((change.File.path, change.Id))) throw new InvalidOperationException("Recurso duplicado.");
                var c = workspace.GetAssetContainer(change.File, 0, change.Id);
                if (c == null || c.ClassId != change.ClassId) throw new InvalidOperationException("El recurso no existe o cambió de clase.");
                var expected = reverse ? change.After : change.Before;
                var target = reverse ? change.Before : change.After;
                if (!Bytes(c).AsSpan().SequenceEqual(expected))
                    throw new InvalidOperationException("Un recurso cambió desde su vista previa o historial. No se aplicó el grupo.");
                if (!change.AllowSizeChange && target.Length != expected.Length) throw new InvalidOperationException("El tamaño serializado cambiaría.");
                prepared.Add((c, expected, target));
            }
            var done = new List<(AssetContainer Container, byte[] Expected, byte[] Target)>();
            try
            {
                foreach (var item in prepared)
                {
                    // Include the item before raising events so rollback also covers a throwing update callback.
                    done.Add(item);
                    Replace(item.Container, item.Target);
                }
            }
            catch (Exception ex)
            {
                bool incomplete = false;
                foreach (var item in done.AsEnumerable().Reverse())
                    try { Replace(item.Container, item.Expected); } catch { incomplete = true; }
                throw new InvalidOperationException(incomplete
                    ? "Error de aplicación; la recuperación fue incompleta. No guardes esta sesión."
                    : "Se canceló la aplicación y se recuperaron los valores anteriores.", ex);
            }
        }

        private void Replace(AssetContainer c, byte[] bytes) =>
            workspace.AddReplacer(c.FileInstance, AssetImportExport.CreateAssetReplacer(c, bytes), new MemoryStream(bytes));
    }
}
