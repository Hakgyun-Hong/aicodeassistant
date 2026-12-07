using System;
using System.Collections.Generic;
using System.Linq;

namespace AIAssistant.CodeAtlas
{
    /// <summary>
    /// Pure C# graph layout engine replacing MSAGL with zero external dependencies.
    /// Supports:
    ///   - Layered (Sugiyama Left-to-Right) with cycle breaking, crossing minimization,
    ///     and strict Call-Order (1, 2, 3...) top-to-bottom ordering.
    ///   - Force (overlap-repulsion layout preserving manual arrangement).
    ///   - Manual (no automatic movement).
    /// </summary>
    public static class CodeAtlasLayoutEngine
    {
        private const float LayerGapX = 110f;
        private const float NodeGapY = 24f;
        private const float ComponentGapY = 72f;

        public static void ComputeLayout(
            IList<AtlasGraphNode> nodes,
            IList<AtlasGraphEdge> edges,
            AtlasLayoutMode mode,
            string anchorNodeId = null)
        {
            if (nodes == null || nodes.Count == 0)
                return;

            if (mode == AtlasLayoutMode.Manual)
            {
                for (int i = 0; i < nodes.Count; i++)
                {
                    nodes[i].TargetX = nodes[i].X;
                    nodes[i].TargetY = nodes[i].Y;
                }
                return;
            }

            if (mode == AtlasLayoutMode.Force)
            {
                ComputeForceOverlapLayout(nodes);
                return;
            }

            ComputeSugiyamaLayeredLayout(nodes, edges, anchorNodeId);
        }

        // ═══════════════════════════════════════════════════════════════════
        // 1. Sugiyama Left-to-Right Layered Layout
        // ═══════════════════════════════════════════════════════════════════

        private static void ComputeSugiyamaLayeredLayout(
            IList<AtlasGraphNode> nodes,
            IList<AtlasGraphEdge> edges,
            string anchorNodeId)
        {
            var nodeById = new Dictionary<string, AtlasGraphNode>(StringComparer.Ordinal);
            foreach (var n in nodes) nodeById[n.SymbolId] = n;

            // Remember anchor node's pre-layout position to avoid jarring camera jumps
            float oldAnchorX = 0f, oldAnchorY = 0f;
            bool hasAnchor = !string.IsNullOrEmpty(anchorNodeId) && nodeById.ContainsKey(anchorNodeId);
            if (hasAnchor)
            {
                oldAnchorX = nodeById[anchorNodeId].X;
                oldAnchorY = nodeById[anchorNodeId].Y;
            }

            // Build undirected adjacency to split connected components
            var undirected = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (var n in nodes) undirected[n.SymbolId] = new List<string>();

            var validEdges = new List<AtlasGraphEdge>();
            if (edges != null)
            {
                foreach (var e in edges)
                {
                    if (e.SourceId == e.TargetId) continue;
                    if (!nodeById.ContainsKey(e.SourceId) || !nodeById.ContainsKey(e.TargetId)) continue;
                    validEdges.Add(e);
                    undirected[e.SourceId].Add(e.TargetId);
                    undirected[e.TargetId].Add(e.SourceId);
                }
            }

            var components = FindConnectedComponents(nodes, undirected);

            // Order components: focused component first, then largest first
            components.Sort((a, b) =>
            {
                bool aHas = hasAnchor && a.Any(n => n.SymbolId == anchorNodeId);
                bool bHas = hasAnchor && b.Any(n => n.SymbolId == anchorNodeId);
                if (aHas != bHas) return aHas ? -1 : 1;
                return b.Count.CompareTo(a.Count);
            });

            float cursorY = 0f;
            foreach (var comp in components)
            {
                var compIds = new HashSet<string>(comp.Select(n => n.SymbolId), StringComparer.Ordinal);
                var compEdges = validEdges.Where(e => compIds.Contains(e.SourceId) && compIds.Contains(e.TargetId)).ToList();

                float compHeight = LayoutComponent(comp, compEdges, cursorY);
                cursorY += compHeight + ComponentGapY;
            }

            // Re-anchor smoothly around the selected node if one was active
            if (hasAnchor)
            {
                var anchor = nodeById[anchorNodeId];
                float dx = oldAnchorX - anchor.TargetX;
                float dy = oldAnchorY - anchor.TargetY;
                foreach (var n in nodes)
                {
                    n.TargetX += dx;
                    n.TargetY += dy;
                }
            }
        }

        private static List<List<AtlasGraphNode>> FindConnectedComponents(
            IList<AtlasGraphNode> nodes,
            Dictionary<string, List<string>> undirected)
        {
            var visited = new HashSet<string>(StringComparer.Ordinal);
            var nodeMap = nodes.ToDictionary(n => n.SymbolId, StringComparer.Ordinal);
            var comps = new List<List<AtlasGraphNode>>();

            foreach (var n in nodes)
            {
                if (!visited.Add(n.SymbolId)) continue;
                var comp = new List<AtlasGraphNode>();
                var queue = new Queue<string>();
                queue.Enqueue(n.SymbolId);

                while (queue.Count > 0)
                {
                    string cur = queue.Dequeue();
                    comp.Add(nodeMap[cur]);
                    foreach (var nb in undirected[cur])
                    {
                        if (visited.Add(nb))
                            queue.Enqueue(nb);
                    }
                }
                comps.Add(comp);
            }
            return comps;
        }

        private static float LayoutComponent(
            List<AtlasGraphNode> compNodes,
            List<AtlasGraphEdge> compEdges,
            float startY)
        {
            if (compNodes.Count == 1)
            {
                compNodes[0].TargetX = 0f;
                compNodes[0].TargetY = startY + compNodes[0].Height * 0.5f;
                return compNodes[0].Height;
            }

            // Build directed adjacency for this component
            var outEdges = new Dictionary<string, List<AtlasGraphEdge>>(StringComparer.Ordinal);
            var inDegree = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var n in compNodes)
            {
                outEdges[n.SymbolId] = new List<AtlasGraphEdge>();
                inDegree[n.SymbolId] = 0;
            }
            foreach (var e in compEdges)
            {
                outEdges[e.SourceId].Add(e);
                inDegree[e.TargetId]++;
            }

            // Step 1: Break cycles via DFS (collect acyclic DAG edges)
            var dagOut = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            var dagIn = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (var n in compNodes)
            {
                dagOut[n.SymbolId] = new List<string>();
                dagIn[n.SymbolId] = new List<string>();
            }

            var state = new Dictionary<string, int>(StringComparer.Ordinal); // 0=unvisited, 1=inStack, 2=done
            var dfsOrder = compNodes
                .OrderBy(n => inDegree[n.SymbolId])
                .ThenBy(n => n.LruTick)
                .ToList();

            foreach (var n in dfsOrder)
            {
                if (!state.ContainsKey(n.SymbolId))
                    DfsBreakCycles(n.SymbolId, outEdges, state, dagOut, dagIn);
            }

            // Step 2: Assign Layers via longest-path topological rank
            var layerOf = new Dictionary<string, int>(StringComparer.Ordinal);
            var remIn = new Dictionary<string, int>(StringComparer.Ordinal);
            var ready = new Queue<string>();

            foreach (var n in compNodes)
            {
                int deg = dagIn[n.SymbolId].Count;
                remIn[n.SymbolId] = deg;
                layerOf[n.SymbolId] = 0;
                if (deg == 0) ready.Enqueue(n.SymbolId);
            }

            while (ready.Count > 0)
            {
                string u = ready.Dequeue();
                int nextLayer = layerOf[u] + 1;
                foreach (var v in dagOut[u])
                {
                    if (nextLayer > layerOf[v])
                        layerOf[v] = nextLayer;
                    remIn[v]--;
                    if (remIn[v] == 0)
                        ready.Enqueue(v);
                }
            }

            // Pull pure-source nodes (inDegree == 0) right up to (minChildLayer - 1) for compact call graphs
            foreach (var n in compNodes)
            {
                string id = n.SymbolId;
                if (dagIn[id].Count == 0 && dagOut[id].Count > 0)
                {
                    int minChild = dagOut[id].Min(v => layerOf[v]);
                    if (minChild - 1 > layerOf[id])
                        layerOf[id] = minChild - 1;
                }
            }

            // Group nodes by layer
            int maxLayer = layerOf.Values.Max();
            var layers = new List<List<AtlasGraphNode>>(maxLayer + 1);
            for (int l = 0; l <= maxLayer; l++) layers.Add(new List<AtlasGraphNode>());
            foreach (var n in compNodes) layers[layerOf[n.SymbolId]].Add(n);

            // Initial deterministic sort inside each layer
            for (int l = 0; l <= maxLayer; l++)
            {
                layers[l].Sort((a, b) =>
                {
                    int cmp = a.Y.CompareTo(b.Y);
                    if (Math.Abs(a.Y - b.Y) < 0.01f)
                        cmp = string.Compare(a.Symbol.DisplayName, b.Symbol.DisplayName, StringComparison.OrdinalIgnoreCase);
                    return cmp;
                });
            }

            // Step 3: Crossing Minimization (barycenter sweeps + CallOrder constraints)
            var posInLayer = new Dictionary<string, int>(StringComparer.Ordinal);
            UpdatePositions(layers, posInLayer);

            for (int sweep = 0; sweep < 4; sweep++)
            {
                // Left-to-right sweep
                for (int l = 1; l <= maxLayer; l++)
                {
                    SortLayerByBarycenter(layers[l], dagIn, posInLayer);
                    EnforceCallOrderInLayer(layers[l], compEdges);
                    UpdateSingleLayerPositions(layers[l], posInLayer);
                }

                // Right-to-left sweep
                for (int l = maxLayer - 1; l >= 0; l--)
                {
                    SortLayerByBarycenter(layers[l], dagOut, posInLayer);
                    EnforceCallOrderInLayer(layers[l], compEdges);
                    UpdateSingleLayerPositions(layers[l], posInLayer);
                }
            }

            // Step 4: X Coordinate Assignment (left to right)
            var layerWidth = new float[maxLayer + 1];
            var layerX = new float[maxLayer + 1];
            float curX = 0f;
            for (int l = 0; l <= maxLayer; l++)
            {
                float maxW = layers[l].Count > 0 ? layers[l].Max(n => n.Width) : 120f;
                layerWidth[l] = maxW;
                layerX[l] = curX + maxW * 0.5f;
                curX += maxW + LayerGapX;
            }

            // Step 5: Y Coordinate Assignment (initial stack + neighbor centering + non-overlap clamp)
            var tempY = new Dictionary<string, float>(StringComparer.Ordinal);
            float maxLayerHeight = 0f;
            var layerHeights = new float[maxLayer + 1];

            for (int l = 0; l <= maxLayer; l++)
            {
                float y = 0f;
                foreach (var n in layers[l])
                {
                    tempY[n.SymbolId] = y + n.Height * 0.5f;
                    y += n.Height + NodeGapY;
                }
                layerHeights[l] = Math.Max(0f, y - NodeGapY);
                if (layerHeights[l] > maxLayerHeight) maxLayerHeight = layerHeights[l];
            }

            // Vertically center shorter layers against the tallest layer
            for (int l = 0; l <= maxLayer; l++)
            {
                float offset = (maxLayerHeight - layerHeights[l]) * 0.5f;
                foreach (var n in layers[l])
                {
                    tempY[n.SymbolId] += offset;
                }
            }

            // Gentle barycenter Y-pull (2 passes) followed by strict non-overlap pass
            for (int pass = 0; pass < 2; pass++)
            {
                for (int l = 0; l <= maxLayer; l++)
                {
                    var layer = layers[l];
                    foreach (var n in layer)
                    {
                        var neighbors = new List<string>();
                        neighbors.AddRange(dagIn[n.SymbolId]);
                        neighbors.AddRange(dagOut[n.SymbolId]);
                        if (neighbors.Count > 0)
                        {
                            float avg = 0f;
                            foreach (var nb in neighbors) avg += tempY[nb];
                            avg /= neighbors.Count;
                            tempY[n.SymbolId] = tempY[n.SymbolId] * 0.35f + avg * 0.65f;
                        }
                    }

                    // Enforce non-overlap top-to-bottom within layer
                    for (int idx = 1; idx < layer.Count; idx++)
                    {
                        var prev = layer[idx - 1];
                        var curr = layer[idx];
                        float minY = tempY[prev.SymbolId] + prev.Height * 0.5f + NodeGapY + curr.Height * 0.5f;
                        if (tempY[curr.SymbolId] < minY)
                            tempY[curr.SymbolId] = minY;
                    }
                }
            }

            // Normalize component vertical top to startY
            float minTop = float.MaxValue;
            float maxBottom = float.MinValue;
            foreach (var n in compNodes)
            {
                float top = tempY[n.SymbolId] - n.Height * 0.5f;
                float bot = tempY[n.SymbolId] + n.Height * 0.5f;
                if (top < minTop) minTop = top;
                if (bot > maxBottom) maxBottom = bot;
            }

            float shiftY = startY - minTop;
            for (int l = 0; l <= maxLayer; l++)
            {
                foreach (var n in layers[l])
                {
                    n.TargetX = layerX[l];
                    n.TargetY = tempY[n.SymbolId] + shiftY;
                }
            }

            return Math.Max(40f, maxBottom - minTop);
        }

        private static void DfsBreakCycles(
            string u,
            Dictionary<string, List<AtlasGraphEdge>> outEdges,
            Dictionary<string, int> state,
            Dictionary<string, List<string>> dagOut,
            Dictionary<string, List<string>> dagIn)
        {
            state[u] = 1; // visiting
            foreach (var e in outEdges[u])
            {
                string v = e.TargetId;
                int vState;
                state.TryGetValue(v, out vState);
                if (vState == 1)
                {
                    // Back-edge (cycle): omit from DAG direction so layout stays acyclic
                    continue;
                }
                dagOut[u].Add(v);
                dagIn[v].Add(u);
                if (vState == 0)
                {
                    DfsBreakCycles(v, outEdges, state, dagOut, dagIn);
                }
            }
            state[u] = 2; // done
        }

        private static void UpdatePositions(List<List<AtlasGraphNode>> layers, Dictionary<string, int> posMap)
        {
            for (int l = 0; l < layers.Count; l++)
                UpdateSingleLayerPositions(layers[l], posMap);
        }

        private static void UpdateSingleLayerPositions(List<AtlasGraphNode> layer, Dictionary<string, int> posMap)
        {
            for (int i = 0; i < layer.Count; i++)
                posMap[layer[i].SymbolId] = i;
        }

        private static void SortLayerByBarycenter(
            List<AtlasGraphNode> layer,
            Dictionary<string, List<string>> adj,
            Dictionary<string, int> posMap)
        {
            if (layer.Count <= 1) return;

            var scores = new Dictionary<string, float>(StringComparer.Ordinal);
            for (int i = 0; i < layer.Count; i++)
            {
                var n = layer[i];
                var neighbors = adj[n.SymbolId];
                if (neighbors.Count == 0)
                {
                    scores[n.SymbolId] = i;
                }
                else
                {
                    float sum = 0f;
                    foreach (var nb in neighbors)
                    {
                        int p;
                        posMap.TryGetValue(nb, out p);
                        sum += p;
                    }
                    scores[n.SymbolId] = sum / neighbors.Count;
                }
            }

            layer.Sort((a, b) => scores[a.SymbolId].CompareTo(scores[b.SymbolId]));
        }

        /// <summary>
        /// Signature CodeAtlas feature: ensures callees of a function appear top-to-bottom
        /// in exact source call execution order (1, 2, 3...).
        /// </summary>
        private static void EnforceCallOrderInLayer(List<AtlasGraphNode> layer, List<AtlasGraphEdge> edges)
        {
            if (layer.Count <= 1) return;

            var layerSet = new HashSet<string>(layer.Select(n => n.SymbolId), StringComparer.Ordinal);

            // Group outgoing ordered call edges targeting nodes in this layer by caller
            var byCaller = new Dictionary<string, List<AtlasGraphEdge>>(StringComparer.Ordinal);
            foreach (var e in edges)
            {
                if (e.CallOrder > 0 && layerSet.Contains(e.TargetId))
                {
                    List<AtlasGraphEdge> list;
                    if (!byCaller.TryGetValue(e.SourceId, out list))
                    {
                        list = new List<AtlasGraphEdge>();
                        byCaller[e.SourceId] = list;
                    }
                    list.Add(e);
                }
            }

            // Pick the caller with the most ordered callees in this layer (or prioritize selected caller)
            foreach (var kv in byCaller.OrderByDescending(p => p.Value.Count))
            {
                if (kv.Value.Count < 2) continue;

                var orderMap = new Dictionary<string, int>(StringComparer.Ordinal);
                foreach (var e in kv.Value)
                {
                    int existing;
                    if (!orderMap.TryGetValue(e.TargetId, out existing) || e.CallOrder < existing)
                        orderMap[e.TargetId] = e.CallOrder;
                }

                // Collect indices occupied by these ordered callees and reassign them in CallOrder sequence
                var slots = new List<int>();
                var subset = new List<AtlasGraphNode>();
                for (int i = 0; i < layer.Count; i++)
                {
                    if (orderMap.ContainsKey(layer[i].SymbolId))
                    {
                        slots.Add(i);
                        subset.Add(layer[i]);
                    }
                }

                subset.Sort((a, b) => orderMap[a.SymbolId].CompareTo(orderMap[b.SymbolId]));
                for (int i = 0; i < slots.Count; i++)
                {
                    layer[slots[i]] = subset[i];
                }
            }
        }

        // ═══════════════════════════════════════════════════════════════════
        // 2. Force / Overlap-Repulsion Layout
        // ═══════════════════════════════════════════════════════════════════

        private static void ComputeForceOverlapLayout(IList<AtlasGraphNode> nodes)
        {
            int n = nodes.Count;
            var tx = new float[n];
            var ty = new float[n];
            for (int i = 0; i < n; i++)
            {
                tx[i] = nodes[i].X;
                ty[i] = nodes[i].Y;
            }

            const float padX = 36f;
            const float padY = 18f;

            for (int iter = 0; iter < 40; iter++)
            {
                float maxMove = 0f;
                for (int i = 0; i < n; i++)
                {
                    for (int j = i + 1; j < n; j++)
                    {
                        float minDistX = (nodes[i].Width + nodes[j].Width) * 0.5f + padX;
                        float minDistY = (nodes[i].Height + nodes[j].Height) * 0.5f + padY;

                        float dx = tx[j] - tx[i];
                        float dy = ty[j] - ty[i];
                        float overlapX = minDistX - Math.Abs(dx);
                        float overlapY = minDistY - Math.Abs(dy);

                        if (overlapX > 0f && overlapY > 0f)
                        {
                            // Primarily push along Y (like CodeAtlas Force Layout)
                            float pushY = overlapY * 0.55f;
                            float dirY = (dy >= 0f) ? 1f : -1f;
                            if (Math.Abs(dy) < 0.01f) dirY = (i % 2 == 0) ? 1f : -1f;

                            ty[i] -= dirY * pushY;
                            ty[j] += dirY * pushY;

                            if (pushY > maxMove) maxMove = pushY;
                        }
                    }
                }
                if (maxMove < 0.5f) break;
            }

            for (int i = 0; i < n; i++)
            {
                nodes[i].TargetX = tx[i];
                nodes[i].TargetY = ty[i];
            }
        }
    }
}
