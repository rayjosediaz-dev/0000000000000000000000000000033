using AssetsTools.NET.Extra;
using AssetsTools.NET;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace UABEAvalonia.Studio
{
    public sealed class PropertyTrack
    {
        public string Name { get; }
        public string[] Components { get; }
        public float[] Times { get; }
        internal AssetTypeValueField[][] Fields { get; }
        public float[][] Original { get; }
        public bool IsColor { get; }
        public bool IsAnimation { get; }
        public PropertyTrack(string name, string[] components, float[] times,
            AssetTypeValueField[][] fields, bool color, bool animation)
        {
            Name = name; Components = components; Times = times; Fields = fields;
            IsColor = color; IsAnimation = animation;
            Original = Fields.Select(row => row.Select(x => x.AsFloat).ToArray()).ToArray();
        }
        public float[] Values(int key) => Fields[key].Select(f => f.AsFloat).ToArray();
        public override string ToString() => Name;
    }
    public sealed class PropertyDraft
    {
        private readonly AssetTypeValueField field;
        private readonly AssetContainer container;
        private readonly byte[] before;
        public IReadOnlyList<PropertyTrack> Tracks { get; }
        public bool IsAnimation { get; }
        public PropertyDraft(AssetWorkspace workspace, AssetContainer container, bool animation)
        {
            this.container = container; IsAnimation = animation;
            if (container.ClassId != (int)(animation ? AssetClassID.AnimationClip : AssetClassID.Material))
                throw new InvalidDataException("Tipo de recurso incorrecto.");
            (field, before) = ResourceHistory.Validated(workspace, container);
            Tracks = animation ? AnimationTracks(field) : MaterialTracks(field);
        }
        private static IEnumerable<AssetTypeValueField> Items(AssetTypeValueField field)
        {
            if (field.IsDummy) return Array.Empty<AssetTypeValueField>();
            var array = field["Array"];
            return array.IsDummy ? Array.Empty<AssetTypeValueField>() : array.Children;
        }
        private static bool FloatField(AssetTypeValueField f) =>
            !f.IsDummy && f.Value?.ValueType == AssetValueType.Float && float.IsFinite(f.AsFloat);
        private static string StringField(AssetTypeValueField f, string fallback = "") =>
            !f.IsDummy && f.Value?.ValueType == AssetValueType.String ? f.AsString : fallback;

        private static List<PropertyTrack> MaterialTracks(AssetTypeValueField root)
        {
            var list = new List<PropertyTrack>();
            var saved = root["m_SavedProperties"];
            if (saved.IsDummy) return list;
            foreach (var pair in Items(saved["m_Floats"]))
            {
                var f = pair["second"];
                if (!FloatField(f)) continue;
                list.Add(new PropertyTrack(StringField(pair["first"], "Float sin nombre"),
                    new[] { "Valor" }, new[] { 0f }, new[] { new[] { f } }, false, false));
            }
            foreach (var pair in Items(saved["m_Colors"]))
            {
                var color = pair["second"];
                var components = new[] { "r", "g", "b", "a" };
                var fields = components.Select(c => color[c]).ToArray();
                if (!fields.All(FloatField)) continue;
                list.Add(new PropertyTrack(StringField(pair["first"], "Color sin nombre"),
                    components.Select(c => c.ToUpperInvariant()).ToArray(),
                    new[] { 0f }, new[] { fields }, true, false));
            }
            return list;
        }

        private static List<PropertyTrack> AnimationTracks(AssetTypeValueField root)
        {
            var result = new List<PropertyTrack>();
            foreach (var kind in new[] { "m_FloatCurves", "m_PositionCurves", "m_ScaleCurves", "m_EulerCurves" })
            {
                bool scalar = kind == "m_FloatCurves";
                foreach (var curve in Items(root[kind]))
                {
                    if (result.Count >= 2000) return result;
                    var keys = Items(curve["curve"]["m_Curve"]).ToList();
                    if (keys.Count == 0 || keys.Count > 20000) continue;
                    var fields = new List<AssetTypeValueField[]>();
                    var times = new List<float>();
                    bool good = true;
                    foreach (var key in keys)
                    {
                        var time = key["time"];
                        var value = key["value"];
                        var parts = scalar ? new[] { value } : new[] { value["x"], value["y"], value["z"] };
                        if (!FloatField(time) || !parts.All(FloatField) || times.Count > 0 && time.AsFloat <= times[^1])
                        { good = false; break; }
                        times.Add(time.AsFloat); fields.Add(parts);
                    }
                    if (!good) continue;
                    string path = StringField(curve["path"], "(raíz)");
                    string property = scalar ? StringField(curve["attribute"], "Float") :
                        kind switch { "m_PositionCurves" => "Posición", "m_ScaleCurves" => "Escala", _ => "Rotación Euler" };
                    result.Add(new PropertyTrack($"{property} · {path} · {keys.Count} claves",
                        scalar ? new[] { "Valor" } : new[] { "X", "Y", "Z" }, times.ToArray(), fields.ToArray(), false, true));
                }
            }
            return result;
        }

        public void Stage(PropertyTrack track, int key, IReadOnlyList<string> inputs)
        {
            if (!Tracks.Contains(track) || key < 0 || key >= track.Fields.Length || inputs.Count != track.Components.Length)
                throw new InvalidOperationException("Propiedad o clave no válida.");
            var values = new float[inputs.Count];
            for (int i = 0; i < inputs.Count; i++)
            {
                if (!float.TryParse(inputs[i].Trim().Replace(',', '.'), NumberStyles.Float,
                    CultureInfo.InvariantCulture, out values[i]) || !float.IsFinite(values[i]))
                    throw new InvalidDataException("Todos los valores deben ser números finitos.");
            }
            for (int i = 0; i < values.Length; i++) track.Fields[key][i].AsFloat = values[i];
        }

        public ResourceChange BuildChange()
        {
            byte[] after = field.WriteToByteArray(false);
            if (before.Length != after.Length) throw new InvalidDataException("El tamaño serializado cambiaría.");
            return new ResourceChange(container.FileInstance, container.PathId, container.ClassId, before, after);
        }
    }
}
