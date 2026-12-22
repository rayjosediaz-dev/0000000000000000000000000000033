using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Media;
using Avalonia.Threading;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using UABEAvalonia.BoneEditor;

namespace UABEAvalonia
{
    public partial class BoneEditorWindow : Window
    {
        private BoneWorkspace? editor;
        private BoneEntry? selected;
        private BoneEditSnapshot? snapshot;
        private BonePose? pending;
        private BonePose? shownPose;
        private const string AllModels = "Todos los modelos";
        private readonly List<BonePlan> group = new();
        private sealed record ParentChoice(int? Hash, string Display)
        {
            public override string ToString() => Display;
        }
        private readonly Dictionary<string, int> parentByModel = new();
        private bool updatingParentChoices, updatingList, showProposal;
        private int? shownParent;
        private IReadOnlyList<SkeletonJoint> actualRig = Array.Empty<SkeletonJoint>();
        private IReadOnlyList<SkeletonJoint> proposedRig = Array.Empty<SkeletonJoint>();
        private IReadOnlyList<BoneEntry> VisibleRig() => selected == null ? Array.Empty<BoneEntry>() :
            bones.Where(b => b.ModelGroup == selected.ModelGroup).ToList();
        private Dictionary<BoneEntry, BonePose> ProposedPoses() => group.ToDictionary(e => e.Entry, e => e.Next);
        private Dictionary<BoneEntry, int> ProposedParents() => group.Where(e => e.NextParent.HasValue)
            .ToDictionary(e => e.Entry, e => e.NextParent!.Value);
        private List<BoneEntry> SelectedBones() => boneList.SelectedItems?.OfType<BoneEntry>().ToList() ??
            (selected == null ? new List<BoneEntry>() : new List<BoneEntry> { selected });
        private IReadOnlyList<BoneEntry> bones = Array.Empty<BoneEntry>();

        public BoneEditorWindow()
        {
            InitializeComponent();
            searchBox.TextChanged += (_, _) => Filter();
            modelBox.SelectionChanged += (_, _) => Filter();
            boneList.SelectionChanged += (_, _) => { if (!updatingList) SelectBone(); };
            parentChoiceBox.SelectionChanged += (_, _) => ParentChoiceChanged();
            rigViewport.JointSelected += PickJoint;
            showActualBtn.Click += (_, _) => { showProposal = false; DisplayViewport(false); };
            showPreviewBtn.Click += (_, _) => { showProposal = true; DisplayViewport(false); };
            resetViewBtn.Click += (_, _) => rigViewport.ResetView();
            instructionBox.TextChanged += (_, _) => ClearPreview();
            previewButton.Click += (_, _) => Preview(false);
            restoreButton.Click += (_, _) => Preview(true);
            discardButton.Click += (_, _) => ClearPreview();
            applyButton.Click += (_, _) => Apply();
            closeButton.Click += (_, _) => Close();
            rescanButton.Click += (_, _) => Scan();
            skeletonButton.Click += async (_, _) =>
            {
                if (editor == null || bones.Count == 0) return;
                var picked = await new SkeletonStudioWindow(editor, VisibleRig(), ProposedPoses(), selected, ProposedParents()).ShowDialog<BoneEntry?>(this);
                if (picked != null) PickJoint(picked);
            };
            undoButton.Click += (_, _) => History(true);
            redoButton.Click += (_, _) => History(false);
            SetEnabled(false);
        }

        public BoneEditorWindow(BoneWorkspace editor, bool fromBundle, BoneScan? initialScan = null) : this()
        {
            this.editor = editor;
            saveHint.Text = fromBundle
                ? "Para guardar: vuelve a Recursos, elige Archivo → Guardar, cierra esa ventana y guarda el bundle desde Archivo → Guardar como."
                : "Para guardar una copia: vuelve a Recursos y elige Archivo → Guardar como.";
            Opened += (_, _) => Dispatcher.UIThread.Post(() =>
            {
                if (initialScan == null) Scan(); else DisplayScan(initialScan);
            }, DispatcherPriority.Background);
        }

        private void Scan()
        {
            if (editor == null)
                return;
            try
            {
                ClearPreview();
                DisplayScan(editor.Scan());
            }
            catch (Exception ex)
            {
                bones = Array.Empty<BoneEntry>();
                Filter();
                scanStatus.Text = "No se pudo detectar los huesos: " + ex.Message;
            }
        }

        private void DisplayScan(BoneScan scan)
        {
            bones = scan.Bones;
            foreach (var cfg in parentByModel.ToList())
                if (!bones.Any(b => b.IsUma && b.ModelGroup == cfg.Key && b.InlineHash == cfg.Value))
                    parentByModel.Remove(cfg.Key);
            int editable = bones.Count(b => b.Editable);
            scanStatus.Text = $"{bones.Count} huesos · {scan.UmaModels} modelos UMA · {scan.Renderers} mallas Unity.\n" +
                $"{editable} editables · {bones.Count - editable} solo lectura.";
            if (scan.UnresolvedReferences != 0 || scan.UnsupportedRenderers != 0)
                scanStatus.Text += $"\n{scan.UnresolvedReferences} referencias omitidas, {scan.UnsupportedRenderers} mallas no compatibles.";
            if (scan.UnreadableScripts > 0 || scan.InvalidUma > 0)
                scanStatus.Text += $"\n{scan.UnreadableScripts} scripts sin datos legibles · {scan.InvalidUma} modelos UMA incompatibles.";
            if (scan.ScanLimited) scanStatus.Text += "\nSe alcanzó el límite de análisis; abre un archivo más pequeño.";
            if (bones.Count == 0) scanStatus.Text += "\nNo hay huesos con estructura compatible en los archivos cargados.";
            string? previous = modelBox.SelectedItem as string;
            var models = new[] { AllModels }.Concat(bones.Select(b => b.ModelGroup).Distinct()).ToList();
            modelBox.ItemsSource = models;
            modelBox.SelectedItem = previous != null && models.Contains(previous) ? previous : AllModels;
            Filter();
        }

        private void Filter(BoneEntry? preferred = null)
        {
            if (updatingList) return;
            var keep = preferred ?? selected;
            string query = (searchBox.Text ?? "").Trim();
            string? model = modelBox.SelectedItem as string;
            var filtered = bones.Where(b => (model == null || model == AllModels || b.ModelGroup == model) &&
                b.ToString().Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();
            updatingList = true;
            try
            {
                boneList.ItemsSource = filtered;
                boneList.SelectedItem = keep != null && filtered.Contains(keep) ? keep : filtered.FirstOrDefault();
            }
            finally { updatingList = false; }
            SelectBone();
        }

        private void SelectBone()
        {
            selected = boneList.SelectedItems?.OfType<BoneEntry>().FirstOrDefault() ?? boneList.SelectedItem as BoneEntry;
            group.Clear();
            batchPreview.IsVisible = false;
            groupLabel.Text = $"{SelectedBones().Count} huesos seleccionados. La tabla muestra el primero.";
            snapshot = null;
            shownPose = null;
            shownParent = null;
            pending = null;
            showProposal = false;
            SetEnabled(false);

            if (selected == null || editor == null)
            {
                selectedName.Text = "Selecciona un hueso";
                selectedId.Text = "";
                originalPosition.Text = originalRotation.Text = originalScale.Text = "—";
                currentPosition.Text = currentRotation.Text = currentScale.Text = "—";
                SetProposed(null);
                originalParent.Text = currentParent.Text = proposedParent.Text = "—";
                UpdateParentChoices();
                RefreshRig();
                editStatus.Text = "Selecciona un recurso de la lista.";
                return;
            }

            selectedName.Text = selected.Name;
            selectedId.Text = $"{selected.ModelGroup} · {(selected.IsUma ? "UMA" : "Transform")} · Path ID {selected.PathId}";
            try
            {
                var baseline = editor.Original(selected);
                var current = editor.ReadCurrent(selected);
                shownParent = current.Parent;
                originalParent.Text = ParentText(editor.OriginalParent(selected));
                currentParent.Text = ParentText(current.Parent);
                string? reason = selected.ReadOnlyReason;
                if (SelectedBones().All(b => b.Editable))
                {
                    try { snapshot = editor.ReadSnapshot(selected); }
                    catch (Exception ex) { reason = ex.Message; }
                }
                originalPosition.Text = Format(baseline.Position);
                originalRotation.Text = Format(baseline.Rotation);
                originalScale.Text = Format(baseline.Scale);
                ShowCurrent(current.Pose);
                SetProposed(null);
                SetEnabled(snapshot != null);
                editStatus.Text = snapshot != null ? "Escribe una instrucción o prepara la restauración." :
                    (reason ?? "La selección incluye huesos de solo lectura.");
            }
            catch (Exception ex)
            {
                originalPosition.Text = originalRotation.Text = originalScale.Text = "—";
                currentPosition.Text = currentRotation.Text = currentScale.Text = "—";
                SetProposed(null);
                originalParent.Text = currentParent.Text = proposedParent.Text = "—";
                editStatus.Text = "No se puede leer este hueso: " + ex.Message;
            }
            UpdateParentChoices();
            RefreshRig();
        }

        private static string ParentText(int? hash) => hash?.ToString(CultureInfo.InvariantCulture) ?? "—";
        private void PickJoint(BoneEntry entry)
        {
            if (selected == entry) return;
            updatingList = true;
            try
            {
                // Changing the selection discards the pending change; selection is always explicit.
                searchBox.Text = "";
                modelBox.SelectedItem = entry.ModelGroup;
            }
            finally { updatingList = false; }
            Filter(entry);
        }

        private void UpdateParentChoices()
        {
            updatingParentChoices = true;
            try
            {
                var choices = new List<ParentChoice> { new(null, "Conservar padre actual") };
                bool compatible = selected != null && selected.IsUma && SelectedBones().All(b =>
                    b.IsUma && b.Editable && b.ModelGroup == selected.ModelGroup);
                if (compatible)
                    choices.AddRange(VisibleRig().Select(b => new ParentChoice(b.InlineHash, $"{b.Name} · {b.InlineHash}")));
                parentChoiceBox.ItemsSource = choices;
                if (compatible && selected != null && parentByModel.TryGetValue(selected.ModelGroup, out int hash))
                {
                    var match = choices.FirstOrDefault(c => c.Hash == hash);
                    parentChoiceBox.SelectedItem = match ?? choices[0];
                    if (match == null) parentByModel.Remove(selected.ModelGroup);
                }
                else parentChoiceBox.SelectedItem = choices[0];
                parentChoiceBox.IsEnabled = compatible;
                parentStatus.Text = compatible ?
                    (parentChoiceBox.SelectedItem is ParentChoice choice && choice.Hash.HasValue
                        ? "Padre configurado para este modelo. Se comprobará la jerarquía completa al previsualizar."
                        : "Sin padre nuevo seleccionado. La jerarquía se mantiene.")
                    : "Selecciona huesos editables de un único modelo UMA.";
            }
            finally { updatingParentChoices = false; }
        }
        private void ParentChoiceChanged()
        {
            if (updatingParentChoices || selected == null || !selected.IsUma ||
                parentChoiceBox.SelectedItem is not ParentChoice choice) return;
            if (choice.Hash.HasValue) parentByModel[selected.ModelGroup] = choice.Hash.Value;
            else parentByModel.Remove(selected.ModelGroup);
            ClearPreview();
            parentStatus.Text = choice.Hash.HasValue ?
                "Se incluye en las modificaciones de este modelo. Se conservan las coordenadas locales; revisa la posición global."
                : "Se conservará el padre actual.";
        }
        private void RefreshRig()
        {
            if (editor == null || selected == null)
            {
                actualRig = Array.Empty<SkeletonJoint>();
                proposedRig = Array.Empty<SkeletonJoint>();
            }
            else
            {
                var visible = VisibleRig();
                actualRig = editor.BuildSkeleton(visible);
                proposedRig = group.Count > 0 ? editor.BuildSkeleton(visible, ProposedPoses(), ProposedParents()) : actualRig;
            }
            DisplayViewport(true);
        }
        private void DisplayViewport(bool reset)
        {
            var joints = showProposal && group.Count > 0 ? proposedRig : actualRig;
            var framing = actualRig.Concat(proposedRig).Select(j => j.Position);
            rigViewport.SetSkeleton(joints, selected, framing, reset);
            viewportEmpty.IsVisible = joints.Count == 0;
            viewportStatus.Text = selected == null ? "Sin modelo seleccionado" :
                $"{joints.Count} articulaciones · {(showProposal && group.Count > 0 ? "Propuesto" : "Actual")}";
            showActualBtn.IsEnabled = actualRig.Count > 0;
            showPreviewBtn.IsEnabled = group.Count > 0 && proposedRig.Count > 0;
            resetViewBtn.IsEnabled = joints.Count > 0;
        }

        private void SetEnabled(bool available)
        {
            instructionBox.IsEnabled = available;
            previewButton.IsEnabled = available;
            restoreButton.IsEnabled = available;
            discardButton.IsEnabled = available && pending.HasValue;
            applyButton.IsEnabled = available && group.Any(e => e.HasChange);
            skeletonButton.IsEnabled = editor != null && bones.Count > 0;
            undoButton.IsEnabled = editor?.History.CanUndo == true;
            redoButton.IsEnabled = editor?.History.CanRedo == true;
        }

        private void ShowCurrent(BonePose pose)
        {
            shownPose = pose;
            currentPosition.Text = Format(pose.Position);
            currentRotation.Text = Format(pose.Rotation);
            currentScale.Text = Format(pose.Scale);
        }

        private void SetProposed(BonePose? pose)
        {
            proposedPosition.Text = pose.HasValue ? Format(pose.Value.Position) : "—";
            proposedRotation.Text = pose.HasValue ? Format(pose.Value.Rotation) : "—";
            proposedScale.Text = pose.HasValue ? Format(pose.Value.Scale) : "—";

            proposedPosition.FontWeight = pose.HasValue && snapshot != null && pose.Value.Position != snapshot.Pose.Position
                ? Avalonia.Media.FontWeight.Bold : Avalonia.Media.FontWeight.Normal;
            proposedRotation.FontWeight = pose.HasValue && snapshot != null && pose.Value.Rotation != snapshot.Pose.Rotation
                ? Avalonia.Media.FontWeight.Bold : Avalonia.Media.FontWeight.Normal;
            proposedScale.FontWeight = pose.HasValue && snapshot != null && pose.Value.Scale != snapshot.Pose.Scale
                ? Avalonia.Media.FontWeight.Bold : Avalonia.Media.FontWeight.Normal;
            proposedParent.Text = pose.HasValue && group.Count > 0 ? ParentText(group[0].NextParent ?? shownParent) : "—";
            DrawPoses(shownPose, pose);

        }

        private void ClearPreview()
        {
            bool hadPreview = group.Count > 0 || pending.HasValue;
            group.Clear();
            batchPreview.IsVisible = false;
            pending = null;
            SetProposed(null);
            SetEnabled(snapshot != null);
            if (hadPreview)
            {
                showProposal = false;
                proposedRig = actualRig;
                DisplayViewport(true);
                editStatus.Text = "Vista previa descartada. No se aplicaron cambios.";
            }
        }

        private void Preview(bool restore)
        {
            ClearPreview();
            if (selected == null || editor == null || !SelectedBones().All(b => b.Editable))
                return;
            try
            {
                string message = restore ? "Restauración de los valores originales." : "";
                var planned = new List<BonePlan>();
                var targets = SelectedBones();
                if (!restore && targets.Select(b => b.ModelGroup).Distinct().Count() > 1 &&
                    targets.Any(b => b.IsUma && parentByModel.ContainsKey(b.ModelGroup)))
                    throw new InvalidOperationException("Para aplicar padres configurados selecciona huesos de un solo modelo.");
                if (targets.Count > 500) throw new InvalidOperationException("Selecciona como máximo 500 huesos por operación.");
                var snapshots = editor.ReadSnapshots(targets);
                foreach (var entry in targets)
                {
                    var before = snapshots[entry];
                    BonePose next;
                    if (restore) next = editor.Original(entry);
                    else if (!BoneCommands.TryPreviewSeries(instructionBox.Text, before.Pose, out next, out message))
                    {
                        editStatus.Text = message;
                        return;
                    }
                    int? parent = before.ParentHash;
                    if (entry.IsUma)
                    {
                        if (restore) parent = editor.OriginalParent(entry);
                        else if (parentByModel.TryGetValue(entry.ModelGroup, out int configured)) parent = configured;
                    }
                    planned.Add(new BonePlan(entry, before, next, parent));
                }
                if (planned.Count == 0) return;
                // Serializes a detached copy for validation; no resource replacer is created here.
                int count = editor.ValidatePreview(planned);
                group.AddRange(planned);
                var first = planned[0];
                snapshot = first.Before;
                pending = first.Next;
                shownParent = snapshot.ParentHash;
                currentParent.Text = ParentText(shownParent);
                ShowCurrent(snapshot.Pose);
                SetProposed(pending);
                batchPreview.IsVisible = planned.Count > 1;
                batchPreview.Text = string.Join("\n\n", planned.Select(e =>
                    $"{e.Entry}\nP: {Short(e.Before.Pose.Position)} → {Short(e.Next.Position)}\nR: {Short(e.Before.Pose.Rotation)} → {Short(e.Next.Rotation)}\nS: {Short(e.Before.Pose.Scale)} → {Short(e.Next.Scale)}" +
                    $"\nPadre: {ParentText(e.Before.ParentHash)} → {ParentText(e.NextParent ?? e.Before.ParentHash)}"));
                SetEnabled(true);
                showProposal = true;
                RefreshRig();
                editStatus.Text = $"{message} {count} cambios validados · {planned.Count} huesos en la vista previa.";
                parentStatus.Text = planned.Any(e => e.NextParent != e.Before.ParentHash) ?
                    "Jerarquía validada. Comprueba la posición y aplica solo si es correcta." : "Sin cambios de padre.";
            }
            catch (Exception ex)
            {
                ClearPreview();
                SelectBone();
                editStatus.Text = "No se pudo preparar la vista previa: " + ex.Message;
            }
        }

        private void Apply()
        {
            if (editor == null || group.Count == 0)
                return;

            try
            {
                int changed = editor.ApplyBatch(group, "Edición de huesos");
                SelectBone();
                editStatus.Text = changed > 0
                    ? $"{changed} huesos modificados. Aún debes guardar el archivo."
                    : "No había cambios que aplicar.";
            }
            catch (Exception ex)
            {
                SelectBone();
                editStatus.Text = "No se pudo aplicar: " + ex.Message;
            }
        }

        private void History(bool back)
        {
            if (editor == null) return;
            try
            {
                string message = back ? editor.History.Undo() : editor.History.Redo();
                SelectBone();
                editStatus.Text = message + " · " + editor.History.Description;
            }
            catch (Exception ex) { editStatus.Text = ex.Message; }
        }
        private static string Short(Vector3 v) => $"({F(v.X)}, {F(v.Y)}, {F(v.Z)})";
        private static string Short(Quaternion q) => $"({F(q.X)}, {F(q.Y)}, {F(q.Z)}, {F(q.W)})";

        // Isometric diagram of the selected local transform, not a model renderer.
        private static Point Project(double x, double y, double z) =>
            new(0.85 * x - 0.65 * z, -0.9 * y + 0.3 * x + 0.35 * z);

        private static Point[] ProjectPose(BonePose pose)
        {
            var q = pose.Rotation;
            float length = q.LengthSquared();
            if (length < 1e-12f || !float.IsFinite(length))
                return Array.Empty<Point>();
            q = Quaternion.Normalize(q);
            var p = pose.Position;
            Point origin = Project(p.X, p.Y, p.Z);

            Point End(Vector3 direction, float scale)
            {
                var v = Vector3.Transform(direction, q);
                return Project(p.X + (double)v.X * scale, p.Y + (double)v.Y * scale, p.Z + (double)v.Z * scale);
            }

            return new[] { origin, End(Vector3.UnitX, pose.Scale.X),
                End(Vector3.UnitY, pose.Scale.Y), End(Vector3.UnitZ, pose.Scale.Z) };
        }

        private void DrawPoses(BonePose? actual, BonePose? proposal)
        {
            poseCanvas.Children.Clear();
            if (!actual.HasValue)
            {
                AddDiagramLabel("Selecciona un hueso para visualizar sus ejes.", 20, 66);
                return;
            }
            var a = ProjectPose(actual.Value);
            var b = proposal.HasValue ? ProjectPose(proposal.Value) : Array.Empty<Point>();
            double extent = 1;
            foreach (var point in a.Concat(b))
                extent = Math.Max(extent, Math.Max(Math.Abs(point.X), Math.Abs(point.Y)));
            double factor = 58 / extent;

            DrawPanel(a, 120, factor, "Actual");
            DrawPanel(b, 360, factor, "Propuesto");
            if (!proposal.HasValue)
                AddDiagramLabel("Sin vista previa", 305, 78);
        }

        private void DrawPanel(Point[] points, double centerX, double factor, string title)
        {
            AddDiagramLabel(title, centerX - 35, 5);
            if (points.Length != 4)
                return;

            Point center = new(centerX, 90);
            Point Place(Point p) => new(center.X + p.X * factor, center.Y + p.Y * factor);
            var joint = Place(points[0]);
            AddDiagramLine(center, joint, new SolidColorBrush(Color.Parse("#8993A0")), 1);
            AddDiagramLine(joint, Place(points[1]), new SolidColorBrush(Color.Parse("#DE5353")), 3);
            AddDiagramLine(joint, Place(points[2]), new SolidColorBrush(Color.Parse("#28A66A")), 3);
            AddDiagramLine(joint, Place(points[3]), new SolidColorBrush(Color.Parse("#397CE6")), 3);
            var marker = new Ellipse { Width = 7, Height = 7,
                Fill = new SolidColorBrush(Color.Parse("#8993A0")) };
            Canvas.SetLeft(marker, joint.X - 3.5);
            Canvas.SetTop(marker, joint.Y - 3.5);
            poseCanvas.Children.Add(marker);
        }

        private void AddDiagramLine(Point start, Point end, IBrush brush, double thickness)
        {
            poseCanvas.Children.Add(new Line { StartPoint = start, EndPoint = end,
                Stroke = brush, StrokeThickness = thickness });
        }

        private void AddDiagramLabel(string text, double x, double y)
        {
            var label = new TextBlock { Text = text, FontSize = 12 };
            Canvas.SetLeft(label, x);
            Canvas.SetTop(label, y);
            poseCanvas.Children.Add(label);
        }

        private static string F(float value) => value.ToString("G9", CultureInfo.InvariantCulture);
        private static string Format(Vector3 v) => $"X {F(v.X)}\nY {F(v.Y)}\nZ {F(v.Z)}";
        private static string Format(Quaternion q) => $"X {F(q.X)}\nY {F(q.Y)}\nZ {F(q.Z)}\nW {F(q.W)}";
    }
}
