using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace AIAssistant.CodeAtlas
{
    /// <summary>
    /// High-FPS double-buffered GDI+ vector graph viewport for Code Atlas.
    /// Supports pan, cursor-centered zoom, drag-to-move, marquee multi-select,
    /// middle-drag interactive custom edges, Call-Order badges, multi-scheme dashed overlays,
    /// translucent HUDs (Schemes, Class Legend, Recent Files), smooth animation, and PNG export.
    /// </summary>
    public sealed class CodeAtlasCanvas : Control
    {
        // Theme palette (dark VS 2022 aesthetic)
        private static readonly Color CLR_BG = Color.FromArgb(27, 28, 34);
        private static readonly Color CLR_GRID = Color.FromArgb(37, 39, 48);
        private static readonly Color CLR_TEXT = Color.FromArgb(232, 235, 242);
        private static readonly Color CLR_TEXT_DIM = Color.FromArgb(145, 150, 165);
        private static readonly Color CLR_COMMENT = Color.FromArgb(118, 214, 134);
        private static readonly Color CLR_SELECT = Color.FromArgb(255, 162, 54);
        private static readonly Color CLR_HOVER = Color.FromArgb(255, 198, 108);
        private static readonly Color CLR_ANCHOR = Color.FromArgb(240, 84, 84);
        private static readonly Color CLR_MARKED_SRC = Color.FromArgb(72, 214, 240);
        private static readonly Color CLR_HUD_BG = Color.FromArgb(196, 20, 22, 28);
        private static readonly Color CLR_HUD_BORDER = Color.FromArgb(140, 66, 72, 92);

        private readonly Font _fontLabel = new Font("Segoe UI", 8.5f, FontStyle.Regular);
        private readonly Font _fontLabelBold = new Font("Segoe UI", 8.5f, FontStyle.Bold);
        private readonly Font _fontComment = new Font("Segoe UI", 7.8f, FontStyle.Italic);
        private readonly Font _fontBadge = new Font("Segoe UI", 7.2f, FontStyle.Bold);
        private readonly Font _fontHudTitle = new Font("Segoe UI", 8.0f, FontStyle.Bold);
        private readonly Font _fontHudItem = new Font("Segoe UI", 8.0f, FontStyle.Regular);

        private readonly CodeAtlasScene _scene;
        private readonly Timer _animTimer;

        // Camera transform (screen = world * Zoom + Pan)
        public float Zoom { get; private set; } = 1.0f;
        public float PanX { get; private set; } = 140f;
        public float PanY { get; private set; } = 180f;

        private float _targetPanX;
        private float _targetPanY;
        private bool _hasAutoFocusTarget;
        private DateTime _suppressAutoFocusUntil = DateTime.MinValue;

        public bool ShowHudOverlays { get; set; } = true;

        // Interaction state
        private bool _isPanning;
        private bool _panDragged;
        private Point _lastMouseScreen;

        private bool _isDraggingNodes;
        private PointF _lastDragWorld;

        private bool _isMarqueeSelecting;
        private Point _marqueeStartScreen;
        private Point _marqueeEndScreen;

        private bool _isCreatingCustomEdge;
        private AtlasGraphNode _customEdgeStartNode;
        private PointF _customEdgePreviewWorld;

        // Interactive HUD hit-test regions (recomputed each paint)
        private sealed class HudHitRect
        {
            public RectangleF Rect;
            public string Kind; // "scheme" or "file"
            public string Value;
        }
        private readonly List<HudHitRect> _hudHits = new List<HudHitRect>();

        // Events to parent panel / VS bridge
        public event Action<AtlasGraphNode> NodeDoubleClicked;
        public event Action<AtlasGraphEdge> EdgeDoubleClicked;
        public event Action<string> RecentFileClicked;
        public event Action<string> SchemeHudClicked;
        public event Action<Point, AtlasGraphNode, AtlasGraphEdge> ContextMenuRequested;

        public CodeAtlasCanvas(CodeAtlasScene scene)
        {
            _scene = scene ?? throw new ArgumentNullException("scene");

            SetStyle(
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.UserPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw |
                ControlStyles.Selectable,
                true);

            BackColor = CLR_BG;
            Cursor = Cursors.Default;

            _animTimer = new Timer { Interval = 16 };
            _animTimer.Tick += AnimTimer_Tick;

            _scene.SceneChanged += OnSceneChanged;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _scene.SceneChanged -= OnSceneChanged;
                _animTimer.Stop();
                _animTimer.Dispose();
                _fontLabel.Dispose();
                _fontLabelBold.Dispose();
                _fontComment.Dispose();
                _fontBadge.Dispose();
                _fontHudTitle.Dispose();
                _fontHudItem.Dispose();
            }
            base.Dispose(disposing);
        }

        private void OnSceneChanged()
        {
            if (IsDisposed) return;
            if (InvokeRequired)
            {
                try { BeginInvoke((Action)OnSceneChanged); } catch { }
                return;
            }

            if (_scene.AutoFocus && DateTime.UtcNow > _suppressAutoFocusUntil)
            {
                var focus = _scene.GetPrimarySelectedNode();
                if (focus != null)
                {
                    RequestAutoFocusOn(focus.TargetX, focus.TargetY);
                }
            }

            StartAnimation();
            Invalidate();
        }

        public void StartAnimation()
        {
            if (!_animTimer.Enabled && !IsDisposed)
                _animTimer.Start();
        }

        private void AnimTimer_Tick(object sender, EventArgs e)
        {
            bool anyMoved = false;
            var nodes = _scene.GetNodes();

            if (!_isDraggingNodes)
            {
                for (int i = 0; i < nodes.Count; i++)
                {
                    var n = nodes[i];
                    float dx = n.TargetX - n.X;
                    float dy = n.TargetY - n.Y;
                    if (Math.Abs(dx) > 0.35f || Math.Abs(dy) > 0.35f)
                    {
                        n.X += dx * 0.28f;
                        n.Y += dy * 0.28f;
                        anyMoved = true;
                    }
                    else if (dx != 0f || dy != 0f)
                    {
                        n.X = n.TargetX;
                        n.Y = n.TargetY;
                        anyMoved = true;
                    }
                }
            }

            if (_hasAutoFocusTarget && !_isPanning && !_isDraggingNodes)
            {
                float pdx = _targetPanX - PanX;
                float pdy = _targetPanY - PanY;
                if (Math.Abs(pdx) > 0.5f || Math.Abs(pdy) > 0.5f)
                {
                    PanX += pdx * 0.22f;
                    PanY += pdy * 0.22f;
                    anyMoved = true;
                }
                else
                {
                    PanX = _targetPanX;
                    PanY = _targetPanY;
                    _hasAutoFocusTarget = false;
                }
            }

            if (anyMoved)
            {
                Invalidate();
            }
            else
            {
                _animTimer.Stop();
            }
        }

        // ─── Camera Controls ──────────────────────────────────────────────

        public void FitToView()
        {
            var nodes = _scene.GetNodes();
            if (nodes.Count == 0 || Width <= 20 || Height <= 20)
                return;

            float minX = float.MaxValue, minY = float.MaxValue;
            float maxX = float.MinValue, maxY = float.MinValue;
            foreach (var n in nodes)
            {
                float x0 = n.TargetX - n.Width * 0.5f;
                float x1 = n.TargetX + n.Width * 0.5f;
                float y0 = n.TargetY - n.Radius - 12f;
                float y1 = n.TargetY + n.Height - n.Radius + 12f;
                if (x0 < minX) minX = x0;
                if (x1 > maxX) maxX = x1;
                if (y0 < minY) minY = y0;
                if (y1 > maxY) maxY = y1;
            }

            float contentW = Math.Max(100f, maxX - minX);
            float contentH = Math.Max(80f, maxY - minY);
            float margin = 64f;

            float zx = (Width - margin * 2f) / contentW;
            float zy = (Height - margin * 2f) / contentH;
            Zoom = Math.Max(0.20f, Math.Min(1.35f, Math.Min(zx, zy)));

            float centerX = (minX + maxX) * 0.5f;
            float centerY = (minY + maxY) * 0.5f;
            PanX = Width * 0.5f - centerX * Zoom;
            PanY = Height * 0.5f - centerY * Zoom;
            _hasAutoFocusTarget = false;
            Invalidate();
        }

        public void FocusNode(AtlasGraphNode node)
        {
            if (node == null || Width <= 20 || Height <= 20) return;
            _targetPanX = Width * 0.5f - node.TargetX * Zoom;
            _targetPanY = Height * 0.5f - node.TargetY * Zoom;
            _hasAutoFocusTarget = true;
            StartAnimation();
        }

        private void RequestAutoFocusOn(float worldX, float worldY)
        {
            if (Width <= 40 || Height <= 40) return;
            PointF screen = WorldToScreen(new PointF(worldX, worldY));
            float marginX = Math.Min(110f, Width * 0.20f);
            float marginY = Math.Min(90f, Height * 0.20f);

            if (screen.X < marginX || screen.X > Width - marginX ||
                screen.Y < marginY || screen.Y > Height - marginY)
            {
                _targetPanX = Width * 0.5f - worldX * Zoom;
                _targetPanY = Height * 0.5f - worldY * Zoom;
                _hasAutoFocusTarget = true;
            }
        }

        private PointF ScreenToWorld(Point pt)
        {
            return new PointF((pt.X - PanX) / Zoom, (pt.Y - PanY) / Zoom);
        }

        private PointF WorldToScreen(PointF pt)
        {
            return new PointF(pt.X * Zoom + PanX, pt.Y * Zoom + PanY);
        }

        // ─── High-DPI PNG Screenshot Export (100% Local) ──────────────────

        public void ExportToPng(string filePath, float scale = 2.0f)
        {
            int w = Math.Max(400, (int)(Math.Max(Width, 800) * scale));
            int h = Math.Max(300, (int)(Math.Max(Height, 600) * scale));

            using (var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb))
            using (var g = Graphics.FromImage(bmp))
            {
                g.ScaleTransform(scale, scale);
                RenderViewport(g, Math.Max(Width, 800), Math.Max(Height, 600), includeHuds: ShowHudOverlays);
                bmp.Save(filePath, ImageFormat.Png);
            }
        }

        // ─── Paint Pipeline ───────────────────────────────────────────────

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            RenderViewport(e.Graphics, Width, Height, includeHuds: ShowHudOverlays);
        }

        private void RenderViewport(Graphics g, int viewW, int viewH, bool includeHuds)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;

            g.Clear(CLR_BG);
            DrawBackgroundGrid(g, viewW, viewH);

            var nodes = _scene.GetNodes();
            var edges = _scene.GetEdges();

            if (nodes.Count == 0)
            {
                DrawEmptyStateHint(g, viewW, viewH);
                if (includeHuds) DrawHuds(g, viewW, viewH, nodes);
                return;
            }

            var nodeMap = new Dictionary<string, AtlasGraphNode>(StringComparer.Ordinal);
            foreach (var n in nodes) nodeMap[n.SymbolId] = n;

            var highlightedIds = _scene.GetHighlightedNodeIds();

            // Apply World -> Screen transform
            GraphicsState savedState = g.Save();
            g.TranslateTransform(PanX, PanY);
            g.ScaleTransform(Zoom, Zoom);

            // 1. Update & Draw Edges (normal first, then candidates, then selected/hovered on top)
            var orderedEdges = edges
                .OrderBy(e => e.IsSelected ? 3 : (e.IsHovered ? 2 : (e.IsCandidate ? 1 : 0)))
                .ToList();

            foreach (var edge in orderedEdges)
            {
                AtlasGraphNode src, dst;
                if (!nodeMap.TryGetValue(edge.SourceId, out src) || !nodeMap.TryGetValue(edge.TargetId, out dst))
                    continue;

                UpdateEdgeGeometry(edge, src, dst);
                bool dimmed = highlightedIds != null &&
                              !highlightedIds.Contains(edge.SourceId) &&
                              !highlightedIds.Contains(edge.TargetId) &&
                              !edge.IsSelected;
                DrawEdge(g, edge, dimmed);
            }

            // 2. Draw Interactive Custom Edge Preview (middle-drag)
            if (_isCreatingCustomEdge && _customEdgeStartNode != null)
            {
                DrawCustomEdgePreview(g, _customEdgeStartNode.RightSlotPos, _customEdgePreviewWorld);
            }

            // 3. Draw Nodes (unselected first, selected/hovered on top)
            var orderedNodes = nodes
                .OrderBy(n => n.IsSelected ? 2 : (n.IsHovered ? 1 : 0))
                .ToList();

            foreach (var node in orderedNodes)
            {
                bool dimmed = highlightedIds != null && !highlightedIds.Contains(node.SymbolId) && !node.IsSelected;
                DrawNode(g, node, dimmed);
            }

            g.Restore(savedState);

            // 4. Draw Marquee Selection Rectangle (screen space)
            if (_isMarqueeSelecting)
            {
                Rectangle r = NormalizeRect(_marqueeStartScreen, _marqueeEndScreen);
                using (var fill = new SolidBrush(Color.FromArgb(44, CLR_SELECT)))
                using (var pen = new Pen(CLR_SELECT, 1.3f) { DashStyle = DashStyle.Dash })
                {
                    g.FillRectangle(fill, r);
                    g.DrawRectangle(pen, r);
                }
            }

            // 5. Draw Translucent HUD Overlays (screen space)
            if (includeHuds)
            {
                DrawHuds(g, viewW, viewH, nodes);
            }
        }

        private void DrawBackgroundGrid(Graphics g, int w, int h)
        {
            float step = 32f * Zoom;
            if (step < 14f) return;

            float startX = PanX % step;
            float startY = PanY % step;
            using (var pen = new Pen(CLR_GRID, 1f))
            {
                for (float x = startX; x < w; x += step)
                    g.DrawLine(pen, x, 0, x, h);
                for (float y = startY; y < h; y += step)
                    g.DrawLine(pen, 0, y, w, y);
            }
        }

        private void DrawEmptyStateHint(Graphics g, int w, int h)
        {
            string title = "Code Atlas — Local Call Graph Explorer";
            string body = "1. Click 'Analyze Solution' to index C# / C++ locally (zero network, no Doxygen).\n"
                        + "2. Right-click any symbol in the editor -> 'Show in Code Atlas' (or Ctrl+Alt+G).\n"
                        + "3. Expand with Alt+C (Callers), Alt+V (Callees), Alt+B (Bases), Alt+M (Members), Alt+U (Refs).";

            using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            using (var titleFont = new Font("Segoe UI Semibold", 13f))
            using (var bTitle = new SolidBrush(Color.FromArgb(190, 200, 220)))
            using (var bBody = new SolidBrush(CLR_TEXT_DIM))
            {
                g.DrawString(title, titleFont, bTitle, new RectangleF(20, h * 0.38f - 28, w - 40, 32), sf);
                g.DrawString(body, _fontLabel, bBody, new RectangleF(20, h * 0.38f + 12, w - 40, 80), sf);
            }
        }

        // ─── Edge Geometry & Rendering ────────────────────────────────────

        private static void UpdateEdgeGeometry(AtlasGraphEdge edge, AtlasGraphNode src, AtlasGraphNode dst)
        {
            PointF p0 = src.RightSlotPos;
            PointF p3 = dst.LeftSlotPos;

            float dx = p3.X - p0.X;
            PointF p1, p2;
            if (dx >= 24f)
            {
                float midX = (p0.X + p3.X) * 0.5f;
                p1 = new PointF(midX, p0.Y);
                p2 = new PointF(midX, p3.Y);
            }
            else
            {
                // Back-edge (cycle or manually dragged left): arc gracefully above/below
                float arcOffset = (p0.Y <= p3.Y ? -58f : 58f);
                p1 = new PointF(p0.X + 70f, p0.Y + arcOffset);
                p2 = new PointF(p3.X - 70f, p3.Y + arcOffset);
            }

            edge.P0 = p0;
            edge.P1 = p1;
            edge.P2 = p2;
            edge.P3 = p3;
            edge.MidPoint = EvalBezier(p0, p1, p2, p3, 0.5f);
            edge.BadgePoint = EvalBezier(p0, p1, p2, p3, 0.24f);
        }

        private void DrawEdge(Graphics g, AtlasGraphEdge edge, bool dimmed)
        {
            int alpha = dimmed ? 75 : (edge.IsSelected || edge.IsHovered ? 255 : (edge.IsCandidate ? 230 : 175));

            Color baseColor;
            float width = 1.6f;
            DashStyle dash = DashStyle.Solid;

            if (edge.IsSelected)
            {
                baseColor = CLR_SELECT;
                width = 3.0f;
            }
            else if (edge.IsHovered)
            {
                baseColor = CLR_HOVER;
                width = 2.6f;
            }
            else if (edge.IsCandidate)
            {
                baseColor = Color.FromArgb(204, 146, 86);
                width = 2.2f;
            }
            else
            {
                switch (edge.Kind)
                {
                    case AtlasRelationKind.Inherit:
                        baseColor = Color.FromArgb(108, 186, 255);
                        break;
                    case AtlasRelationKind.Override:
                        baseColor = Color.FromArgb(186, 134, 255);
                        dash = DashStyle.Dash;
                        break;
                    case AtlasRelationKind.Use:
                        baseColor = Color.FromArgb(92, 206, 186);
                        dash = DashStyle.Dot;
                        break;
                    case AtlasRelationKind.Include:
                    case AtlasRelationKind.ProjectDep:
                        baseColor = Color.FromArgb(148, 178, 210);
                        dash = DashStyle.DashDot;
                        break;
                    case AtlasRelationKind.Custom:
                        baseColor = Color.FromArgb(245, 206, 92);
                        dash = DashStyle.Dash;
                        width = 2.0f;
                        break;
                    case AtlasRelationKind.Reference:
                        baseColor = Color.FromArgb(228, 152, 114);
                        dash = DashStyle.Dot;
                        break;
                    default:
                        baseColor = Color.FromArgb(164, 172, 190);
                        break;
                }
            }

            using (var pen = new Pen(Color.FromArgb(alpha, baseColor), width) { DashStyle = dash })
            {
                g.DrawBezier(pen, edge.P0, edge.P1, edge.P2, edge.P3);
            }

            // Multi-scheme colored dashed overlays (signature CodeAtlas Bookmark visualization!)
            if (edge.SchemeColorArgbs != null && edge.SchemeColorArgbs.Count > 0)
            {
                int count = edge.SchemeColorArgbs.Count;
                for (int i = 0; i < count; i++)
                {
                    Color scClr = Color.FromArgb(dimmed ? 90 : 235, Color.FromArgb(edge.SchemeColorArgbs[i]));
                    using (var spen = new Pen(scClr, 2.4f))
                    {
                        spen.DashPattern = new float[] { 5f, Math.Max(4f, 5f * count) };
                        spen.DashOffset = i * 5f;
                        g.DrawBezier(spen, edge.P0, edge.P1, edge.P2, edge.P3);
                    }
                }
            }

            // Directional arrowhead at P3
            DrawArrowhead(g, edge.P2, edge.P3, Color.FromArgb(alpha, baseColor), edge.Kind == AtlasRelationKind.Inherit);

            // Call-Order circular badge (1, 2, 3...)
            if (edge.CallOrder > 0)
            {
                var bp = edge.BadgePoint;
                float br = 8.5f;
                var rect = new RectangleF(bp.X - br, bp.Y - br, br * 2f, br * 2f);
                Color badgeBg = edge.IsSelected ? CLR_SELECT : Color.FromArgb(dimmed ? 100 : 235, 38, 44, 58);
                Color badgeBorder = edge.IsSelected ? Color.White : Color.FromArgb(dimmed ? 90 : 220, 122, 176, 245);
                Color badgeText = edge.IsSelected ? Color.Black : Color.FromArgb(dimmed ? 120 : 245, 232, 240, 255);

                using (var brFill = new SolidBrush(badgeBg))
                using (var brPen = new Pen(badgeBorder, 1.2f))
                using (var brText = new SolidBrush(badgeText))
                using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                {
                    g.FillEllipse(brFill, rect);
                    g.DrawEllipse(brPen, rect);
                    g.DrawString(edge.CallOrder.ToString(), _fontBadge, brText, rect, sf);
                }
            }

            // Optional edge comment pill
            if (!string.IsNullOrEmpty(edge.Comment))
            {
                var mp = edge.MidPoint;
                using (var bComment = new SolidBrush(Color.FromArgb(dimmed ? 90 : 235, CLR_COMMENT)))
                using (var sf = new StringFormat { Alignment = StringAlignment.Center })
                {
                    g.DrawString(edge.Comment, _fontComment, bComment, mp.X, mp.Y - 14f, sf);
                }
            }
        }

        private static void DrawArrowhead(Graphics g, PointF from, PointF tip, Color color, bool hollowTriangle)
        {
            float dx = tip.X - from.X;
            float dy = tip.Y - from.Y;
            float len = (float)Math.Sqrt(dx * dx + dy * dy);
            if (len < 0.001f) { dx = 1f; dy = 0f; len = 1f; }
            float ux = dx / len;
            float uy = dy / len;
            float px = -uy;
            float py = ux;

            float arrowLen = hollowTriangle ? 10f : 8f;
            float halfW = hollowTriangle ? 5.2f : 3.8f;

            var pts = new PointF[]
            {
                tip,
                new PointF(tip.X - ux * arrowLen + px * halfW, tip.Y - uy * arrowLen + py * halfW),
                new PointF(tip.X - ux * arrowLen - px * halfW, tip.Y - uy * arrowLen - py * halfW)
            };

            if (hollowTriangle)
            {
                using (var fill = new SolidBrush(CLR_BG))
                using (var pen = new Pen(color, 1.5f))
                {
                    g.FillPolygon(fill, pts);
                    g.DrawPolygon(pen, pts);
                }
            }
            else
            {
                using (var fill = new SolidBrush(color))
                {
                    g.FillPolygon(fill, pts);
                }
            }
        }

        private void DrawCustomEdgePreview(Graphics g, PointF p0, PointF p3)
        {
            float midX = (p0.X + p3.X) * 0.5f;
            var p1 = new PointF(midX, p0.Y);
            var p2 = new PointF(midX, p3.Y);
            using (var pen = new Pen(Color.FromArgb(235, 245, 206, 92), 2.2f) { DashStyle = DashStyle.Dash })
            {
                g.DrawBezier(pen, p0, p1, p2, p3);
            }
            DrawArrowhead(g, p2, p3, Color.FromArgb(245, 206, 92), false);
        }

        // ─── Node Vector Rendering ────────────────────────────────────────

        private void DrawNode(Graphics g, AtlasGraphNode node, bool dimmed)
        {
            int alpha = dimmed ? 100 : 255;
            Color fillClr = Color.FromArgb(alpha, Color.FromArgb(node.ColorArgb));
            Color borderClr = node.IsSelected
                ? CLR_SELECT
                : (node.IsHovered ? CLR_HOVER : Color.FromArgb(alpha, 235, 238, 246));

            float x = node.X;
            float y = node.Y;
            float r = node.Radius;

            // 1. Anchor Halo (red outer ring) & Marked Custom-Edge Source Halo (cyan)
            if (node.IsAnchored)
            {
                using (var anchorPen = new Pen(Color.FromArgb(dimmed ? 110 : 230, CLR_ANCHOR), 2.2f))
                {
                    g.DrawEllipse(anchorPen, x - r - 6f, y - r - 6f, (r + 6f) * 2f, (r + 6f) * 2f);
                }
            }
            if (_scene.MarkedCustomEdgeSourceId == node.SymbolId)
            {
                using (var markPen = new Pen(CLR_MARKED_SRC, 2.0f) { DashStyle = DashStyle.Dot })
                {
                    g.DrawEllipse(markPen, x - r - 9f, y - r - 9f, (r + 9f) * 2f, (r + 9f) * 2f);
                }
            }

            // 2. Selection / Hover Glow
            if (node.IsSelected || node.IsHovered)
            {
                Color glow = node.IsSelected ? CLR_SELECT : CLR_HOVER;
                using (var glowBrush = new SolidBrush(Color.FromArgb(52, glow)))
                {
                    g.FillEllipse(glowBrush, x - r - 8f, y - r - 8f, (r + 8f) * 2f, (r + 8f) * 2f);
                }
            }

            // 3. Caller / Callee Fan Wedges for Functions (signature CodeAtlas metric indicator!)
            if (node.Symbol.Kind == AtlasSymbolKind.Function)
            {
                DrawFunctionDegreeFans(g, node, alpha);
            }

            // 4. Kind-Specific Vector Shape
            float borderW = node.IsSelected ? 2.6f : (node.IsHovered ? 2.1f : 1.3f);
            using (var fillBrush = new SolidBrush(fillClr))
            using (var borderPen = new Pen(borderClr, borderW))
            {
                switch (node.Symbol.Kind)
                {
                    case AtlasSymbolKind.Function:
                        g.FillEllipse(fillBrush, x - r, y - r, r * 2f, r * 2f);
                        g.DrawEllipse(borderPen, x - r, y - r, r * 2f, r * 2f);
                        if (node.Symbol.IsDeclarationOnly)
                        {
                            // Hollow center indicates header / declaration-only function
                            float ir = r * 0.52f;
                            using (var core = new SolidBrush(CLR_BG))
                                g.FillEllipse(core, x - ir, y - ir, ir * 2f, ir * 2f);
                        }
                        break;

                    case AtlasSymbolKind.Variable:
                        {
                            var tri = new PointF[]
                            {
                                new PointF(x, y - r),
                                new PointF(x + r * 0.95f, y + r * 0.8f),
                                new PointF(x - r * 0.95f, y + r * 0.8f)
                            };
                            g.FillPolygon(fillBrush, tri);
                            g.DrawPolygon(borderPen, tri);
                        }
                        break;

                    case AtlasSymbolKind.Class:
                    case AtlasSymbolKind.Struct:
                    case AtlasSymbolKind.Interface:
                    case AtlasSymbolKind.Enum:
                        {
                            var diamond = new PointF[]
                            {
                                new PointF(x, y - r),
                                new PointF(x + r, y),
                                new PointF(x, y + r),
                                new PointF(x - r, y)
                            };
                            g.FillPolygon(fillBrush, diamond);
                            g.DrawPolygon(borderPen, diamond);
                            if (node.Symbol.Kind == AtlasSymbolKind.Interface)
                            {
                                float ir = r * 0.56f;
                                var inner = new PointF[]
                                {
                                    new PointF(x, y - ir),
                                    new PointF(x + ir, y),
                                    new PointF(x, y + ir),
                                    new PointF(x - ir, y)
                                };
                                using (var core = new SolidBrush(CLR_BG))
                                    g.FillPolygon(core, inner);
                            }
                        }
                        break;

                    case AtlasSymbolKind.Typedef:
                        {
                            var pent = MakeRegularPolygon(x, y, r, 5, -90.0);
                            g.FillPolygon(fillBrush, pent);
                            g.DrawPolygon(borderPen, pent);
                        }
                        break;

                    case AtlasSymbolKind.File:
                        {
                            var rect = new RectangleF(x - r * 0.85f, y - r * 0.95f, r * 1.7f, r * 1.9f);
                            g.FillRectangle(fillBrush, rect);
                            g.DrawRectangle(borderPen, rect.X, rect.Y, rect.Width, rect.Height);
                        }
                        break;

                    case AtlasSymbolKind.Directory:
                        {
                            var pts = new PointF[]
                            {
                                new PointF(x - r, y - r * 0.75f),
                                new PointF(x - r * 0.25f, y - r * 0.75f),
                                new PointF(x, y - r * 0.45f),
                                new PointF(x + r, y - r * 0.45f),
                                new PointF(x + r, y + r * 0.8f),
                                new PointF(x - r, y + r * 0.8f)
                            };
                            g.FillPolygon(fillBrush, pts);
                            g.DrawPolygon(borderPen, pts);
                        }
                        break;

                    case AtlasSymbolKind.Project:
                        {
                            var hex = MakeRegularPolygon(x, y, r, 6, 0.0);
                            g.FillPolygon(fillBrush, hex);
                            g.DrawPolygon(borderPen, hex);
                        }
                        break;

                    case AtlasSymbolKind.CodePosition:
                        {
                            var tag = new PointF[]
                            {
                                new PointF(x - r * 0.85f, y - r * 0.65f),
                                new PointF(x + r * 0.45f, y - r * 0.65f),
                                new PointF(x + r * 1.05f, y),
                                new PointF(x + r * 0.45f, y + r * 0.65f),
                                new PointF(x - r * 0.85f, y + r * 0.65f)
                            };
                            g.FillPolygon(fillBrush, tag);
                            g.DrawPolygon(borderPen, tag);
                        }
                        break;

                    default:
                        g.FillEllipse(fillBrush, x - r, y - r, r * 2f, r * 2f);
                        g.DrawEllipse(borderPen, x - r, y - r, r * 2f, r * 2f);
                        break;
                }
            }

            // 5. Display Label (with subtle drop shadow)
            string label = FormatNodeLabel(node.Symbol);
            var labelRect = new RectangleF(x - node.Width * 0.55f, y + r + 3f, node.Width * 1.1f, 30f);
            Font fnt = node.IsSelected ? _fontLabelBold : _fontLabel;

            using (var sf = new StringFormat { Alignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter })
            using (var shadow = new SolidBrush(Color.FromArgb(dimmed ? 90 : 210, 0, 0, 0)))
            using (var textBrush = new SolidBrush(Color.FromArgb(alpha, node.IsSelected ? Color.White : CLR_TEXT)))
            {
                var shadowRect = new RectangleF(labelRect.X + 1f, labelRect.Y + 1f, labelRect.Width, labelRect.Height);
                g.DrawString(label, fnt, shadow, shadowRect, sf);
                g.DrawString(label, fnt, textBrush, labelRect, sf);
            }

            // 6. Green User Comment directly below label
            if (!string.IsNullOrEmpty(node.Comment))
            {
                var commentRect = new RectangleF(x - node.Width * 0.65f, y + r + 21f, node.Width * 1.3f, 22f);
                using (var sf = new StringFormat { Alignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter })
                using (var cb = new SolidBrush(Color.FromArgb(alpha, CLR_COMMENT)))
                {
                    g.DrawString(node.Comment, _fontComment, cb, commentRect, sf);
                }
            }
        }

        private static void DrawFunctionDegreeFans(Graphics g, AtlasGraphNode node, int alpha)
        {
            float r = node.Radius;
            if (node.TotalCallerCount > 0)
            {
                float fanR = r + Math.Min(12f, (float)(Math.Log(node.TotalCallerCount + 1.0) * 4.0));
                using (var b = new SolidBrush(Color.FromArgb((int)(alpha * 0.26f), 110, 185, 255)))
                {
                    g.FillPie(b, node.X - fanR, node.Y - fanR, fanR * 2f, fanR * 2f, 135f, 90f);
                }
            }
            if (node.TotalCalleeCount > 0)
            {
                float fanR = r + Math.Min(12f, (float)(Math.Log(node.TotalCalleeCount + 1.0) * 4.0));
                using (var b = new SolidBrush(Color.FromArgb((int)(alpha * 0.26f), 255, 178, 92)))
                {
                    g.FillPie(b, node.X - fanR, node.Y - fanR, fanR * 2f, fanR * 2f, -45f, 90f);
                }
            }
        }

        // ─── Translucent HUD Overlays (Schemes, Class Legend, Recent Files) ─

        private void DrawHuds(Graphics g, int viewW, int viewH, List<AtlasGraphNode> nodes)
        {
            _hudHits.Clear();

            // 1. Top-Left HUD: Bookmarks / Schemes
            var schemes = _scene.GetRelevantSchemes(6);
            if (schemes.Count > 0)
            {
                float boxW = 188f;
                float rowH = 18f;
                float boxH = 24f + schemes.Count * rowH + 6f;
                var box = new RectangleF(10f, 10f, boxW, boxH);
                DrawHudPanel(g, box, "Bookmarks (Alt+1..5)");

                float y = box.Y + 24f;
                for (int i = 0; i < schemes.Count; i++)
                {
                    var sc = schemes[i];
                    var rowRect = new RectangleF(box.X + 6f, y, box.Width - 12f, rowH);
                    _hudHits.Add(new HudHitRect { Rect = rowRect, Kind = "scheme", Value = sc.Name });

                    using (var swBrush = new SolidBrush(Color.FromArgb(sc.ColorArgb)))
                    using (var txtBrush = new SolidBrush(string.Equals(sc.Name, _scene.ActiveSchemeName, StringComparison.OrdinalIgnoreCase) ? CLR_SELECT : CLR_TEXT))
                    using (var sf = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
                    {
                        g.FillRectangle(swBrush, rowRect.X + 2f, rowRect.Y + 4f, 10f, 10f);
                        g.DrawString("[" + (i + 1) + "] " + sc.Name, _fontHudItem, txtBrush,
                            new RectangleF(rowRect.X + 16f, rowRect.Y + 1f, rowRect.Width - 18f, rowH), sf);
                    }
                    y += rowH;
                }
            }

            // 2. Top-Right HUD: Class / Group Legend
            if (nodes.Count > 0)
            {
                var groups = nodes
                    .GroupBy(n => n.Symbol.ColorGroupKey)
                    .Select(grp => new { Key = grp.Key, ColorArgb = grp.First().ColorArgb, Count = grp.Count() })
                    .OrderByDescending(x => x.Count)
                    .Take(8)
                    .ToList();

                if (groups.Count > 0 && viewW > 420)
                {
                    float boxW = 192f;
                    float rowH = 17f;
                    float boxH = 24f + groups.Count * rowH + 6f;
                    var box = new RectangleF(viewW - boxW - 10f, 10f, boxW, boxH);
                    DrawHudPanel(g, box, "Class Legend");

                    float y = box.Y + 24f;
                    foreach (var grp in groups)
                    {
                        using (var swBrush = new SolidBrush(Color.FromArgb(grp.ColorArgb)))
                        using (var txtBrush = new SolidBrush(CLR_TEXT))
                        using (var sf = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
                        {
                            g.FillEllipse(swBrush, box.X + 8f, y + 3f, 10f, 10f);
                            g.DrawString(grp.Key + " (" + grp.Count + ")", _fontHudItem, txtBrush,
                                new RectangleF(box.X + 22f, y, box.Width - 28f, rowH), sf);
                        }
                        y += rowH;
                    }
                }
            }

            // 3. Bottom-Left HUD: Recent Files (Dwell-Time Ranked)
            var recentFiles = _scene.GetTopRecentFiles(7);
            if (recentFiles.Count > 0 && viewH > 260)
            {
                float boxW = 210f;
                float rowH = 18f;
                float boxH = 24f + recentFiles.Count * rowH + 6f;
                var box = new RectangleF(10f, viewH - boxH - 10f, boxW, boxH);
                DrawHudPanel(g, box, "Recent Files");

                double maxScore = Math.Max(0.01, recentFiles[0].DwellScore);
                float y = box.Y + 24f;
                foreach (var rf in recentFiles)
                {
                    var rowRect = new RectangleF(box.X + 6f, y, box.Width - 12f, rowH);
                    _hudHits.Add(new HudHitRect { Rect = rowRect, Kind = "file", Value = rf.FilePath });

                    int alpha = (int)(135 + 120 * Math.Min(1.0, rf.DwellScore / maxScore));
                    Color extClr = Color.FromArgb(alpha, AtlasColorHelper.GetExtensionColor(rf.FilePath));
                    using (var swBrush = new SolidBrush(extClr))
                    using (var txtBrush = new SolidBrush(Color.FromArgb(alpha, CLR_TEXT)))
                    using (var sf = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
                    {
                        g.FillRectangle(swBrush, rowRect.X + 2f, rowRect.Y + 4f, 6f, 10f);
                        g.DrawString(Path.GetFileName(rf.FilePath), _fontHudItem, txtBrush,
                            new RectangleF(rowRect.X + 12f, rowRect.Y + 1f, rowRect.Width - 14f, rowH), sf);
                    }
                    y += rowH;
                }
            }
        }

        private void DrawHudPanel(Graphics g, RectangleF box, string title)
        {
            using (var bg = new SolidBrush(CLR_HUD_BG))
            using (var pen = new Pen(CLR_HUD_BORDER, 1f))
            using (var tb = new SolidBrush(Color.FromArgb(180, 198, 224)))
            {
                g.FillRectangle(bg, box);
                g.DrawRectangle(pen, box.X, box.Y, box.Width, box.Height);
                g.DrawString(title, _fontHudTitle, tb, box.X + 8f, box.Y + 5f);
            }
        }

        // ─── Mouse Interaction (Pan, Zoom, Drag, Marquee, Middle-Edge) ────

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            _suppressAutoFocusUntil = DateTime.UtcNow.AddSeconds(4);
            _hasAutoFocusTarget = false;

            float factor = e.Delta > 0 ? 1.12f : (1f / 1.12f);
            float newZoom = Math.Max(0.15f, Math.Min(4.0f, Zoom * factor));

            PointF worldBefore = ScreenToWorld(e.Location);
            Zoom = newZoom;
            PanX = e.X - worldBefore.X * Zoom;
            PanY = e.Y - worldBefore.Y * Zoom;
            Invalidate();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            Focus();
            _suppressAutoFocusUntil = DateTime.UtcNow.AddSeconds(5);
            _hasAutoFocusTarget = false;

            // Check HUD clicks first (left-click)
            if (e.Button == MouseButtons.Left && ShowHudOverlays)
            {
                foreach (var h in _hudHits)
                {
                    if (h.Rect.Contains(e.Location))
                    {
                        if (h.Kind == "scheme")
                        {
                            _scene.ShowScheme(h.Value);
                            var handler = SchemeHudClicked;
                            if (handler != null) handler(h.Value);
                        }
                        else if (h.Kind == "file")
                        {
                            var handler = RecentFileClicked;
                            if (handler != null) handler(h.Value);
                        }
                        return;
                    }
                }
            }

            PointF worldPt = ScreenToWorld(e.Location);

            if (e.Button == MouseButtons.Right)
            {
                _isPanning = true;
                _panDragged = false;
                _lastMouseScreen = e.Location;
                return;
            }

            if (e.Button == MouseButtons.Middle)
            {
                var startNode = HitTestNode(worldPt);
                if (startNode != null)
                {
                    _isCreatingCustomEdge = true;
                    _customEdgeStartNode = startNode;
                    _customEdgePreviewWorld = worldPt;
                    Cursor = Cursors.Cross;
                    Invalidate();
                }
                return;
            }

            if (e.Button == MouseButtons.Left)
            {
                var hitNode = HitTestNode(worldPt);
                if (hitNode != null)
                {
                    bool ctrl = (ModifierKeys & Keys.Control) == Keys.Control;
                    if (ctrl)
                        _scene.ToggleNodeSelection(hitNode.SymbolId);
                    else if (!hitNode.IsSelected)
                        _scene.SelectSingleNode(hitNode.SymbolId, true);

                    _isDraggingNodes = true;
                    _lastDragWorld = worldPt;
                    Cursor = Cursors.SizeAll;
                    return;
                }

                var hitEdge = HitTestEdge(worldPt);
                if (hitEdge != null)
                {
                    _scene.SelectSingleEdge(hitEdge.Key, true);
                    return;
                }

                // Empty canvas: begin marquee selection
                if ((ModifierKeys & Keys.Control) != Keys.Control)
                    _scene.ClearSelection();

                _isMarqueeSelecting = true;
                _marqueeStartScreen = e.Location;
                _marqueeEndScreen = e.Location;
                Invalidate();
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            PointF worldPt = ScreenToWorld(e.Location);

            if (_isPanning)
            {
                int dx = e.X - _lastMouseScreen.X;
                int dy = e.Y - _lastMouseScreen.Y;
                if (Math.Abs(dx) > 3 || Math.Abs(dy) > 3)
                {
                    _panDragged = true;
                    Cursor = Cursors.Hand;
                }
                PanX += dx;
                PanY += dy;
                _lastMouseScreen = e.Location;
                Invalidate();
                return;
            }

            if (_isDraggingNodes)
            {
                float dx = worldPt.X - _lastDragWorld.X;
                float dy = worldPt.Y - _lastDragWorld.Y;
                foreach (var n in _scene.GetSelectedNodes())
                {
                    n.X += dx;
                    n.Y += dy;
                    n.TargetX = n.X;
                    n.TargetY = n.Y;
                }
                _lastDragWorld = worldPt;
                Invalidate();
                return;
            }

            if (_isMarqueeSelecting)
            {
                _marqueeEndScreen = e.Location;
                Invalidate();
                return;
            }

            if (_isCreatingCustomEdge)
            {
                _customEdgePreviewWorld = worldPt;
                Invalidate();
                return;
            }

            // Hover feedback
            bool hoverChanged = false;
            var hitNode = HitTestNode(worldPt);
            var hitEdge = hitNode == null ? HitTestEdge(worldPt) : null;

            foreach (var n in _scene.GetNodes())
            {
                bool h = (n == hitNode);
                if (n.IsHovered != h) { n.IsHovered = h; hoverChanged = true; }
            }
            foreach (var ed in _scene.GetEdges())
            {
                bool h = (ed == hitEdge);
                if (ed.IsHovered != h) { ed.IsHovered = h; hoverChanged = true; }
            }

            bool overHud = ShowHudOverlays && _hudHits.Any(hr => hr.Rect.Contains(e.Location));
            Cursor = (overHud || hitNode != null || hitEdge != null) ? Cursors.Hand : Cursors.Default;

            if (hoverChanged) Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            PointF worldPt = ScreenToWorld(e.Location);

            if (e.Button == MouseButtons.Right && _isPanning)
            {
                bool wasDrag = _panDragged;
                _isPanning = false;
                _panDragged = false;
                Cursor = Cursors.Default;

                if (!wasDrag)
                {
                    var hitNode = HitTestNode(worldPt);
                    var hitEdge = hitNode == null ? HitTestEdge(worldPt) : null;
                    if (hitNode != null && !hitNode.IsSelected)
                        _scene.SelectSingleNode(hitNode.SymbolId, true);
                    else if (hitEdge != null && !hitEdge.IsSelected)
                        _scene.SelectSingleEdge(hitEdge.Key, true);

                    var handler = ContextMenuRequested;
                    if (handler != null) handler(e.Location, hitNode, hitEdge);
                }
                return;
            }

            if (e.Button == MouseButtons.Middle && _isCreatingCustomEdge)
            {
                var endNode = HitTestNode(worldPt);
                if (_customEdgeStartNode != null && endNode != null && endNode != _customEdgeStartNode)
                {
                    _scene.CreateCustomEdge(_customEdgeStartNode.SymbolId, endNode.SymbolId);
                }
                _isCreatingCustomEdge = false;
                _customEdgeStartNode = null;
                Cursor = Cursors.Default;
                Invalidate();
                return;
            }

            if (e.Button == MouseButtons.Left)
            {
                if (_isDraggingNodes)
                {
                    _isDraggingNodes = false;
                    Cursor = Cursors.Default;
                    Invalidate();
                    return;
                }
                if (_isMarqueeSelecting)
                {
                    _isMarqueeSelecting = false;
                    Rectangle screenRect = NormalizeRect(_marqueeStartScreen, _marqueeEndScreen);
                    if (screenRect.Width > 4 && screenRect.Height > 4)
                    {
                        PointF tl = ScreenToWorld(new Point(screenRect.Left, screenRect.Top));
                        PointF br = ScreenToWorld(new Point(screenRect.Right, screenRect.Bottom));
                        var worldRect = new RectangleF(tl.X, tl.Y, br.X - tl.X, br.Y - tl.Y);
                        bool additive = (ModifierKeys & Keys.Control) == Keys.Control;
                        _scene.SelectNodesInRect(worldRect, additive);
                    }
                    Invalidate();
                }
            }
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            if (e.Button != MouseButtons.Left) return;

            PointF worldPt = ScreenToWorld(e.Location);
            var hitNode = HitTestNode(worldPt);
            if (hitNode != null)
            {
                var handler = NodeDoubleClicked;
                if (handler != null) handler(hitNode);
                return;
            }

            var hitEdge = HitTestEdge(worldPt);
            if (hitEdge != null)
            {
                var handler = EdgeDoubleClicked;
                if (handler != null) handler(hitEdge);
            }
        }

        // ─── Hit Testing & Geometry Math ──────────────────────────────────

        private AtlasGraphNode HitTestNode(PointF worldPt)
        {
            var nodes = _scene.GetNodes();
            for (int i = nodes.Count - 1; i >= 0; i--)
            {
                var n = nodes[i];
                float dx = worldPt.X - n.X;
                float dy = worldPt.Y - n.Y;
                float hitR = n.Radius + 7f;
                if (dx * dx + dy * dy <= hitR * hitR)
                    return n;

                // Also allow clicking on the label directly beneath the shape
                var labelBox = new RectangleF(n.X - n.Width * 0.45f, n.Y + n.Radius, n.Width * 0.9f, 22f);
                if (labelBox.Contains(worldPt))
                    return n;
            }
            return null;
        }

        private AtlasGraphEdge HitTestEdge(PointF worldPt)
        {
            float threshold = Math.Max(6f, 8f / Zoom);
            float threshSq = threshold * threshold;
            AtlasGraphEdge best = null;
            float bestDistSq = threshSq;

            foreach (var e in _scene.GetEdges())
            {
                // Sample 14 segments along the cubic Bezier
                PointF prev = e.P0;
                for (int s = 1; s <= 14; s++)
                {
                    float t = s / 14f;
                    PointF cur = EvalBezier(e.P0, e.P1, e.P2, e.P3, t);
                    float dSq = PointToSegmentDistSq(worldPt, prev, cur);
                    if (dSq < bestDistSq)
                    {
                        bestDistSq = dSq;
                        best = e;
                    }
                    prev = cur;
                }
            }
            return best;
        }

        private static PointF EvalBezier(PointF p0, PointF p1, PointF p2, PointF p3, float t)
        {
            float u = 1f - t;
            float tt = t * t;
            float uu = u * u;
            float uuu = uu * u;
            float ttt = tt * t;

            float x = uuu * p0.X + 3f * uu * t * p1.X + 3f * u * tt * p2.X + ttt * p3.X;
            float y = uuu * p0.Y + 3f * uu * t * p1.Y + 3f * u * tt * p2.Y + ttt * p3.Y;
            return new PointF(x, y);
        }

        private static float PointToSegmentDistSq(PointF p, PointF a, PointF b)
        {
            float vx = b.X - a.X;
            float vy = b.Y - a.Y;
            float lenSq = vx * vx + vy * vy;
            if (lenSq < 0.0001f)
            {
                float dx0 = p.X - a.X;
                float dy0 = p.Y - a.Y;
                return dx0 * dx0 + dy0 * dy0;
            }
            float t = ((p.X - a.X) * vx + (p.Y - a.Y) * vy) / lenSq;
            t = Math.Max(0f, Math.Min(1f, t));
            float projX = a.X + t * vx;
            float projY = a.Y + t * vy;
            float dx = p.X - projX;
            float dy = p.Y - projY;
            return dx * dx + dy * dy;
        }

        private static PointF[] MakeRegularPolygon(float cx, float cy, float r, int sides, double startDeg)
        {
            var pts = new PointF[sides];
            for (int i = 0; i < sides; i++)
            {
                double rad = (startDeg + i * (360.0 / sides)) * Math.PI / 180.0;
                pts[i] = new PointF(cx + (float)(Math.Cos(rad) * r), cy + (float)(Math.Sin(rad) * r));
            }
            return pts;
        }

        private static Rectangle NormalizeRect(Point a, Point b)
        {
            int x = Math.Min(a.X, b.X);
            int y = Math.Min(a.Y, b.Y);
            return new Rectangle(x, y, Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y));
        }

        private static string FormatNodeLabel(AtlasSymbol sym)
        {
            if (sym == null) return "";
            if (sym.Kind == AtlasSymbolKind.Function && !string.IsNullOrEmpty(sym.EnclosingClass))
                return sym.EnclosingClass + "." + sym.Name;
            return sym.ShortLabel;
        }
    }
}
