using AssetsTools.NET.Extra;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using AssetsTools.NET;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using UABEAvalonia.Studio;

namespace UABEAvalonia
{
    public partial class ModelStudioWindow : Window
    {
        private sealed record MeshItem(AssetContainer Container, string Label) { public override string ToString() => Label; }
        private AssetWorkspace? workspace;
        private List<MeshItem> items = new();
        private MeshGeometry? geometry;
        public ModelStudioWindow()
        {
            InitializeComponent();
            meshSearch.TextChanged += (_, _) => Filter();
            meshList.SelectionChanged += (_, _) => LoadMesh();
            closeStudio.Click += (_, _) => Close();
            resetView.Click += (_, _) => meshView.ResetView();
            exportObj.Click += async (_, _) => await Export(false);
            exportGltf.Click += async (_, _) => await Export(true);
        }
        public ModelStudioWindow(AssetWorkspace workspace) : this()
        {
            this.workspace = workspace;
            foreach (var c in workspace.GetAssetsOfType(AssetClassID.Mesh))
            {
                AssetNameUtils.GetDisplayNameFast(workspace, c, false, out var name, out _);
                items.Add(new MeshItem(c, $"{name} | {c.FileInstance.name} | {c.PathId}"));
            }
            Filter();
        }
        private void Filter()
        {
            string query = meshSearch.Text?.Trim() ?? "";
            var filtered = items.Where(x => x.Label.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();
            meshList.ItemsSource = filtered;
            meshList.SelectedIndex = filtered.Count > 0 ? 0 : -1;
            LoadMesh();
        }
        private void LoadMesh()
        {
            geometry = null; meshView.SetMesh(null); exportObj.IsEnabled = exportGltf.IsEnabled = false;
            if (workspace == null || meshList.SelectedItem is not MeshItem item)
            { meshStatus.Text = "Selecciona una malla compatible."; return; }
            try
            {
                var c = workspace.GetAssetContainer(item.Container.FileInstance, 0, item.Container.PathId)
                    ?? throw new InvalidDataException("Malla no disponible.");
                geometry = MeshGeometry.Load(workspace, c);
                meshView.SetMesh(geometry);
                exportObj.IsEnabled = exportGltf.IsEnabled = true;
                meshStatus.Text = $"{geometry.Vertices.Length:N0} vértices · {geometry.Triangles.Length/3:N0} triángulos. Vista alámbrica; se simplifica solo el dibujo de mallas grandes. Exportación de geometría sin piel, texturas, UV ni animaciones.";
            }
            catch (Exception ex) { meshStatus.Text = ex.Message; }
        }
        private async Task Export(bool gltf)
        {
            if (geometry == null) return;
            var export = geometry;
            string extension = gltf ? "gltf" : "obj";
            try
            {
                var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
                {
                    Title = "Exportar geometría", SuggestedFileName = "modelo." + extension,
                    DefaultExtension = extension,
                    FileTypeChoices = new[] { new FilePickerFileType(extension.ToUpperInvariant()) { Patterns = new[] { "*." + extension } } }
                });
                var path = FileDialogUtils.GetSaveFileDialogFile(file);
                if (path == null) return;
                using var stream = File.Open(path, FileMode.Create);
                if (gltf) export.ExportGltf(stream); else export.ExportObj(stream);
                meshStatus.Text = "Geometría exportada: " + Path.GetFileName(path);
            }
            catch (Exception ex) { meshStatus.Text = "Error al exportar: " + ex.Message; }
        }
    }
}
