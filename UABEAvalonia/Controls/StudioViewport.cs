using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using UABEAvalonia.BoneEditor;
using UABEAvalonia.Studio;

namespace UABEAvalonia
{
    public sealed class StudioViewport : Control
    {
        private MeshGeometry? mesh;
        private IReadOnlyList<SkeletonJoint> joints = Array.Empty<SkeletonJoint>();
        private BoneEntry? selected;
        private Point dragStart, last;
        private bool dragging;
        private float yaw = .6f, pitch = -.25f;
        private double zoom = 1;
        private Vector3 center;
        private double radius = 1;
        private static readonly IBrush BackgroundBrush = new SolidColorBrush(Color.Parse("#081321"));
        private static readonly IBrush JointBrush = new SolidColorBrush(Color.Parse("#C5DFEE"));
        private static readonly IBrush SelectedBrush = new SolidColorBrush(Color.Parse("#56E0A8"));
        private static readonly IPen MeshPen = new Pen(new SolidColorBrush(Color.Parse("#426C82")), .8);
        private static readonly IPen GridPen = new Pen(new SolidColorBrush(Color.Parse("#172A40")), 1);
        private static readonly IPen SelectedPen = new Pen(new SolidColorBrush(Color.Parse("#56E0A8")), 3);
        private static readonly IPen BonePen = new Pen(new SolidColorBrush(Color.Parse("#47A9E5")), 2);
        public event Action<BoneEntry>? JointSelected;

        public void SetMesh(MeshGeometry? value)
        {
            mesh = value; joints = Array.Empty<SkeletonJoint>(); selected = null;
            Fit(mesh?.Vertices ?? Array.Empty<Vector3>());
        }
        public void SetSkeleton(IReadOnlyList<SkeletonJoint> value, BoneEntry? highlight = null,
            IEnumerable<Vector3>? framing = null, bool resetCamera = true)
        {
            mesh = null; joints = value; selected = highlight;
            if (resetCamera) Fit(framing ?? value.Select(j => j.Position));
            else InvalidateVisual();
        }
        public void ResetView() { yaw = .6f; pitch = -.25f; zoom = 1; InvalidateVisual(); }
        private void Fit(IEnumerable<Vector3> points)
        {
            var list = points.ToList();
            if (list.Count == 0) { center = Vector3.Zero; radius = 1; }
            else
            {
                Vector3 min = list[0], max = list[0];
                foreach (var point in list) { min = Vector3.Min(min, point); max = Vector3.Max(max, point); }
                center = min / 2 + max / 2;
                radius = Math.Max(.00001, list.Max(p => (double)(p - center).Length()));
                if (!double.IsFinite(radius)) { center = Vector3.Zero; radius = 1; }
            }
            ResetView();
        }
        private Point Projection(Vector3 p)
        {
            var rotate = Quaternion.CreateFromYawPitchRoll(yaw, pitch, 0);
            var v = Vector3.Transform(p - center, rotate);
            double s = Math.Min(Bounds.Width, Bounds.Height) * .43 * zoom / radius;
            return new Point(Bounds.Width / 2 + v.X * s, Bounds.Height / 2 - v.Y * s);
        }
        public override void Render(DrawingContext context)
        {
            base.Render(context);
            context.DrawRectangle(BackgroundBrush, null, new Rect(Bounds.Size));
            // Subtle screen-space grid. It remains constant while the rig is rotated and zoomed.
            for (double x = 20; x < Bounds.Width; x += 30)
                context.DrawLine(GridPen, new Point(x,0), new Point(x,Bounds.Height));
            for (double y = 20; y < Bounds.Height; y += 30)
                context.DrawLine(GridPen, new Point(0,y), new Point(Bounds.Width,y));
            if (mesh != null)
            {
                int n = mesh.Triangles.Length / 3;
                int skip = Math.Max(1, (n + 11999) / 12000);
                var projected = mesh.Vertices.Select(Projection).ToArray();
                for (int t = 0; t < n; t += skip)
                {
                    int i = 3 * t;
                    var a = projected[mesh.Triangles[i]]; var b = projected[mesh.Triangles[i+1]]; var c = projected[mesh.Triangles[i+2]];
                    context.DrawLine(MeshPen, a, b); context.DrawLine(MeshPen, b, c); context.DrawLine(MeshPen, c, a);
                }
            }
            else
            {
                var positions = joints.ToDictionary(x => x.Entry, x => Projection(x.Position));
                foreach (var joint in joints)
                    if (joint.Parent != null && positions.TryGetValue(joint.Parent, out var parent))
                        context.DrawLine(joint.Entry == selected ? SelectedPen : BonePen, parent, positions[joint.Entry]);
                foreach (var joint in joints)
                {
                    bool active = joint.Entry == selected;
                    context.DrawEllipse(active ? SelectedBrush : JointBrush, null, positions[joint.Entry], active ? 6 : 3, active ? 6 : 3);
                }
            }
        }
        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            base.OnPointerPressed(e);
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
            dragStart = last = e.GetPosition(this); dragging = true; e.Pointer.Capture(this); e.Handled = true;
        }
        protected override void OnPointerMoved(PointerEventArgs e)
        {
            base.OnPointerMoved(e);
            if (!dragging || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
            var point = e.GetPosition(this);
            yaw += (float)(point.X - last.X) * .012f;
            pitch = Math.Clamp(pitch + (float)(point.Y - last.Y) * .012f, -1.55f, 1.55f);
            last = point; InvalidateVisual();
        }
        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            base.OnPointerReleased(e);
            if (!dragging) return;
            dragging = false; e.Pointer.Capture(null);
            var p = e.GetPosition(this);
            if (Math.Abs(p.X - dragStart.X) + Math.Abs(p.Y - dragStart.Y) > 5) return;
            SkeletonJoint? nearest = null; double best = 144;
            foreach (var j in joints)
            {
                var q = Projection(j.Position);
                double dist = (q.X-p.X)*(q.X-p.X)+(q.Y-p.Y)*(q.Y-p.Y);
                if (dist < best) { best = dist; nearest = j; }
            }
            if (nearest != null)
            {
                selected = nearest.Entry; InvalidateVisual(); JointSelected?.Invoke(nearest.Entry);
            }
        }
        protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
        {
            base.OnPointerWheelChanged(e);
            zoom = Math.Clamp(zoom * Math.Pow(1.15, e.Delta.Y), .1, 12);
            InvalidateVisual(); e.Handled = true;
        }
    }
}
