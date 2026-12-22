using AssetsTools.NET.Extra;
using AssetsTools.NET;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Media;
using Avalonia.Threading;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using UABEAvalonia.Studio;

namespace UABEAvalonia
{
    public partial class PropertyStudioWindow : Window
    {
        private sealed record ResourceItem(AssetContainer Container, string Label) { public override string ToString() => Label; }
        private AssetWorkspace? workspace;
        private ResourceHistory? history;
        private bool animation;
        private PropertyDraft? draft;
        private PropertyTrack? track;
        private readonly List<TextBox> inputs = new();
        private bool dirty;
        private DispatcherTimer? timer;
        public PropertyStudioWindow()
        {
            InitializeComponent();
            resources.SelectionChanged += (_, _) => LoadDraft();
            tracks.SelectionChanged += (_, _) => LoadTrack();
            keys.SelectionChanged += (_, _) => LoadKey();
            stageBtn.Click += (_, _) => Stage();
            applyDraft.Click += (_, _) => Apply();
            resetDraft.Click += (_, _) => LoadDraft();
            undoBtn.Click += (_, _) => History(true);
            redoBtn.Click += (_, _) => History(false);
            exitBtn.Click += (_, _) => Close();
            timeSlider.PropertyChanged += (_, e) => { if (e.Property == Slider.ValueProperty) UpdateTime(); };
            playBtn.Click += (_, _) => Play();
            Closed += (_, _) => Stop();
        }
        public PropertyStudioWindow(AssetWorkspace workspace, ResourceHistory history, bool animation) : this()
        {
            this.workspace = workspace; this.history = history; this.animation = animation;
            studioTitle.Text = animation ? "Editor de curvas de animación" : "Editor de materiales";
            trackLabel.Text = animation ? "Curvas editables" : "Propiedades guardadas";
            studioHint.Text = animation
                ? "Claves de curvas serializadas no comprimidas. La reproducción gráfica es lineal aproximada; no reproduce la malla ni calcula tangentes."
                : "Edita valores float y colores RGBA existentes. La vista de color no representa el shader completo.";
            var list = new List<ResourceItem>();
            foreach (var c in workspace.GetAssetsOfType(animation ? AssetClassID.AnimationClip : AssetClassID.Material))
            {
                AssetNameUtils.GetDisplayNameFast(workspace, c, false, out var name, out _);
                list.Add(new ResourceItem(c, $"{name} | {c.FileInstance.name} | {c.PathId}"));
            }
            resources.ItemsSource = list;
            resources.SelectedIndex = list.Count > 0 ? 0 : -1;
            LoadDraft();
        }

        private void LoadDraft()
        {
            Stop();
            draft = null; track = null; dirty = false;
            tracks.ItemsSource = null;
            if (workspace == null || resources.SelectedItem is not ResourceItem item)
            {
                propertyStatus.Text = "Selecciona un recurso.";
                LoadTrack(); return;
            }
            try
            {
                var c = workspace.GetAssetContainer(item.Container.FileInstance, 0, item.Container.PathId);
                if (c == null) throw new InvalidOperationException("Recurso no disponible.");
                draft = new PropertyDraft(workspace, c, animation);
                tracks.ItemsSource = draft.Tracks;
                tracks.SelectedIndex = draft.Tracks.Count > 0 ? 0 : -1;
                propertyStatus.Text = draft.Tracks.Count == 0
                    ? "No contiene propiedades/curvas compatibles con este editor."
                    : $"{draft.Tracks.Count} propiedades o curvas. Cambiar de recurso descarta las propuestas sin aplicar.";
            }
            catch (Exception ex) { propertyStatus.Text = "No compatible: " + ex.Message; }
            LoadTrack();
        }

        private void LoadTrack()
        {
            Stop();
            track = tracks.SelectedItem as PropertyTrack;
            keys.IsVisible = animation && track != null;
            curveBox.IsVisible = animation && track != null;
            keys.ItemsSource = track?.Times.Select((x,i) => $"Clave {i+1} · {Format(x)} s").ToList();
            keys.SelectedIndex = track != null ? 0 : -1;
            if (track?.IsAnimation == true)
            {
                timeSlider.Minimum = 0; timeSlider.Maximum = 1; timeSlider.Value = 0;
            }
            LoadKey();
        }

        private int Key => Math.Max(0, keys.SelectedIndex);
        private void LoadKey()
        {
            inputs.Clear(); fieldInputs.Children.Clear(); colorBox.IsVisible = false;
            if (track == null || Key >= track.Times.Length)
            {
                propertyName.Text = oldValues.Text = draftValues.Text = "";
                curveCanvas.Children.Clear(); stageBtn.IsEnabled = false;
                RefreshButtons(); return;
            }
            var values = track.Values(Key);
            propertyName.Text = track.Name;
            oldValues.Text = "Original: " + string.Join(" · ", track.Original[Key].Select(Format));
            draftValues.Text = "Propuesto: " + string.Join(" · ", values.Select(Format));
            for (int i = 0; i < track.Components.Length; i++)
            {
                fieldInputs.Children.Add(new TextBlock { Text = track.Components[i] });
                var input = new TextBox { Text = Format(values[i]), Watermark = "Número" };
                fieldInputs.Children.Add(input); inputs.Add(input);
            }
            if (track.IsColor)
            {
                byte Byte(float v) => (byte)Math.Clamp(Math.Round((double)v * 255), 0, 255);
                colorBox.Background = new SolidColorBrush(Color.FromArgb(Byte(values[3]), Byte(values[0]), Byte(values[1]), Byte(values[2])));
                colorBox.IsVisible = true;
            }
            if (track.IsAnimation) DrawCurve();
            stageBtn.IsEnabled = true; RefreshButtons();
        }

        private void Stage()
        {
            if (draft == null || track == null) return;
            try
            {
                draft.Stage(track, Key, inputs.Select(x => x.Text ?? "").ToArray());
                dirty = true;
                LoadKey();
                propertyStatus.Text = "Vista previa preparada. Pulsa Aplicar propuesta para guardar los valores en la sesión.";
            }
            catch (Exception ex) { propertyStatus.Text = ex.Message; }
        }

        private void Apply()
        {
            if (draft == null || history == null || !dirty) return;
            try
            {
                history.Apply(animation ? "Editar claves de animación" : "Editar material", new[] { draft.BuildChange() });
                LoadDraft();
                propertyStatus.Text = "Propuesta procesada en UABEA. Guarda el archivo desde la ventana de recursos.";
            }
            catch (Exception ex) { propertyStatus.Text = ex.Message; }
        }
        private void History(bool back)
        {
            if (history == null) return;
            try
            {
                string result = back ? history.Undo() : history.Redo();
                LoadDraft(); propertyStatus.Text = result;
            }
            catch (Exception ex) { propertyStatus.Text = ex.Message; }
        }
        private void RefreshButtons()
        {
            applyDraft.IsEnabled = draft != null && dirty;
            undoBtn.IsEnabled = history?.CanUndo == true;
            redoBtn.IsEnabled = history?.CanRedo == true;
        }
        private void DrawCurve()
        {
            curveCanvas.Children.Clear();
            if (track == null || !track.IsAnimation) return;
            int count = track.Times.Length;
            var original = track.Original.Select(v => (double)v[0]).ToArray();
            var current = Enumerable.Range(0, count).Select(i => (double)track.Values(i)[0]).ToArray();
            double min = Math.Min(current.Min(), original.Min()), max = Math.Max(current.Max(), original.Max());
            if (max - min < 1e-12) { min -= 1; max += 1; }
            double start = track.Times[0], duration = Math.Max(1e-12, (double)track.Times[^1] - start);
            Point P(int i, double value) => new(8 + 334 * (((double)track.Times[i] - start) / duration),
                8 + 134 * (1 - (value - min)/(max-min)));
            void Draw(double[] values, string color)
            {
                var brush = new SolidColorBrush(Color.Parse(color));
                int stride = Math.Max(1, (count+499)/500);
                int previous = 0;
                for (int i = stride; i < count; i += stride)
                {
                    curveCanvas.Children.Add(new Line { StartPoint = P(previous, values[previous]), EndPoint = P(i, values[i]), Stroke = brush, StrokeThickness=2 });
                    previous = i;
                }
                if (previous != count - 1)
                    curveCanvas.Children.Add(new Line { StartPoint = P(previous, values[previous]), EndPoint = P(count-1, values[^1]), Stroke=brush, StrokeThickness=2 });
                if (count == 1)
                {
                    var dot = new Ellipse { Width=6, Height=6, Fill=brush };
                    Canvas.SetLeft(dot, P(0,values[0]).X-3); Canvas.SetTop(dot, P(0,values[0]).Y-3);
                    curveCanvas.Children.Add(dot);
                }
            }
            Draw(original, "#83919D"); Draw(current, "#329EEA");
            UpdateTime();
        }
        private void UpdateTime()
        {
            if (track == null || !track.IsAnimation) return;
            double t = track.Times[0] + ((double)track.Times[^1]-track.Times[0]) * timeSlider.Value;
            int i = Array.BinarySearch(track.Times, (float)t);
            if (i < 0) i = Math.Clamp(~i-1, 0, track.Times.Length-1);
            int j = Math.Min(i+1, track.Times.Length-1);
            double f = j == i ? 0 : Math.Clamp((t-track.Times[i])/((double)track.Times[j]-track.Times[i]),0,1);
            var a = track.Values(i); var b = track.Values(j);
            timeReadout.Text = $"{t:0.000} s · " + string.Join(" · ", a.Select((v,k) => $"{track.Components[k]} {v + ((double)b[k]-v)*f:0.#####}"));
        }
        private void Play()
        {
            if (timer != null) { Stop(); return; }
            if (track == null || track.Times.Length < 2) return;
            double length = Math.Max(.1, (double)track.Times[^1] - track.Times[0]);
            timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
            timer.Tick += (_, _) =>
            {
                timeSlider.Value = Math.Min(1, timeSlider.Value + .03 / length);
                if (timeSlider.Value >= 1) Stop();
            };
            timeSlider.Value = 0; playBtn.Content = "Detener"; timer.Start();
        }
        private void Stop()
        {
            timer?.Stop(); timer = null; playBtn.Content = "Reproducir curva";
        }
        private static string Format(float f) => f.ToString("G9", CultureInfo.InvariantCulture);
    }
}
