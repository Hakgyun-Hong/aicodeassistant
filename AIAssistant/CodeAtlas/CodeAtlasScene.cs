using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.Serialization.Json;
using System.Text;

namespace AIAssistant.CodeAtlas
{
    /// <summary>
    /// Central graph scene state and operations engine for Code Atlas.
    /// Completely decoupled from Visual Studio COM / UI threads so it is fast,
    /// deadlock-free, and unit-testable. All persistence is 100% local JSON.
    /// </summary>
    public sealed class CodeAtlasScene
    {
        private readonly Dictionary<string, AtlasGraphNode> _nodes = new Dictionary<string, AtlasGraphNode>(StringComparer.Ordinal);
        private readonly Dictionary<string, AtlasGraphEdge> _edges = new Dictionary<string, AtlasGraphEdge>(StringComparer.Ordinal);

        private readonly Dictionary<string, string> _nodeComments = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _edgeComments = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly HashSet<string> _ignoredSymbolIds = new HashSet<string>(StringComparer.Ordinal);
        private readonly Dictionary<string, AtlasBookmarkScheme> _schemes = new Dictionary<string, AtlasBookmarkScheme>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, AtlasRecentFile> _recentFiles = new Dictionary<string, AtlasRecentFile>(StringComparer.OrdinalIgnoreCase);

        // 50-slot selection history stack (Last / Next)
        private sealed class HistoryEntry
        {
            public string NodeId;
            public string EdgeKey;
        }
        private readonly List<HistoryEntry> _history = new List<HistoryEntry>();
        private int _historyIndex = -1;
        private bool _suppressHistory;

        // Quick search cycling state
        private string _lastSearchText = "";
        private int _lastSearchCycleIdx = -1;

        private long _lruCounter = 1;

        public CodeAtlasIndex Index { get; private set; } = new CodeAtlasIndex();

        public AtlasLayoutMode LayoutMode { get; set; } = AtlasLayoutMode.Layered;
        public AtlasSyncMode SyncMode { get; set; } = AtlasSyncMode.Off;
        public AtlasHighlightMode HighlightMode { get; set; } = AtlasHighlightMode.All;
        public int MaxVisibleNodes { get; set; } = 100; // 0 = unlimited
        public bool AutoFocus { get; set; } = true;
        public string ActiveSchemeName { get; set; }
        public string MarkedCustomEdgeSourceId { get; set; }
        public string CurrentWorkspacePath { get; private set; }

        public List<string> CustomExtensions { get; set; } = new List<string>(CodeAtlasIndex.DefaultExtensions);
        public List<string> IgnoredDirectories { get; set; } = new List<string>(CodeAtlasIndex.DefaultIgnoredDirectories);

        public event Action SceneChanged;
        public event Action<string> StatusMessage;

        // ─── Read-Only Accessors ──────────────────────────────────────────

        public List<AtlasGraphNode> GetNodes()
        {
            return _nodes.Values.ToList();
        }

        public List<AtlasGraphEdge> GetEdges()
        {
            return _edges.Values.ToList();
        }

        public AtlasGraphNode GetNode(string symbolId)
        {
            if (string.IsNullOrEmpty(symbolId)) return null;
            AtlasGraphNode n;
            return _nodes.TryGetValue(symbolId, out n) ? n : null;
        }

        public AtlasGraphEdge GetEdge(string edgeKey)
        {
            if (string.IsNullOrEmpty(edgeKey)) return null;
            AtlasGraphEdge e;
            return _edges.TryGetValue(edgeKey, out e) ? e : null;
        }

        public List<AtlasGraphNode> GetSelectedNodes()
        {
            return _nodes.Values.Where(n => n.IsSelected).ToList();
        }

        public List<AtlasGraphEdge> GetSelectedEdges()
        {
            return _edges.Values.Where(e => e.IsSelected).ToList();
        }

        public AtlasGraphNode GetPrimarySelectedNode()
        {
            return _nodes.Values
                .Where(n => n.IsSelected)
                .OrderByDescending(n => n.LruTick)
                .FirstOrDefault();
        }

        public AtlasGraphEdge GetPrimarySelectedEdge()
        {
            return _edges.Values
                .Where(e => e.IsSelected)
                .OrderByDescending(e => e.LruTick)
                .FirstOrDefault();
        }

        public List<string> GetIgnoredSymbolIds()
        {
            return _ignoredSymbolIds.OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToList();
        }

        public List<AtlasBookmarkScheme> GetAllSchemes()
        {
            return _schemes.Values.OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }

        public List<AtlasBookmarkScheme> GetRelevantSchemes(int maxCount = 10)
        {
            var selNodes = new HashSet<string>(_nodes.Values.Where(n => n.IsSelected).Select(n => n.SymbolId), StringComparer.Ordinal);
            var selEdges = new HashSet<string>(_edges.Values.Where(e => e.IsSelected).Select(e => e.Key), StringComparer.Ordinal);

            var all = GetAllSchemes();
            if (selNodes.Count == 0 && selEdges.Count == 0)
                return all.Take(maxCount).ToList();

            var relevant = all
                .Where(s =>
                    (s.NodeIds != null && s.NodeIds.Any(id => selNodes.Contains(id))) ||
                    (s.EdgeKeys != null && s.EdgeKeys.Any(k => selEdges.Contains(k))))
                .ToList();

            if (relevant.Count == 0)
                return all.Take(maxCount).ToList();

            return relevant.Take(maxCount).ToList();
        }

        public List<AtlasRecentFile> GetTopRecentFiles(int maxCount = 10)
        {
            return _recentFiles.Values
                .OrderByDescending(r => r.DwellScore)
                .ThenByDescending(r => r.LastVisitedTicks)
                .Take(maxCount)
                .ToList();
        }

        // ─── Graph Mutation & Node Management ─────────────────────────────

        public void ClearGraph()
        {
            _nodes.Clear();
            _edges.Clear();
            _history.Clear();
            _historyIndex = -1;
            MarkedCustomEdgeSourceId = null;
            ActiveSchemeName = null;
            RaiseSceneChanged();
        }

        public AtlasGraphNode AddSymbol(AtlasSymbol symbol, bool select = true, bool runLayout = true, PointF? nearPos = null)
        {
            if (symbol == null) return null;
            if (_ignoredSymbolIds.Contains(symbol.Id))
            {
                RaiseStatus("Symbol is in Ignore list: " + symbol.DisplayName);
                return null;
            }

            AtlasGraphNode node;
            bool isNew = !_nodes.TryGetValue(symbol.Id, out node);
            if (isNew)
            {
                node = CreateGraphNode(symbol, nearPos);
                _nodes[symbol.Id] = node;
                AutoLinkExistingNodes(node.SymbolId);
            }
            else
            {
                node.Symbol = symbol;
                node.LruTick = ++_lruCounter;
            }

            if (select)
            {
                SelectSingleNode(node.SymbolId, recordHistory: true);
            }

            if (isNew)
            {
                EnforceMaxNodes();
            }

            RefreshEdgeMetadata();
            if (runLayout)
            {
                Relayout(node.SymbolId);
            }
            RaiseSceneChanged();
            return node;
        }

        public AtlasGraphNode AddCodePosition(string filePath, int line, int column, string previewLabel = null, bool select = true, PointF? nearPos = null)
        {
            if (string.IsNullOrEmpty(filePath)) return null;

            string fileName = Path.GetFileName(filePath);
            string uniqueKey = filePath + " (" + line + "," + column + ")";
            string id = CodeAtlasFileParser.MakeSymbolId(AtlasSymbolKind.CodePosition, uniqueKey);

            string shortName = string.IsNullOrWhiteSpace(previewLabel)
                ? (fileName + ":" + line)
                : (fileName + ":" + line + " " + TrimPreview(previewLabel, 28));

            var sym = new AtlasSymbol
            {
                Id = id,
                UniqueName = uniqueKey,
                Name = shortName,
                Kind = AtlasSymbolKind.CodePosition,
                FilePath = filePath,
                StartLine = Math.Max(1, line),
                EndLine = Math.Max(1, line),
                Column = Math.Max(1, column),
                Signature = previewLabel ?? ""
            };

            return AddSymbol(sym, select: select, runLayout: true, nearPos: nearPos);
        }

        /// <summary>
        /// Converts a CodePosition node into its enclosing real indexed symbol (Alt+U on a CodePosition).
        /// </summary>
        public AtlasGraphNode ConvertCodePositionToSymbol(string codePosNodeId)
        {
            var cpNode = GetNode(codePosNodeId);
            if (cpNode == null || cpNode.Symbol.Kind != AtlasSymbolKind.CodePosition)
                return null;

            var enclosing = Index.FindEnclosingSymbol(cpNode.Symbol.FilePath, cpNode.Symbol.StartLine);
            if (enclosing == null)
            {
                RaiseStatus("No enclosing symbol found at " + cpNode.Symbol.FilePath + ":" + cpNode.Symbol.StartLine);
                return null;
            }

            var pos = new PointF(cpNode.X, cpNode.Y);
            var existingEdges = _edges.Values
                .Where(e => e.SourceId == codePosNodeId || e.TargetId == codePosNodeId)
                .ToList();

            var newNode = AddSymbol(enclosing, select: true, runLayout: false, nearPos: pos);
            if (newNode == null) return null;

            // Preserve custom/reference links by re-attaching them to the real symbol
            foreach (var e in existingEdges)
            {
                string src = (e.SourceId == codePosNodeId) ? newNode.SymbolId : e.SourceId;
                string dst = (e.TargetId == codePosNodeId) ? newNode.SymbolId : e.TargetId;
                if (src != dst)
                {
                    AddEdgeInternal(src, dst, e.Kind, e.IsCustom, e.CallOrder, e.CallSiteLine, e.CallSiteColumn);
                }
            }

            RemoveNodeInternal(codePosNodeId);
            RefreshEdgeMetadata();
            Relayout(newNode.SymbolId);
            RaiseSceneChanged();
            RaiseStatus("Converted code position to " + enclosing.DisplayName);
            return newNode;
        }

        // ─── Graph Expansion Commands (Full CodeAtlas Feature Parity) ─────

        /// <summary>Alt+C: Expand Callers, Variable Users, Included-By Files, and Dependent Projects.</summary>
        public int ExpandCallers(IEnumerable<string> nodeIds = null)
        {
            var targets = ResolveTargetNodeIds(nodeIds);
            int added = 0;
            string anchor = targets.FirstOrDefault();

            foreach (var id in targets)
            {
                var node = GetNode(id);
                if (node == null) continue;

                var incoming = Index.GetIncoming(id,
                    AtlasRelationKind.Call,
                    AtlasRelationKind.Use,
                    AtlasRelationKind.Include,
                    AtlasRelationKind.ProjectDep);

                foreach (var rel in incoming)
                {
                    if (_ignoredSymbolIds.Contains(rel.SourceId)) continue;
                    var srcSym = Index.GetSymbol(rel.SourceId);
                    if (srcSym == null) continue;

                    bool existed = _nodes.ContainsKey(srcSym.Id);
                    EnsureNodeInternal(srcSym, new PointF(node.X - 220f, node.Y));
                    if (AddEdgeInternal(rel.SourceId, rel.TargetId, rel.Kind, false, rel.CallOrder, rel.CallSiteLine, rel.CallSiteColumn) || !existed)
                        added++;
                }
            }

            FinalizeExpansion(anchor, added, "callers / usages");
            return added;
        }

        /// <summary>Alt+V: Expand Callees (in CallOrder), Used Variables, Includes, and Referenced Projects.</summary>
        public int ExpandCallees(IEnumerable<string> nodeIds = null)
        {
            var targets = ResolveTargetNodeIds(nodeIds);
            int added = 0;
            string anchor = targets.FirstOrDefault();

            foreach (var id in targets)
            {
                var node = GetNode(id);
                if (node == null) continue;

                var outgoing = Index.GetOutgoing(id,
                    AtlasRelationKind.Call,
                    AtlasRelationKind.Use,
                    AtlasRelationKind.Include,
                    AtlasRelationKind.ProjectDep)
                    .OrderBy(r => r.Kind == AtlasRelationKind.Call ? 0 : 1)
                    .ThenBy(r => r.CallOrder)
                    .ToList();

                // Add all Call/ProjectDep/Include edges, and incrementally add 1 unshown Use variable per press (like CodeAtlas)
                int varAddedForThisNode = 0;
                foreach (var rel in outgoing)
                {
                    if (_ignoredSymbolIds.Contains(rel.TargetId)) continue;
                    var dstSym = Index.GetSymbol(rel.TargetId);
                    if (dstSym == null) continue;

                    if (rel.Kind == AtlasRelationKind.Use && dstSym.Kind == AtlasSymbolKind.Variable)
                    {
                        if (_nodes.ContainsKey(dstSym.Id))
                        {
                            AddEdgeInternal(rel.SourceId, rel.TargetId, rel.Kind, false, rel.CallOrder, rel.CallSiteLine, rel.CallSiteColumn);
                            continue;
                        }
                        if (varAddedForThisNode >= 3) continue; // reveal up to 3 vars per press to keep graph clean
                        varAddedForThisNode++;
                    }

                    bool existed = _nodes.ContainsKey(dstSym.Id);
                    EnsureNodeInternal(dstSym, new PointF(node.X + 220f, node.Y));
                    if (AddEdgeInternal(rel.SourceId, rel.TargetId, rel.Kind, false, rel.CallOrder, rel.CallSiteLine, rel.CallSiteColumn) || !existed)
                        added++;
                }
            }

            FinalizeExpansion(anchor, added, "callees / usages");
            return added;
        }

        /// <summary>Alt+B: Expand Base and Derived Classes / Interfaces.</summary>
        public int ExpandHierarchy(IEnumerable<string> nodeIds = null)
        {
            var targets = ResolveTargetNodeIds(nodeIds);
            int added = 0;
            string anchor = targets.FirstOrDefault();

            foreach (var id in targets)
            {
                var node = GetNode(id);
                if (node == null) continue;

                foreach (var rel in Index.GetIncoming(id, AtlasRelationKind.Inherit))
                {
                    if (_ignoredSymbolIds.Contains(rel.SourceId)) continue;
                    var baseSym = Index.GetSymbol(rel.SourceId);
                    if (baseSym == null) continue;
                    bool existed = _nodes.ContainsKey(baseSym.Id);
                    EnsureNodeInternal(baseSym, new PointF(node.X - 220f, node.Y));
                    if (AddEdgeInternal(rel.SourceId, rel.TargetId, AtlasRelationKind.Inherit, false, 0, 0, 0) || !existed)
                        added++;
                }

                foreach (var rel in Index.GetOutgoing(id, AtlasRelationKind.Inherit))
                {
                    if (_ignoredSymbolIds.Contains(rel.TargetId)) continue;
                    var derivedSym = Index.GetSymbol(rel.TargetId);
                    if (derivedSym == null) continue;
                    bool existed = _nodes.ContainsKey(derivedSym.Id);
                    EnsureNodeInternal(derivedSym, new PointF(node.X + 220f, node.Y));
                    if (AddEdgeInternal(rel.SourceId, rel.TargetId, AtlasRelationKind.Inherit, false, 0, 0, 0) || !existed)
                        added++;
                }
            }

            FinalizeExpansion(anchor, added, "base / derived types");
            return added;
        }

        /// <summary>Alt+O: Expand Overridden &amp; Overriding Virtual / Interface Methods.</summary>
        public int ExpandOverrides(IEnumerable<string> nodeIds = null)
        {
            var targets = ResolveTargetNodeIds(nodeIds);
            int added = 0;
            string anchor = targets.FirstOrDefault();

            foreach (var id in targets)
            {
                var node = GetNode(id);
                if (node == null) continue;

                foreach (var rel in Index.GetIncoming(id, AtlasRelationKind.Override))
                {
                    if (_ignoredSymbolIds.Contains(rel.SourceId)) continue;
                    var baseFn = Index.GetSymbol(rel.SourceId);
                    if (baseFn == null) continue;
                    bool existed = _nodes.ContainsKey(baseFn.Id);
                    EnsureNodeInternal(baseFn, new PointF(node.X - 220f, node.Y));
                    if (AddEdgeInternal(rel.SourceId, rel.TargetId, AtlasRelationKind.Override, false, 0, 0, 0) || !existed)
                        added++;
                }

                foreach (var rel in Index.GetOutgoing(id, AtlasRelationKind.Override))
                {
                    if (_ignoredSymbolIds.Contains(rel.TargetId)) continue;
                    var ovFn = Index.GetSymbol(rel.TargetId);
                    if (ovFn == null) continue;
                    bool existed = _nodes.ContainsKey(ovFn.Id);
                    EnsureNodeInternal(ovFn, new PointF(node.X + 220f, node.Y));
                    if (AddEdgeInternal(rel.SourceId, rel.TargetId, AtlasRelationKind.Override, false, 0, 0, 0) || !existed)
                        added++;
                }
            }

            FinalizeExpansion(anchor, added, "overrides");
            return added;
        }

        /// <summary>
        /// Alt+M: Incrementally reveal members (1 child container/type, 1 variable, 1 largest function by LineCount)
        /// plus parent container — faithful to CodeAtlasVSIX's signature Alt+M interaction!
        /// </summary>
        public int ExpandMembers(IEnumerable<string> nodeIds = null)
        {
            var targets = ResolveTargetNodeIds(nodeIds);
            int added = 0;
            string anchor = targets.FirstOrDefault();

            foreach (var id in targets)
            {
                var node = GetNode(id);
                if (node == null) continue;

                // 1. Parent container(s)
                foreach (var rel in Index.GetIncoming(id, AtlasRelationKind.Member))
                {
                    if (_ignoredSymbolIds.Contains(rel.SourceId)) continue;
                    var parentSym = Index.GetSymbol(rel.SourceId);
                    if (parentSym == null) continue;
                    bool existed = _nodes.ContainsKey(parentSym.Id);
                    EnsureNodeInternal(parentSym, new PointF(node.X - 200f, node.Y));
                    if (AddEdgeInternal(rel.SourceId, rel.TargetId, AtlasRelationKind.Member, false, 0, 0, 0) || !existed)
                        added++;
                }

                // 2. Child members — incremental reveal by bucket
                var memberSyms = Index.GetOutgoing(id, AtlasRelationKind.Member)
                    .Where(r => !_ignoredSymbolIds.Contains(r.TargetId))
                    .Select(r => Index.GetSymbol(r.TargetId))
                    .Where(s => s != null && !_nodes.ContainsKey(s.Id))
                    .ToList();

                var toReveal = new List<AtlasSymbol>();

                // Pick 1 child container (Directory / File / Namespace)
                var childContainer = memberSyms.FirstOrDefault(s =>
                    s.Kind == AtlasSymbolKind.Directory || s.Kind == AtlasSymbolKind.File || s.Kind == AtlasSymbolKind.Namespace);
                if (childContainer != null) toReveal.Add(childContainer);

                // Pick 1 child type (Class / Struct / Interface / Enum / Typedef)
                var childType = memberSyms.FirstOrDefault(s =>
                    s.Kind == AtlasSymbolKind.Class || s.Kind == AtlasSymbolKind.Struct ||
                    s.Kind == AtlasSymbolKind.Interface || s.Kind == AtlasSymbolKind.Enum || s.Kind == AtlasSymbolKind.Typedef);
                if (childType != null) toReveal.Add(childType);

                // Pick 1 child Variable
                var childVar = memberSyms.FirstOrDefault(s => s.Kind == AtlasSymbolKind.Variable);
                if (childVar != null) toReveal.Add(childVar);

                // Pick 1 largest Function (by LineCount descending)
                var childFunc = memberSyms
                    .Where(s => s.Kind == AtlasSymbolKind.Function)
                    .OrderByDescending(s => s.LineCount)
                    .FirstOrDefault();
                if (childFunc != null) toReveal.Add(childFunc);

                foreach (var child in toReveal)
                {
                    EnsureNodeInternal(child, new PointF(node.X + 200f, node.Y));
                    AddEdgeInternal(id, child.Id, AtlasRelationKind.Member, false, 0, 0, 0);
                    added++;
                }
            }

            FinalizeExpansion(anchor, added, "members");
            return added;
        }

        /// <summary>Alt+S: Show all symbols sharing the same short name.</summary>
        public int ExpandSimilar(IEnumerable<string> nodeIds = null)
        {
            var targets = ResolveTargetNodeIds(nodeIds);
            int added = 0;
            string anchor = targets.FirstOrDefault();

            foreach (var id in targets)
            {
                var node = GetNode(id);
                if (node == null) continue;

                var similar = Index.FindSimilarByName(node.Symbol.Name);
                foreach (var sim in similar)
                {
                    if (sim.Id == id || _ignoredSymbolIds.Contains(sim.Id)) continue;
                    bool existed = _nodes.ContainsKey(sim.Id);
                    EnsureNodeInternal(sim, new PointF(node.X + 180f, node.Y + 40f));
                    if (AddEdgeInternal(id, sim.Id, AtlasRelationKind.Reference, false, 0, 0, 0) || !existed)
                        added++;
                }
            }

            FinalizeExpansion(anchor, added, "similar symbols");
            return added;
        }

        /// <summary>
        /// Alt+U: On a CodePosition node, converts it into the real enclosing symbol.
        /// On any other node, performs a fast 100% local solution-wide reference search
        /// and attaches CodePosition + File nodes (never touches VS Find Results 1!).
        /// </summary>
        public int ExpandReferencesOrConvert(IEnumerable<string> nodeIds = null, int maxHits = 25)
        {
            var targets = ResolveTargetNodeIds(nodeIds);
            if (targets.Count == 0) return 0;

            // If primary selected node is a CodePosition, convert it to its enclosing symbol
            var firstNode = GetNode(targets[0]);
            if (firstNode != null && firstNode.Symbol.Kind == AtlasSymbolKind.CodePosition)
            {
                return ConvertCodePositionToSymbol(firstNode.SymbolId) != null ? 1 : 0;
            }

            int added = 0;
            string anchor = targets[0];

            foreach (var id in targets)
            {
                var node = GetNode(id);
                if (node == null || string.IsNullOrWhiteSpace(node.Symbol.Name)) continue;

                var hits = Index.FindReferencesLocal(node.Symbol.Name, maxHits: maxHits);
                foreach (var hit in hits)
                {
                    // Skip the symbol's own declaration line
                    if (string.Equals(hit.FilePath, node.Symbol.FilePath, StringComparison.OrdinalIgnoreCase) &&
                        hit.Line == node.Symbol.StartLine)
                        continue;

                    // Prefer linking to the enclosing function if indexed, otherwise create a CodePosition node
                    var enc = Index.FindEnclosingSymbol(hit.FilePath, hit.Line);
                    if (enc != null && enc.Id != id && !_ignoredSymbolIds.Contains(enc.Id))
                    {
                        bool existed = _nodes.ContainsKey(enc.Id);
                        EnsureNodeInternal(enc, new PointF(node.X - 200f, node.Y));
                        if (AddEdgeInternal(enc.Id, id, AtlasRelationKind.Reference, false, 0, hit.Line, hit.Column) || !existed)
                            added++;
                    }
                    else
                    {
                        var cpNode = AddCodePosition(hit.FilePath, hit.Line, hit.Column, hit.Preview, select: false, nearPos: new PointF(node.X - 200f, node.Y));
                        if (cpNode != null)
                        {
                            AddEdgeInternal(cpNode.SymbolId, id, AtlasRelationKind.Reference, false, 0, hit.Line, hit.Column);
                            added++;
                        }
                    }
                }
            }

            FinalizeExpansion(anchor, added, "local references");
            return added;
        }

        public int ShowAllProjects()
        {
            var projects = Index.GetAllProjects();
            if (projects.Count == 0)
            {
                RaiseStatus("No .csproj / .vcxproj projects found in indexed directory.");
                return 0;
            }

            int added = 0;
            foreach (var p in projects)
            {
                if (_ignoredSymbolIds.Contains(p.Id)) continue;
                bool existed = _nodes.ContainsKey(p.Id);
                EnsureNodeInternal(p, null);
                if (!existed) added++;
            }

            foreach (var p in projects)
            {
                foreach (var dep in Index.GetOutgoing(p.Id, AtlasRelationKind.ProjectDep))
                {
                    if (_nodes.ContainsKey(dep.SourceId) && _nodes.ContainsKey(dep.TargetId))
                    {
                        AddEdgeInternal(dep.SourceId, dep.TargetId, AtlasRelationKind.ProjectDep, false, 0, 0, 0);
                    }
                }
            }

            RefreshEdgeMetadata();
            Relayout(projects[0].Id);
            RaiseSceneChanged();
            RaiseStatus("Showing " + projects.Count + " projects.");
            return added;
        }

        // ─── Selection, History & Navigation ──────────────────────────────

        public void ClearSelection()
        {
            foreach (var n in _nodes.Values) n.IsSelected = false;
            foreach (var e in _edges.Values) e.IsSelected = false;
            RefreshEdgeMetadata();
            RaiseSceneChanged();
        }

        public void SelectSingleNode(string symbolId, bool recordHistory = true)
        {
            foreach (var n in _nodes.Values) n.IsSelected = false;
            foreach (var e in _edges.Values) e.IsSelected = false;

            AtlasGraphNode target;
            if (!string.IsNullOrEmpty(symbolId) && _nodes.TryGetValue(symbolId, out target))
            {
                target.IsSelected = true;
                target.LruTick = ++_lruCounter;
                if (recordHistory) PushHistory(symbolId, null);
            }
            RefreshEdgeMetadata();
            RaiseSceneChanged();
        }

        public void ToggleNodeSelection(string symbolId)
        {
            AtlasGraphNode target;
            if (!string.IsNullOrEmpty(symbolId) && _nodes.TryGetValue(symbolId, out target))
            {
                target.IsSelected = !target.IsSelected;
                if (target.IsSelected) target.LruTick = ++_lruCounter;
            }
            RefreshEdgeMetadata();
            RaiseSceneChanged();
        }

        public void SelectSingleEdge(string edgeKey, bool recordHistory = true)
        {
            foreach (var n in _nodes.Values) n.IsSelected = false;
            foreach (var e in _edges.Values) e.IsSelected = false;

            AtlasGraphEdge target;
            if (!string.IsNullOrEmpty(edgeKey) && _edges.TryGetValue(edgeKey, out target))
            {
                target.IsSelected = true;
                target.LruTick = ++_lruCounter;
                if (recordHistory) PushHistory(null, edgeKey);
            }
            RefreshEdgeMetadata();
            RaiseSceneChanged();
        }

        public void SelectNodesInRect(RectangleF worldRect, bool additive)
        {
            if (!additive)
            {
                foreach (var n in _nodes.Values) n.IsSelected = false;
                foreach (var e in _edges.Values) e.IsSelected = false;
            }

            foreach (var n in _nodes.Values)
            {
                if (worldRect.IntersectsWith(n.Bounds))
                {
                    n.IsSelected = true;
                    n.LruTick = ++_lruCounter;
                }
            }

            RefreshEdgeMetadata();
            RaiseSceneChanged();
        }

        /// <summary>
        /// Directional spatial navigation (Alt+I/K/J/L &amp; Arrow keys) across nodes and edges.
        /// Returns the newly focused node or edge so the VS bridge can jump the editor cursor!
        /// </summary>
        public object NavigateNeighbor(AtlasDirection dir)
        {
            var selEdge = GetPrimarySelectedEdge();
            if (selEdge != null)
            {
                if (dir == AtlasDirection.Left)
                {
                    SelectSingleNode(selEdge.SourceId, true);
                    return GetNode(selEdge.SourceId);
                }
                if (dir == AtlasDirection.Right)
                {
                    SelectSingleNode(selEdge.TargetId, true);
                    return GetNode(selEdge.TargetId);
                }

                // Up/Down between sibling edges sharing the same source or target
                var siblings = _edges.Values
                    .Where(e => e.SourceId == selEdge.SourceId || e.TargetId == selEdge.TargetId)
                    .OrderBy(e => e.MidPoint.Y)
                    .ToList();
                int idx = siblings.FindIndex(e => e.Key == selEdge.Key);
                if (idx >= 0)
                {
                    int next = (dir == AtlasDirection.Up) ? idx - 1 : idx + 1;
                    if (next >= 0 && next < siblings.Count)
                    {
                        SelectSingleEdge(siblings[next].Key, true);
                        return siblings[next];
                    }
                }
                return selEdge;
            }

            var selNode = GetPrimarySelectedNode();
            if (selNode == null)
            {
                var first = _nodes.Values.FirstOrDefault();
                if (first != null) SelectSingleNode(first.SymbolId, true);
                return first;
            }

            // Left/Right first checks connected incoming/outgoing edges (matching CodeAtlas edge-stepping UX)
            if (dir == AtlasDirection.Right)
            {
                var outEdge = _edges.Values
                    .Where(e => e.SourceId == selNode.SymbolId)
                    .OrderBy(e => e.CallOrder > 0 ? e.CallOrder : int.MaxValue)
                    .ThenBy(e => Math.Abs(e.MidPoint.Y - selNode.Y))
                    .FirstOrDefault();
                if (outEdge != null)
                {
                    SelectSingleEdge(outEdge.Key, true);
                    return outEdge;
                }
            }
            else if (dir == AtlasDirection.Left)
            {
                var inEdge = _edges.Values
                    .Where(e => e.TargetId == selNode.SymbolId)
                    .OrderBy(e => Math.Abs(e.MidPoint.Y - selNode.Y))
                    .FirstOrDefault();
                if (inEdge != null)
                {
                    SelectSingleEdge(inEdge.Key, true);
                    return inEdge;
                }
            }

            // Fallback: geometric nearest neighbor node in the requested half-plane
            AtlasGraphNode best = null;
            double bestDist = double.MaxValue;
            foreach (var cand in _nodes.Values)
            {
                if (cand.SymbolId == selNode.SymbolId) continue;
                float dx = cand.X - selNode.X;
                float dy = cand.Y - selNode.Y;

                bool inCone = false;
                switch (dir)
                {
                    case AtlasDirection.Up: inCone = dy < -5f && Math.Abs(dx) < Math.Abs(dy) * 2.5f + 120f; break;
                    case AtlasDirection.Down: inCone = dy > 5f && Math.Abs(dx) < Math.Abs(dy) * 2.5f + 120f; break;
                    case AtlasDirection.Left: inCone = dx < -5f; break;
                    case AtlasDirection.Right: inCone = dx > 5f; break;
                }
                if (!inCone) continue;

                double dist = Math.Sqrt(dx * dx + dy * dy);
                if (dist < bestDist)
                {
                    bestDist = dist;
                    best = cand;
                }
            }

            if (best != null)
            {
                SelectSingleNode(best.SymbolId, true);
                return best;
            }
            return selNode;
        }

        /// <summary>Ctrl+Alt+I / Ctrl+Alt+K: Step through outgoing calls in exact CallOrder (1, 2, 3...).</summary>
        public AtlasGraphEdge NavigateCallOrder(int delta)
        {
            string callerId = null;
            var selEdge = GetPrimarySelectedEdge();
            if (selEdge != null)
            {
                callerId = selEdge.SourceId;
            }
            else
            {
                var selNode = GetPrimarySelectedNode();
                if (selNode != null) callerId = selNode.SymbolId;
            }
            if (string.IsNullOrEmpty(callerId)) return null;

            var ordered = _edges.Values
                .Where(e => e.SourceId == callerId && e.CallOrder > 0)
                .OrderBy(e => e.CallOrder)
                .ToList();

            if (ordered.Count == 0) return null;

            int targetIdx = 0;
            if (selEdge != null)
            {
                int cur = ordered.FindIndex(e => e.Key == selEdge.Key);
                if (cur >= 0)
                    targetIdx = (cur + delta + ordered.Count) % ordered.Count;
            }
            else if (delta < 0)
            {
                targetIdx = ordered.Count - 1;
            }

            var nextEdge = ordered[targetIdx];
            SelectSingleEdge(nextEdge.Key, true);
            return nextEdge;
        }

        public object HistoryBack()
        {
            if (_historyIndex <= 0) return null;
            _historyIndex--;
            return ApplyHistoryEntry(_history[_historyIndex]);
        }

        public object HistoryForward()
        {
            if (_historyIndex < 0 || _historyIndex >= _history.Count - 1) return null;
            _historyIndex++;
            return ApplyHistoryEntry(_history[_historyIndex]);
        }

        private object ApplyHistoryEntry(HistoryEntry entry)
        {
            _suppressHistory = true;
            try
            {
                if (!string.IsNullOrEmpty(entry.NodeId) && _nodes.ContainsKey(entry.NodeId))
                {
                    SelectSingleNode(entry.NodeId, false);
                    return _nodes[entry.NodeId];
                }
                if (!string.IsNullOrEmpty(entry.EdgeKey) && _edges.ContainsKey(entry.EdgeKey))
                {
                    SelectSingleEdge(entry.EdgeKey, false);
                    return _edges[entry.EdgeKey];
                }
                return null;
            }
            finally
            {
                _suppressHistory = false;
            }
        }

        private void PushHistory(string nodeId, string edgeKey)
        {
            if (_suppressHistory) return;
            if (_historyIndex >= 0 && _historyIndex < _history.Count)
            {
                var cur = _history[_historyIndex];
                if (cur.NodeId == nodeId && cur.EdgeKey == edgeKey) return;
            }
            if (_historyIndex < _history.Count - 1)
            {
                _history.RemoveRange(_historyIndex + 1, _history.Count - _historyIndex - 1);
            }
            _history.Add(new HistoryEntry { NodeId = nodeId, EdgeKey = edgeKey });
            if (_history.Count > 50)
            {
                _history.RemoveAt(0);
            }
            _historyIndex = _history.Count - 1;
        }

        // ─── Editing: Anchors, Custom Edges, Delete, Ignore, Comments ─────

        public void ToggleAnchorSelected()
        {
            var selected = GetSelectedNodes();
            if (selected.Count == 0) return;

            bool anyUnanchored = selected.Any(n => !n.IsAnchored);
            foreach (var n in selected)
                n.IsAnchored = anyUnanchored;

            RaiseSceneChanged();
            RaiseStatus(anyUnanchored ? "Anchored " + selected.Count + " node(s)." : "Unanchored " + selected.Count + " node(s).");
        }

        public void MarkCustomEdgeSource()
        {
            var sel = GetPrimarySelectedNode();
            if (sel == null) return;
            MarkedCustomEdgeSourceId = sel.SymbolId;
            RaiseStatus("Custom edge source marked: " + sel.Symbol.DisplayName + " (select target and press Alt+E)");
            RaiseSceneChanged();
        }

        public AtlasGraphEdge ConnectCustomEdgeToSelected()
        {
            var dst = GetPrimarySelectedNode();
            if (dst == null || string.IsNullOrEmpty(MarkedCustomEdgeSourceId))
            {
                RaiseStatus("Mark a source node first with Alt+W.");
                return null;
            }
            return CreateCustomEdge(MarkedCustomEdgeSourceId, dst.SymbolId);
        }

        public AtlasGraphEdge CreateCustomEdge(string sourceId, string targetId)
        {
            if (string.IsNullOrEmpty(sourceId) || string.IsNullOrEmpty(targetId) || sourceId == targetId)
                return null;
            if (!_nodes.ContainsKey(sourceId) || !_nodes.ContainsKey(targetId))
                return null;

            AddEdgeInternal(sourceId, targetId, AtlasRelationKind.Custom, isCustom: true, callOrder: 0, callLine: 0, callCol: 0);
            string key = AtlasGraphEdge.BuildKey(sourceId, targetId, AtlasRelationKind.Custom);
            var edge = GetEdge(key);
            RefreshEdgeMetadata();
            Relayout(targetId);
            RaiseSceneChanged();
            RaiseStatus("Created custom edge.");
            return edge;
        }

        public void DeleteSelected()
        {
            var selNodes = GetSelectedNodes().Select(n => n.SymbolId).ToList();
            var selEdges = GetSelectedEdges().Select(e => e.Key).ToList();

            foreach (var ek in selEdges)
                _edges.Remove(ek);

            foreach (var id in selNodes)
                RemoveNodeInternal(id);

            RefreshEdgeMetadata();
            Relayout(null);
            RaiseSceneChanged();
        }

        /// <summary>Alt+D: Delete least-recently-used adjacent neighbor(s) of selected node.</summary>
        public int DeleteNearby()
        {
            var sel = GetPrimarySelectedNode();
            if (sel == null) return 0;

            var adjacentIds = _edges.Values
                .Where(e => e.SourceId == sel.SymbolId || e.TargetId == sel.SymbolId)
                .Select(e => e.SourceId == sel.SymbolId ? e.TargetId : e.SourceId)
                .Distinct(StringComparer.Ordinal)
                .Select(id => GetNode(id))
                .Where(n => n != null && !n.IsAnchored && !n.IsSelected)
                .OrderBy(n => n.LruTick)
                .ToList();

            if (adjacentIds.Count == 0) return 0;

            // Remove all non-anchored adjacent leaf/old nodes (matching CodeAtlas cleanup UX)
            int count = 0;
            foreach (var adj in adjacentIds)
            {
                RemoveNodeInternal(adj.SymbolId);
                count++;
            }

            RefreshEdgeMetadata();
            Relayout(sel.SymbolId);
            RaiseSceneChanged();
            RaiseStatus("Removed " + count + " nearby node(s).");
            return count;
        }

        /// <summary>Alt+N: Delete selected node(s) and add to Stop/Ignore list.</summary>
        public void DeleteAndIgnoreSelected()
        {
            var selNodes = GetSelectedNodes();
            if (selNodes.Count == 0) return;

            foreach (var n in selNodes)
            {
                _ignoredSymbolIds.Add(n.SymbolId);
                RemoveNodeInternal(n.SymbolId);
            }

            RefreshEdgeMetadata();
            Relayout(null);
            RaiseSceneChanged();
            RaiseStatus("Ignored and removed " + selNodes.Count + " symbol(s).");
        }

        public void RemoveIgnoredSymbol(string symbolId)
        {
            if (_ignoredSymbolIds.Remove(symbolId))
                RaiseSceneChanged();
        }

        public void ClearIgnoredSymbols()
        {
            _ignoredSymbolIds.Clear();
            RaiseSceneChanged();
        }

        public void SetNodeComment(string symbolId, string comment)
        {
            if (string.IsNullOrEmpty(symbolId)) return;
            comment = (comment ?? "").Trim();
            if (string.IsNullOrEmpty(comment))
                _nodeComments.Remove(symbolId);
            else
                _nodeComments[symbolId] = comment;

            var node = GetNode(symbolId);
            if (node != null)
            {
                node.Comment = comment;
                UpdateNodeMetrics(node);
            }
            RaiseSceneChanged();
        }

        public void SetEdgeComment(string edgeKey, string comment)
        {
            if (string.IsNullOrEmpty(edgeKey)) return;
            comment = (comment ?? "").Trim();
            if (string.IsNullOrEmpty(comment))
                _edgeComments.Remove(edgeKey);
            else
                _edgeComments[edgeKey] = comment;

            var edge = GetEdge(edgeKey);
            if (edge != null) edge.Comment = comment;
            RaiseSceneChanged();
        }

        // ─── Bookmarks / Schemes (Saved Subgraphs) ────────────────────────

        public AtlasBookmarkScheme SaveOrReplaceScheme(string name, int? colorArgb = null)
        {
            name = (name ?? "").Trim();
            if (string.IsNullOrEmpty(name)) return null;

            int color = colorArgb.HasValue
                ? colorArgb.Value
                : (_schemes.ContainsKey(name) ? _schemes[name].ColorArgb : AtlasColorHelper.PickSchemeColor(_schemes.Count));

            var scheme = new AtlasBookmarkScheme
            {
                Name = name,
                ColorArgb = color,
                NodeIds = _nodes.Keys.ToList(),
                EdgeKeys = _edges.Keys.ToList()
            };

            _schemes[name] = scheme;
            ActiveSchemeName = name;
            RefreshEdgeMetadata();
            RaiseSceneChanged();
            RaiseStatus("Saved bookmark '" + name + "' (" + scheme.NodeIds.Count + " nodes, " + scheme.EdgeKeys.Count + " edges).");
            return scheme;
        }

        public bool ShowScheme(string name)
        {
            AtlasBookmarkScheme scheme;
            if (string.IsNullOrEmpty(name) || !_schemes.TryGetValue(name, out scheme))
                return false;

            ActiveSchemeName = scheme.Name;
            int restored = 0;

            if (scheme.NodeIds != null)
            {
                foreach (var id in scheme.NodeIds)
                {
                    if (_nodes.ContainsKey(id)) continue;
                    var sym = Index.GetSymbol(id);
                    if (sym != null)
                    {
                        EnsureNodeInternal(sym, null);
                        restored++;
                    }
                }
            }

            if (scheme.EdgeKeys != null)
            {
                foreach (var ek in scheme.EdgeKeys)
                {
                    if (_edges.ContainsKey(ek)) continue;
                    // Parse key: src->dst#kind
                    string src, dst;
                    AtlasRelationKind kind;
                    if (TryParseEdgeKey(ek, out src, out dst, out kind) &&
                        _nodes.ContainsKey(src) && _nodes.ContainsKey(dst))
                    {
                        AddEdgeInternal(src, dst, kind, kind == AtlasRelationKind.Custom, 0, 0, 0);
                    }
                }
            }

            RefreshEdgeMetadata();
            Relayout(null);
            RaiseSceneChanged();
            RaiseStatus("Loaded bookmark '" + scheme.Name + "' (" + restored + " restored).");
            return true;
        }

        public bool DeleteScheme(string name)
        {
            if (string.IsNullOrEmpty(name) || !_schemes.Remove(name))
                return false;
            if (string.Equals(ActiveSchemeName, name, StringComparison.OrdinalIgnoreCase))
                ActiveSchemeName = null;
            RefreshEdgeMetadata();
            RaiseSceneChanged();
            return true;
        }

        /// <summary>Ctrl+1..5: Toggle selected edges (and their endpoints) into/out of a Bookmark Scheme.</summary>
        public void ToggleSelectedEdgesInScheme(int oneBasedSlot)
        {
            var schemes = GetAllSchemes();
            if (oneBasedSlot < 1 || oneBasedSlot > schemes.Count) return;

            var scheme = schemes[oneBasedSlot - 1];
            var selEdges = GetSelectedEdges();
            if (selEdges.Count == 0)
            {
                // If nodes selected instead, toggle selected nodes
                var selNodes = GetSelectedNodes();
                foreach (var n in selNodes)
                {
                    if (scheme.NodeIds.Contains(n.SymbolId)) scheme.NodeIds.Remove(n.SymbolId);
                    else scheme.NodeIds.Add(n.SymbolId);
                }
            }
            else
            {
                foreach (var e in selEdges)
                {
                    if (scheme.EdgeKeys.Contains(e.Key))
                    {
                        scheme.EdgeKeys.Remove(e.Key);
                    }
                    else
                    {
                        scheme.EdgeKeys.Add(e.Key);
                        if (!scheme.NodeIds.Contains(e.SourceId)) scheme.NodeIds.Add(e.SourceId);
                        if (!scheme.NodeIds.Contains(e.TargetId)) scheme.NodeIds.Add(e.TargetId);
                    }
                }
            }

            RefreshEdgeMetadata();
            RaiseSceneChanged();
            RaiseStatus("Updated bookmark '" + scheme.Name + "'.");
        }

        public bool ShowSchemeBySlot(int oneBasedSlot)
        {
            var schemes = GetAllSchemes();
            if (oneBasedSlot < 1 || oneBasedSlot > schemes.Count) return false;
            return ShowScheme(schemes[oneBasedSlot - 1].Name);
        }

        // ─── Quick In-Graph Search & Recent File Dwell ────────────────────

        public AtlasGraphNode CycleInGraphSearch(string query)
        {
            query = (query ?? "").Trim();
            if (string.IsNullOrEmpty(query)) return null;

            var matches = _nodes.Values
                .Where(n =>
                    (!string.IsNullOrEmpty(n.Symbol.DisplayName) && n.Symbol.DisplayName.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0) ||
                    (!string.IsNullOrEmpty(n.Comment) && n.Comment.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0))
                .OrderBy(n => n.Symbol.DisplayName, StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (matches.Count == 0) return null;

            if (!string.Equals(_lastSearchText, query, StringComparison.OrdinalIgnoreCase))
            {
                _lastSearchText = query;
                _lastSearchCycleIdx = 0;
            }
            else
            {
                _lastSearchCycleIdx = (_lastSearchCycleIdx + 1) % matches.Count;
            }

            var hit = matches[_lastSearchCycleIdx];
            SelectSingleNode(hit.SymbolId, true);
            return hit;
        }

        public void RecordFileVisit(string filePath)
        {
            if (string.IsNullOrEmpty(filePath)) return;

            // Exponentially decay all existing dwell scores (0.95 factor, matching CodeAtlas FileList)
            foreach (var rf in _recentFiles.Values)
            {
                rf.DwellScore *= 0.95;
            }

            AtlasRecentFile entry;
            if (!_recentFiles.TryGetValue(filePath, out entry))
            {
                entry = new AtlasRecentFile { FilePath = filePath, DwellScore = 0.0 };
                _recentFiles[filePath] = entry;
            }
            entry.DwellScore += 1.0;
            entry.LastVisitedTicks = DateTime.UtcNow.Ticks;

            // Prune very old low-score entries
            if (_recentFiles.Count > 30)
            {
                var toDrop = _recentFiles.Values.OrderBy(r => r.DwellScore).Take(_recentFiles.Count - 20).Select(r => r.FilePath).ToList();
                foreach (var p in toDrop) _recentFiles.Remove(p);
            }
        }

        // ─── Layout & Highlighting ────────────────────────────────────────

        public void Relayout(string anchorNodeId)
        {
            var nodeList = _nodes.Values.ToList();
            var edgeList = _edges.Values.ToList();
            CodeAtlasLayoutEngine.ComputeLayout(nodeList, edgeList, LayoutMode, anchorNodeId);
        }

        public void RefreshEdgeMetadata()
        {
            var selEdge = GetPrimarySelectedEdge();
            var allSchemes = _schemes.Values.ToList();

            foreach (var e in _edges.Values)
            {
                e.IsCandidate = selEdge != null &&
                                e.Key != selEdge.Key &&
                                (e.SourceId == selEdge.SourceId || e.TargetId == selEdge.TargetId);

                e.SchemeColorArgbs.Clear();
                foreach (var sc in allSchemes)
                {
                    if (sc.EdgeKeys != null && sc.EdgeKeys.Contains(e.Key))
                        e.SchemeColorArgbs.Add(sc.ColorArgb);
                }
            }
        }

        public HashSet<string> GetHighlightedNodeIds()
        {
            if (HighlightMode == AtlasHighlightMode.All)
                return null; // null means all nodes full brightness

            if (HighlightMode == AtlasHighlightMode.Bookmark)
            {
                var set = new HashSet<string>(StringComparer.Ordinal);
                AtlasBookmarkScheme sc = null;
                if (!string.IsNullOrEmpty(ActiveSchemeName)) _schemes.TryGetValue(ActiveSchemeName, out sc);
                if (sc != null && sc.NodeIds != null)
                {
                    foreach (var id in sc.NodeIds) set.Add(id);
                }
                else
                {
                    foreach (var anySc in _schemes.Values)
                        if (anySc.NodeIds != null)
                            foreach (var id in anySc.NodeIds) set.Add(id);
                }
                return set;
            }

            int keep = HighlightMode == AtlasHighlightMode.Latest3 ? 3
                     : HighlightMode == AtlasHighlightMode.Latest6 ? 6 : 9;

            var recent = _nodes.Values
                .OrderByDescending(n => n.IsSelected ? long.MaxValue : n.LruTick)
                .Take(keep)
                .Select(n => n.SymbolId);

            return new HashSet<string>(recent, StringComparer.Ordinal);
        }

        // ─── Local Markdown Summary Export (100% Offline) ─────────────────

        public string BuildMarkdownSummary()
        {
            var sb = new StringBuilder();
            sb.AppendLine("# Code Atlas Graph Summary");
            sb.AppendLine();
            sb.AppendLine("- Nodes: " + _nodes.Count + ", Edges: " + _edges.Count);
            sb.AppendLine();
            sb.AppendLine("## Symbols");
            foreach (var n in _nodes.Values.OrderBy(x => x.X).ThenBy(x => x.Y))
            {
                sb.Append("- **").Append(n.Symbol.DisplayName).Append("** (`").Append(n.Symbol.Kind).Append("`)");
                if (!string.IsNullOrEmpty(n.Symbol.FilePath))
                    sb.Append(" — `").Append(Path.GetFileName(n.Symbol.FilePath)).Append(":").Append(n.Symbol.StartLine).Append("`");
                if (!string.IsNullOrEmpty(n.Comment))
                    sb.Append(" // ").Append(n.Comment);
                sb.AppendLine();
            }

            sb.AppendLine();
            sb.AppendLine("## Relations");
            foreach (var e in _edges.Values.OrderBy(x => x.SourceId).ThenBy(x => x.CallOrder))
            {
                var s = GetNode(e.SourceId);
                var t = GetNode(e.TargetId);
                if (s == null || t == null) continue;
                sb.Append("- ").Append(s.Symbol.DisplayName)
                  .Append(" --[").Append(e.Kind);
                if (e.CallOrder > 0) sb.Append(" #").Append(e.CallOrder);
                sb.Append("]--> ").Append(t.Symbol.DisplayName);
                if (!string.IsNullOrEmpty(e.Comment))
                    sb.Append(" // ").Append(e.Comment);
                sb.AppendLine();
            }
            return sb.ToString();
        }

        // ─── Local Workspace JSON Persistence (with Rolling Backups) ──────

        public string GetDefaultWorkspacePath(string rootDir)
        {
            if (string.IsNullOrEmpty(rootDir)) return null;
            return Path.Combine(Path.Combine(rootDir, ".codeatlas"), "workspace.json");
        }

        public string GetDefaultCachePath(string rootDir)
        {
            if (string.IsNullOrEmpty(rootDir)) return null;
            return Path.Combine(Path.Combine(rootDir, ".codeatlas"), "index.json");
        }

        public void SaveWorkspace(string filePath)
        {
            if (string.IsNullOrEmpty(filePath)) return;

            string dir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                Directory.CreateDirectory(dir);

            // Rotate up to 5 local rolling backups (workspace.json.backup0..4)
            RotateBackups(filePath, 5);

            var dto = new AtlasWorkspaceDto
            {
                Version = 1,
                SolutionRoot = Index.RootDirectory,
                LayoutMode = LayoutMode,
                SyncMode = SyncMode,
                HighlightMode = HighlightMode,
                MaxVisibleNodes = MaxVisibleNodes,
                CustomExtensions = new List<string>(CustomExtensions),
                IgnoredDirectories = new List<string>(IgnoredDirectories),
                IgnoredSymbolIds = _ignoredSymbolIds.ToList(),
                NodeComments = new Dictionary<string, string>(_nodeComments),
                EdgeComments = new Dictionary<string, string>(_edgeComments),
                Schemes = _schemes.Values.ToList(),
                RecentFiles = _recentFiles.Values.ToList()
            };

            foreach (var n in _nodes.Values)
            {
                dto.Nodes.Add(new AtlasSavedNodeDto
                {
                    SymbolId = n.SymbolId,
                    X = n.X,
                    Y = n.Y,
                    IsAnchored = n.IsAnchored,
                    Comment = n.Comment,
                    SyntheticSymbol = n.Symbol.Kind == AtlasSymbolKind.CodePosition ? n.Symbol : null
                });
            }

            foreach (var e in _edges.Values)
            {
                dto.Edges.Add(new AtlasSavedEdgeDto
                {
                    SourceId = e.SourceId,
                    TargetId = e.TargetId,
                    Kind = e.Kind,
                    IsCustom = e.IsCustom,
                    Comment = e.Comment,
                    CallOrder = e.CallOrder,
                    CallSiteLine = e.CallSiteLine
                });
            }

            var ser = new DataContractJsonSerializer(typeof(AtlasWorkspaceDto),
                new DataContractJsonSerializerSettings { UseSimpleDictionaryFormat = true });

            using (var fs = new FileStream(filePath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                ser.WriteObject(fs, dto);
            }

            CurrentWorkspacePath = filePath;
            RaiseStatus("Saved local workspace: " + Path.GetFileName(filePath));
        }

        public bool LoadWorkspace(string filePath)
        {
            if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath))
                return false;

            try
            {
                var ser = new DataContractJsonSerializer(typeof(AtlasWorkspaceDto),
                    new DataContractJsonSerializerSettings { UseSimpleDictionaryFormat = true });
                AtlasWorkspaceDto dto;
                using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    dto = ser.ReadObject(fs) as AtlasWorkspaceDto;
                }
                if (dto == null) return false;

                _nodes.Clear();
                _edges.Clear();
                _nodeComments.Clear();
                _edgeComments.Clear();
                _ignoredSymbolIds.Clear();
                _schemes.Clear();
                _recentFiles.Clear();

                LayoutMode = dto.LayoutMode;
                SyncMode = dto.SyncMode;
                HighlightMode = dto.HighlightMode;
                MaxVisibleNodes = dto.MaxVisibleNodes;

                if (dto.CustomExtensions != null && dto.CustomExtensions.Count > 0)
                    CustomExtensions = new List<string>(dto.CustomExtensions);
                if (dto.IgnoredDirectories != null && dto.IgnoredDirectories.Count > 0)
                    IgnoredDirectories = new List<string>(dto.IgnoredDirectories);

                if (dto.NodeComments != null)
                    foreach (var kv in dto.NodeComments) _nodeComments[kv.Key] = kv.Value;
                if (dto.EdgeComments != null)
                    foreach (var kv in dto.EdgeComments) _edgeComments[kv.Key] = kv.Value;
                if (dto.IgnoredSymbolIds != null)
                    foreach (var id in dto.IgnoredSymbolIds) _ignoredSymbolIds.Add(id);
                if (dto.Schemes != null)
                    foreach (var sc in dto.Schemes) if (!string.IsNullOrEmpty(sc.Name)) _schemes[sc.Name] = sc;
                if (dto.RecentFiles != null)
                    foreach (var rf in dto.RecentFiles) if (!string.IsNullOrEmpty(rf.FilePath)) _recentFiles[rf.FilePath] = rf;

                if (dto.Nodes != null)
                {
                    foreach (var sn in dto.Nodes)
                    {
                        var sym = Index.GetSymbol(sn.SymbolId) ?? sn.SyntheticSymbol;
                        if (sym == null) continue;
                        var node = CreateGraphNode(sym, new PointF(sn.X, sn.Y));
                        node.X = sn.X;
                        node.Y = sn.Y;
                        node.TargetX = sn.X;
                        node.TargetY = sn.Y;
                        node.IsAnchored = sn.IsAnchored;
                        if (!string.IsNullOrEmpty(sn.Comment))
                        {
                            node.Comment = sn.Comment;
                            _nodeComments[sn.SymbolId] = sn.Comment;
                            UpdateNodeMetrics(node);
                        }
                        _nodes[node.SymbolId] = node;
                    }
                }

                if (dto.Edges != null)
                {
                    foreach (var se in dto.Edges)
                    {
                        if (_nodes.ContainsKey(se.SourceId) && _nodes.ContainsKey(se.TargetId))
                        {
                            AddEdgeInternal(se.SourceId, se.TargetId, se.Kind, se.IsCustom, se.CallOrder, se.CallSiteLine, 0);
                            if (!string.IsNullOrEmpty(se.Comment))
                            {
                                string key = AtlasGraphEdge.BuildKey(se.SourceId, se.TargetId, se.Kind);
                                var edge = GetEdge(key);
                                if (edge != null) edge.Comment = se.Comment;
                            }
                        }
                    }
                }

                CurrentWorkspacePath = filePath;
                RefreshEdgeMetadata();
                RaiseSceneChanged();
                RaiseStatus("Loaded workspace (" + _nodes.Count + " nodes, " + _edges.Count + " edges).");
                return true;
            }
            catch (Exception ex)
            {
                RaiseStatus("Workspace load failed: " + ex.Message);
                return false;
            }
        }

        // ─── Internal Helpers ─────────────────────────────────────────────

        private AtlasGraphNode EnsureNodeInternal(AtlasSymbol sym, PointF? nearPos)
        {
            AtlasGraphNode node;
            if (_nodes.TryGetValue(sym.Id, out node))
            {
                node.Symbol = sym;
                node.LruTick = ++_lruCounter;
                return node;
            }
            node = CreateGraphNode(sym, nearPos);
            _nodes[sym.Id] = node;
            AutoLinkExistingNodes(node.SymbolId);
            return node;
        }

        private AtlasGraphNode CreateGraphNode(AtlasSymbol sym, PointF? nearPos)
        {
            string comment;
            _nodeComments.TryGetValue(sym.Id, out comment);

            float px = nearPos.HasValue ? nearPos.Value.X : 0f;
            float py = nearPos.HasValue ? nearPos.Value.Y : 0f;

            var node = new AtlasGraphNode
            {
                SymbolId = sym.Id,
                Symbol = sym,
                X = px,
                Y = py,
                TargetX = px,
                TargetY = py,
                Comment = comment ?? "",
                LruTick = ++_lruCounter,
                ColorArgb = AtlasColorHelper.GetSymbolColor(sym).ToArgb(),
                TotalCallerCount = Index.GetCallerCount(sym.Id),
                TotalCalleeCount = Index.GetCalleeCount(sym.Id)
            };

            UpdateNodeMetrics(node);
            return node;
        }

        private static void UpdateNodeMetrics(AtlasGraphNode node)
        {
            // Faithful to CodeAtlas: Function radius scales gently with LineCount^0.3
            if (node.Symbol.Kind == AtlasSymbolKind.Function)
            {
                float r = (float)(11.0 + Math.Pow(Math.Max(1, node.Symbol.LineCount), 0.30) * 3.0);
                node.Radius = Math.Max(13f, Math.Min(26f, r));
            }
            else if (node.Symbol.Kind == AtlasSymbolKind.Class ||
                     node.Symbol.Kind == AtlasSymbolKind.Struct ||
                     node.Symbol.Kind == AtlasSymbolKind.Interface)
            {
                node.Radius = 18f;
            }
            else
            {
                node.Radius = 14f;
            }

            string label = node.Symbol.ShortLabel ?? "";
            int labelLen = Math.Min(28, label.Length);
            node.Width = Math.Max(104f, Math.Min(210f, labelLen * 6.8f + 32f));
            float extraCommentH = string.IsNullOrEmpty(node.Comment) ? 0f : 18f;
            node.Height = node.Radius * 2f + 28f + extraCommentH;
        }

        private void AutoLinkExistingNodes(string newNodeId)
        {
            foreach (var rel in Index.GetOutgoing(newNodeId))
            {
                if (_nodes.ContainsKey(rel.TargetId) && rel.Kind != AtlasRelationKind.Member)
                {
                    AddEdgeInternal(rel.SourceId, rel.TargetId, rel.Kind, false, rel.CallOrder, rel.CallSiteLine, rel.CallSiteColumn);
                }
            }
            foreach (var rel in Index.GetIncoming(newNodeId))
            {
                if (_nodes.ContainsKey(rel.SourceId) && rel.Kind != AtlasRelationKind.Member)
                {
                    AddEdgeInternal(rel.SourceId, rel.TargetId, rel.Kind, false, rel.CallOrder, rel.CallSiteLine, rel.CallSiteColumn);
                }
            }
        }

        private bool AddEdgeInternal(
            string srcId,
            string dstId,
            AtlasRelationKind kind,
            bool isCustom,
            int callOrder,
            int callLine,
            int callCol)
        {
            if (string.IsNullOrEmpty(srcId) || string.IsNullOrEmpty(dstId) || srcId == dstId)
                return false;

            string key = AtlasGraphEdge.BuildKey(srcId, dstId, kind);
            AtlasGraphEdge existing;
            if (_edges.TryGetValue(key, out existing))
            {
                if (callOrder > 0 && existing.CallOrder == 0) existing.CallOrder = callOrder;
                if (callLine > 0 && existing.CallSiteLine == 0) existing.CallSiteLine = callLine;
                return false;
            }

            string comment;
            _edgeComments.TryGetValue(key, out comment);

            _edges[key] = new AtlasGraphEdge
            {
                Key = key,
                SourceId = srcId,
                TargetId = dstId,
                Kind = kind,
                IsCustom = isCustom,
                CallOrder = callOrder,
                CallSiteLine = callLine,
                CallSiteColumn = callCol,
                Comment = comment ?? "",
                LruTick = ++_lruCounter
            };
            return true;
        }

        private void RemoveNodeInternal(string symbolId)
        {
            _nodes.Remove(symbolId);
            var deadEdges = _edges.Values
                .Where(e => e.SourceId == symbolId || e.TargetId == symbolId)
                .Select(e => e.Key)
                .ToList();
            foreach (var k in deadEdges) _edges.Remove(k);
        }

        private void EnforceMaxNodes()
        {
            if (MaxVisibleNodes <= 0 || _nodes.Count <= MaxVisibleNodes)
                return;

            int excess = _nodes.Count - MaxVisibleNodes;
            var candidates = _nodes.Values
                .Where(n => !n.IsAnchored && !n.IsSelected)
                .OrderBy(n => n.LruTick)
                .Take(excess)
                .Select(n => n.SymbolId)
                .ToList();

            foreach (var id in candidates)
                RemoveNodeInternal(id);
        }

        private List<string> ResolveTargetNodeIds(IEnumerable<string> nodeIds)
        {
            if (nodeIds != null)
            {
                var explicitList = nodeIds.Where(id => !string.IsNullOrEmpty(id) && _nodes.ContainsKey(id)).ToList();
                if (explicitList.Count > 0) return explicitList;
            }
            return GetSelectedNodes().Select(n => n.SymbolId).ToList();
        }

        private void FinalizeExpansion(string anchorNodeId, int addedCount, string label)
        {
            EnforceMaxNodes();
            RefreshEdgeMetadata();
            if (addedCount > 0)
            {
                Relayout(anchorNodeId);
            }
            RaiseSceneChanged();
            RaiseStatus(addedCount > 0
                ? ("Added " + addedCount + " " + label + ".")
                : ("No additional " + label + " found."));
        }

        private static bool TryParseEdgeKey(string key, out string src, out string dst, out AtlasRelationKind kind)
        {
            src = null; dst = null; kind = AtlasRelationKind.Call;
            if (string.IsNullOrEmpty(key)) return false;
            int arrow = key.IndexOf("->", StringComparison.Ordinal);
            int hash = key.LastIndexOf('#');
            if (arrow <= 0 || hash <= arrow + 2) return false;

            src = key.Substring(0, arrow);
            dst = key.Substring(arrow + 2, hash - arrow - 2);
            int kindInt;
            if (int.TryParse(key.Substring(hash + 1), out kindInt))
                kind = (AtlasRelationKind)kindInt;
            return true;
        }

        private static void RotateBackups(string filePath, int maxBackups)
        {
            try
            {
                if (!File.Exists(filePath)) return;
                for (int i = maxBackups - 1; i >= 1; i--)
                {
                    string prev = filePath + ".backup" + (i - 1);
                    string next = filePath + ".backup" + i;
                    if (File.Exists(prev))
                    {
                        if (File.Exists(next)) File.Delete(next);
                        File.Move(prev, next);
                    }
                }
                string firstBackup = filePath + ".backup0";
                if (File.Exists(firstBackup)) File.Delete(firstBackup);
                File.Copy(filePath, firstBackup, true);
            }
            catch
            {
                // Backup rotation is best-effort
            }
        }

        private static string TrimPreview(string text, int maxLen)
        {
            if (string.IsNullOrEmpty(text)) return "";
            text = text.Trim();
            return text.Length <= maxLen ? text : text.Substring(0, maxLen) + "...";
        }

        private void RaiseSceneChanged()
        {
            var handler = SceneChanged;
            if (handler != null) handler();
        }

        private void RaiseStatus(string msg)
        {
            var handler = StatusMessage;
            if (handler != null) handler(msg);
        }
    }
}
