using AssetsTools.NET.Extra;
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using AssetsTools.NET;

namespace UABEAvalonia.Studio
{
    public sealed record MeshGeometry(Vector3[] Vertices, int[] Triangles)
    {
        public const int MaxVertices = 250_000;
        public const int MaxIndices = 1_500_000;

        // Deliberately limited to modern, inline, single-stream Float32 XYZ
        // positions. Refuse other layouts rather than guessing their offsets.
        public static MeshGeometry Load(AssetWorkspace workspace, AssetContainer container)
        {
            if (container.ClassId != (int)AssetClassID.Mesh)
                throw new InvalidDataException("Selecciona un recurso Mesh.");
            if (container.FileInstance.file.Reader.BigEndian || container.FileReader?.BigEndian != false)
                throw new NotSupportedException("Mallas big-endian no admitidas.");
            string version = container.FileInstance.file.Metadata.UnityVersion;
            if (!int.TryParse(version.Split('.')[0], out int major) || major < 2019)
                throw new NotSupportedException("Visor: mallas Unity 2019 o posteriores con posiciones Float32.");
            if (container.Size > 128 * 1024 * 1024)
                throw new NotSupportedException("Malla demasiado grande.");
            var root = ResourceHistory.FreshField(workspace, container);
            var vertexData = root["m_VertexData"];
            int count = Count(vertexData["m_VertexCount"], MaxVertices);
            if (count == 0) throw new NotSupportedException("Malla sin posiciones inline.");
            var channels = ArrayField(vertexData["m_Channels"]);
            if (channels.Children.Count == 0) throw new NotSupportedException("Sin canales de vértices.");
            var position = channels.Children[0];
            if (Int(position["dimension"]) != 3 || Int(position["format"]) != 0 || Int(position["stream"]) != 0)
                throw new NotSupportedException("Las posiciones deben ser Float32 XYZ en stream 0.");
            foreach (var channel in channels.Children)
                if ((Int(channel["dimension"]) & 15) != 0 && Int(channel["stream"]) != 0)
                    throw new NotSupportedException("Los streams múltiples no están admitidos.");
            var data = ByteData(vertexData["m_DataSize"], 64 * 1024 * 1024);
            if (data.Length == 0 || data.Length % count != 0)
                throw new NotSupportedException("Datos de vértices externos, comprimidos o no compatibles.");
            int stride = data.Length / count;
            int offset = Int(position["offset"]);
            if (stride < 12 || stride > 512 || offset < 0 || offset > stride - 12)
                throw new InvalidDataException("Desplazamiento o stride no compatible.");

            // Check every enabled channel fits in the derived stride. Modern
            // VertexAttributeFormat sizes, only used to validate the layout.
            int[] formatBytes = { 4,2,1,1,1,1,2,2,2,2,4,4 };
            int requiredStride = 0;
            foreach (var channel in channels.Children)
            {
                int dimension = Int(channel["dimension"]) & 15;
                if (dimension == 0) continue;
                int format = Int(channel["format"]), start = Int(channel["offset"]);
                if (dimension > 4 || format < 0 || format >= formatBytes.Length ||
                    start < 0 || start + dimension * formatBytes[format] > stride)
                    throw new NotSupportedException("Canal de vértices no compatible.");
                requiredStride = Math.Max(requiredStride, start + dimension * formatBytes[format]);
            }
            if (stride != ((requiredStride + 3) & ~3))
                throw new NotSupportedException("El tamaño del stream no coincide con los canales; no se adivinará el layout.");

            Vector3[] vertices = new Vector3[count];
            for (int i = 0; i < vertices.Length; i++)
            {
                int start = checked(i * stride + offset);
                var p = new Vector3(F32(data, start), F32(data, start + 4), F32(data, start + 8));
                if (!Finite(p) || Math.Max(Math.Abs(p.X), Math.Max(Math.Abs(p.Y), Math.Abs(p.Z))) > 1e12f)
                    throw new InvalidDataException("Coordenada inválida o fuera de rango del visor.");
                vertices[i] = p;
            }

            int indexFormat = Int(root["m_IndexFormat"]);
            int elementBytes = indexFormat switch { 0 => 2, 1 => 4, _ => throw new NotSupportedException("Formato de índices desconocido.") };
            byte[] indexData = ByteData(root["m_IndexBuffer"], MaxIndices * 4);
            var indices = new List<int>();
            foreach (var sub in ArrayField(root["m_SubMeshes"]).Children)
            {
                if (Int(sub["topology"]) != 0) throw new NotSupportedException("Solo se admiten submallas de triángulos.");
                int first = Int(sub["firstByte"]), length = Count(sub["indexCount"], MaxIndices);
                int baseVertex = sub["baseVertex"].IsDummy ? 0 : Int(sub["baseVertex"]);
                if (first < 0 || baseVertex < 0 || first % elementBytes != 0 || length % 3 != 0 ||
                    (long)first + (long)length * elementBytes > indexData.Length || (long)indices.Count + length > MaxIndices)
                    throw new InvalidDataException("Rango de índices no válido.");
                for (int i = 0; i < length; i++)
                {
                    var span = indexData.AsSpan(first + i * elementBytes, elementBytes);
                    long index = (elementBytes == 2 ? BinaryPrimitives.ReadUInt16LittleEndian(span) :
                        BinaryPrimitives.ReadUInt32LittleEndian(span)) + (long)baseVertex;
                    if (index < 0 || index >= vertices.Length) throw new InvalidDataException("Índice fuera de rango.");
                    indices.Add((int)index);
                }
            }
            if (indices.Count == 0) throw new NotSupportedException("No hay triángulos compatibles.");
            return new MeshGeometry(vertices, indices.ToArray());
        }

        private static bool Finite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);
        private static float F32(byte[] b, int offset) => BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(offset, 4)));
        private static int Int(AssetTypeValueField f)
        {
            if (f.IsDummy || f.Value == null) throw new InvalidDataException("Campo numérico ausente.");
            return f.AsInt;
        }
        private static int Count(AssetTypeValueField f, int limit)
        {
            int n = Int(f);
            if (n < 0 || n > limit) throw new InvalidDataException("Tamaño fuera del límite.");
            return n;
        }
        private static AssetTypeValueField ArrayField(AssetTypeValueField f)
        {
            var a = f["Array"];
            if (a.IsDummy) throw new InvalidDataException("Array ausente.");
            return a;
        }
        private static byte[] ByteData(AssetTypeValueField f, int limit)
        {
            if (f.IsDummy) throw new InvalidDataException("Buffer ausente.");
            var a = f.Value?.ValueType == AssetValueType.ByteArray ? f : ArrayField(f);
            if (a.Value?.ValueType == AssetValueType.ByteArray)
            {
                if (a.AsByteArray.Length > limit) throw new InvalidDataException("Buffer demasiado grande.");
                return a.AsByteArray;
            }
            if (a.Children.Count > limit) throw new InvalidDataException("Buffer demasiado grande.");
            return a.Children.Select(x => checked((byte)x.AsInt)).ToArray();
        }

        public void ExportObj(Stream target) => MeshExport.Obj(Vertices, Triangles, target);
        public void ExportGltf(Stream target) => MeshExport.Gltf(Vertices, Triangles, target);
    }
}
