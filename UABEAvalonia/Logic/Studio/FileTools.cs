using Avalonia.Controls;
using Avalonia.Platform.Storage;
using System;
using System.IO;
using System.Security.Cryptography;
using System.Threading.Tasks;

namespace UABEAvalonia.Studio
{
    public static class FileTools
    {
        public static async Task Backup(Window owner, string? original)
        {
            try
            {
                if (original == null || !File.Exists(original))
                {
                    await MessageBoxUtil.ShowDialog(owner, "Copia de seguridad", "Abre un documento guardado en disco para copiarlo.");
                    return;
                }
                var target = await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
                {
                    Title = "Crear copia de seguridad del archivo en disco",
                    SuggestedFileName = Path.GetFileName(original) + ".backup"
                });
                string? path = FileDialogUtils.GetSaveFileDialogFile(target);
                if (path == null) return;
                if (string.Equals(Path.GetFullPath(original), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Selecciona un nombre distinto del original.");
                // A backup never overwrites an existing document.
                await using var source = new FileStream(original, FileMode.Open, FileAccess.Read, FileShare.Read);
                await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                await source.CopyToAsync(output);
                await output.FlushAsync();
                await MessageBoxUtil.ShowDialog(owner, "Copia guardada", $"Copia del archivo en disco guardada en:\n{path}\nNo incluye cambios aún sin guardar en UABEA.");
            }
            catch (Exception ex) { await MessageBoxUtil.ShowDialog(owner, "No se pudo crear la copia", ex.Message); }
        }

        public sealed record Difference(long SizeA, long SizeB, long DifferentBytes, long? FirstDifferent, string ShaA, string ShaB);
        public static Difference Compare(string a, string b)
        {
            using var first = File.OpenRead(a);
            using var second = File.OpenRead(b);
            using var hashA = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            using var hashB = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var left = new byte[65536]; var right = new byte[65536];
            long offset = 0, diff = 0;
            long? firstDiff = null;
            while (true)
            {
                int n = Fill(first,left), m = Fill(second,right);
                if (n == 0 && m == 0) break;
                hashA.AppendData(left,0,n); hashB.AppendData(right,0,m);
                int common = Math.Min(n,m);
                for (int i=0; i<common; i++)
                    if (left[i]!=right[i]) { diff++; firstDiff ??= offset+i; }
                if (n!=m) { diff+=Math.Abs(n-m); firstDiff ??= offset+common; }
                offset += Math.Max(n,m);
            }
            return new Difference(first.Length, second.Length, diff, firstDiff,
                Convert.ToHexString(hashA.GetHashAndReset()), Convert.ToHexString(hashB.GetHashAndReset()));
        }
        private static int Fill(Stream stream, byte[] buffer)
        {
            int count = 0;
            while (count < buffer.Length)
            {
                int n = stream.Read(buffer, count, buffer.Length-count);
                if (n == 0) break;
                count += n;
            }
            return count;
        }

        public static async Task CompareDialog(Window owner)
        {
            try
            {
                var firstPick = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Comparar: selecciona el archivo original", AllowMultiple = false });
                var paths = FileDialogUtils.GetOpenFileDialogFiles(firstPick);
                if (paths.Length == 0) return;
                var secondPick = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Comparar: selecciona el segundo archivo", AllowMultiple = false });
                var paths2 = FileDialogUtils.GetOpenFileDialogFiles(secondPick);
                if (paths2.Length == 0) return;
                var result = await Task.Run(() => Compare(paths[0],paths2[0]));
                string first = result.FirstDifferent.HasValue ? $"0x{result.FirstDifferent.Value:X}" : "Ninguna";
                await MessageBoxUtil.ShowDialog(owner, "Comparación binaria de archivos",
                    $"{Path.GetFileName(paths[0])}: {result.SizeA:N0} bytes\n{Path.GetFileName(paths2[0])}: {result.SizeB:N0} bytes\n" +
                    $"Bytes distintos por posición (incluidas diferencias de tamaño): {result.DifferentBytes:N0}\nPrimera diferencia: {first}\n" +
                    $"SHA-256 original: {result.ShaA}\nSHA-256 segundo: {result.ShaB}\n\n" +
                    "Comparación del contenido binario; no interpreta cambios de estructura, compresión ni semántica Unity.");
            }
            catch (Exception ex) { await MessageBoxUtil.ShowDialog(owner, "Error de comparación", ex.Message); }
        }

        public static async Task CompareSelected(Window owner, AssetContainer a, AssetContainer b)
        {
            try
            {
                byte[] left = ResourceHistory.Bytes(a);
                byte[] right = ResourceHistory.Bytes(b);
                long count = Math.Abs((long)left.Length-right.Length);
                int? first = null;
                for (int i=0;i<Math.Min(left.Length,right.Length);i++)
                    if (left[i]!=right[i]) { count++; first ??= i; }
                if (left.Length!=right.Length) first ??= Math.Min(left.Length,right.Length);
                await MessageBoxUtil.ShowDialog(owner, "Comparación de recursos",
                    $"{a.FileInstance.name} · {a.PathId} · {left.Length:N0} bytes\n{b.FileInstance.name} · {b.PathId} · {right.Length:N0} bytes\n" +
                    $"Bytes distintos: {count:N0}\nPrimera diferencia: {(first.HasValue ? $"0x{first.Value:X}" : "Ninguna")}\n" +
                    $"SHA-256 A: {Convert.ToHexString(SHA256.HashData(left))}\nSHA-256 B: {Convert.ToHexString(SHA256.HashData(right))}");
            }
            catch (Exception ex) { await MessageBoxUtil.ShowDialog(owner, "Error de comparación", ex.Message); }
        }
    }
}
