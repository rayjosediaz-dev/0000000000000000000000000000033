using System;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Text.Json;

namespace UABEAvalonia.Studio
{
    public static class MeshExport
    {
        private static void Validate(Vector3[] vertices, int[] indices)
        {
            if (vertices.Length == 0 || indices.Length == 0 || indices.Length % 3 != 0 ||
                indices.Any(i => i < 0 || i >= vertices.Length) ||
                vertices.Any(p => !float.IsFinite(p.X) || !float.IsFinite(p.Y) || !float.IsFinite(p.Z)))
                throw new InvalidDataException("Geometría no válida.");
        }
        public static void Obj(Vector3[] vertices, int[] triangles, Stream target)
        {
            Validate(vertices,triangles);
            using var w = new StreamWriter(target, new UTF8Encoding(false), 8192, true);
            w.WriteLine("# UABEA Studio - geometry only");
            foreach (var p in vertices)
                w.WriteLine(FormattableString.Invariant($"v {p.X:G9} {p.Y:G9} {-p.Z:G9}"));
            for (int i = 0; i < triangles.Length; i += 3)
                w.WriteLine($"f {triangles[i]+1} {triangles[i+2]+1} {triangles[i+1]+1}");
        }

        public static void Gltf(Vector3[] vertices, int[] triangles, Stream target)
        {
            Validate(vertices,triangles);
            using var buffer = new MemoryStream();
            using var w = new BinaryWriter(buffer, Encoding.UTF8, true);
            var min = new Vector3(float.PositiveInfinity);
            var max = new Vector3(float.NegativeInfinity);
            foreach (var vertex in vertices)
            {
                var p = new Vector3(vertex.X, vertex.Y, -vertex.Z);
                min = Vector3.Min(min,p); max = Vector3.Max(max,p);
                w.Write(p.X); w.Write(p.Y); w.Write(p.Z);
            }
            int vertexLength = checked((int)buffer.Length);
            for (int i = 0; i < triangles.Length; i += 3)
            {
                w.Write((uint)triangles[i]); w.Write((uint)triangles[i+2]); w.Write((uint)triangles[i+1]);
            }
            w.Flush();
            int length = checked((int)buffer.Length);

            // Explicit writer avoids runtime reflection and works with native AOT.
            using var json = new Utf8JsonWriter(target,new JsonWriterOptions { Indented=true });
            json.WriteStartObject();
            json.WriteStartObject("asset");
            json.WriteString("version","2.0"); json.WriteString("generator","UABEA Studio");
            json.WriteEndObject();
            json.WriteNumber("scene",0);
            json.WriteStartArray("scenes"); json.WriteStartObject();
            json.WriteStartArray("nodes"); json.WriteNumberValue(0); json.WriteEndArray();
            json.WriteEndObject(); json.WriteEndArray();
            json.WriteStartArray("nodes"); json.WriteStartObject(); json.WriteNumber("mesh",0); json.WriteEndObject(); json.WriteEndArray();
            json.WriteStartArray("meshes"); json.WriteStartObject();
            json.WriteStartArray("primitives"); json.WriteStartObject();
            json.WriteStartObject("attributes"); json.WriteNumber("POSITION",0); json.WriteEndObject();
            json.WriteNumber("indices",1); json.WriteNumber("mode",4);
            json.WriteEndObject(); json.WriteEndArray(); json.WriteEndObject(); json.WriteEndArray();
            json.WriteStartArray("buffers"); json.WriteStartObject();
            json.WriteNumber("byteLength",length); json.WriteString("uri","data:application/octet-stream;base64,"+Convert.ToBase64String(buffer.ToArray()));
            json.WriteEndObject(); json.WriteEndArray();
            json.WriteStartArray("bufferViews");
            View(0,vertexLength,34962); View(vertexLength,length-vertexLength,34963);
            json.WriteEndArray();
            json.WriteStartArray("accessors");
            json.WriteStartObject(); json.WriteNumber("bufferView",0); json.WriteNumber("byteOffset",0);
            json.WriteNumber("componentType",5126); json.WriteNumber("count",vertices.Length); json.WriteString("type","VEC3");
            Vector("min",min); Vector("max",max); json.WriteEndObject();
            json.WriteStartObject(); json.WriteNumber("bufferView",1); json.WriteNumber("byteOffset",0);
            json.WriteNumber("componentType",5125); json.WriteNumber("count",triangles.Length); json.WriteString("type","SCALAR");
            json.WriteStartArray("min"); json.WriteNumberValue(triangles.Min()); json.WriteEndArray();
            json.WriteStartArray("max"); json.WriteNumberValue(triangles.Max()); json.WriteEndArray();
            json.WriteEndObject(); json.WriteEndArray();
            json.WriteEndObject(); json.Flush();

            void View(int offset,int size,int kind)
            {
                json.WriteStartObject(); json.WriteNumber("buffer",0); json.WriteNumber("byteOffset",offset);
                json.WriteNumber("byteLength",size); json.WriteNumber("target",kind); json.WriteEndObject();
            }
            void Vector(string property,Vector3 v)
            {
                json.WriteStartArray(property); json.WriteNumberValue(v.X); json.WriteNumberValue(v.Y); json.WriteNumberValue(v.Z); json.WriteEndArray();
            }
        }
    }
}
