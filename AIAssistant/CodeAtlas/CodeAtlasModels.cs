using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.Serialization;

namespace AIAssistant.CodeAtlas
{
    // ═══════════════════════════════════════════════════════════════════════
    // Enums
    // ═══════════════════════════════════════════════════════════════════════

    public enum AtlasSymbolKind
    {
        Unknown = 0,
        Project = 1,
        Directory = 2,
        File = 3,
        Namespace = 4,
        Class = 5,
        Struct = 6,
        Interface = 7,
        Enum = 8,
        Function = 9,
        Variable = 10,
        Typedef = 11,
        CodePosition = 12
    }

    public enum AtlasRelationKind
    {
        Call = 0,
        Use = 1,
        Inherit = 2,
        Override = 3,
        Member = 4,
        Include = 5,
        ProjectDep = 6,
        Reference = 7,
        Custom = 8
    }

    public enum AtlasLayoutMode
    {
        Layered = 0,   // Sugiyama Left-to-Right
        Force = 1,     // Overlap repulsion preserving rough layout
        Manual = 2     // User-controlled positions
    }

    public enum AtlasSyncMode
    {
        Off = 0,
        SyncCursor = 1,
        SyncCursorWithCalls = 2
    }

    public enum AtlasHighlightMode
    {
        All = 0,
        Latest3 = 1,
        Latest6 = 2,
        Latest9 = 3,
        Bookmark = 4
    }

    public enum AtlasDirection
    {
        Up = 0,
        Down = 1,
        Left = 2,
        Right = 3
    }

    // ═══════════════════════════════════════════════════════════════════════
    // Static Index Entities & Relations
    // ═══════════════════════════════════════════════════════════════════════

    [DataContract]
    public sealed class AtlasSymbol
    {
        [DataMember(Name = "id")]
        public string Id { get; set; }

        [DataMember(Name = "uniqueName")]
        public string UniqueName { get; set; }

        [DataMember(Name = "name")]
        public string Name { get; set; }

        [DataMember(Name = "kind")]
        public AtlasSymbolKind Kind { get; set; }

        [DataMember(Name = "filePath")]
        public string FilePath { get; set; }

        [DataMember(Name = "startLine")]
        public int StartLine { get; set; }

        [DataMember(Name = "endLine")]
        public int EndLine { get; set; }

        [DataMember(Name = "column")]
        public int Column { get; set; }

        [DataMember(Name = "enclosingClass")]
        public string EnclosingClass { get; set; }

        [DataMember(Name = "namespaceName")]
        public string Namespace { get; set; }

        [DataMember(Name = "signature")]
        public string Signature { get; set; }

        [DataMember(Name = "returnType")]
        public string ReturnType { get; set; }

        [DataMember(Name = "paramCount")]
        public int ParamCount { get; set; }

        [DataMember(Name = "isDeclarationOnly")]
        public bool IsDeclarationOnly { get; set; }

        [DataMember(Name = "isVirtual")]
        public bool IsVirtual { get; set; }

        [DataMember(Name = "isOverride")]
        public bool IsOverride { get; set; }

        [DataMember(Name = "isStatic")]
        public bool IsStatic { get; set; }

        [DataMember(Name = "language")]
        public string Language { get; set; }

        public int LineCount
        {
            get
            {
                if (EndLine >= StartLine && StartLine > 0)
                    return EndLine - StartLine + 1;
                return 1;
            }
        }

        public string DisplayName
        {
            get
            {
                if (Kind == AtlasSymbolKind.CodePosition)
                    return string.IsNullOrEmpty(Name) ? UniqueName : Name;
                if (!string.IsNullOrEmpty(EnclosingClass) &&
                    (Kind == AtlasSymbolKind.Function || Kind == AtlasSymbolKind.Variable))
                    return EnclosingClass + "." + Name;
                return string.IsNullOrEmpty(Name) ? UniqueName : Name;
            }
        }

        public string ShortLabel
        {
            get
            {
                return string.IsNullOrEmpty(Name) ? (UniqueName ?? Id) : Name;
            }
        }

        public string ColorGroupKey
        {
            get
            {
                switch (Kind)
                {
                    case AtlasSymbolKind.Class:
                    case AtlasSymbolKind.Struct:
                    case AtlasSymbolKind.Interface:
                    case AtlasSymbolKind.Enum:
                        return string.IsNullOrEmpty(Namespace) ? Name : (Namespace + "." + Name);
                    case AtlasSymbolKind.Function:
                    case AtlasSymbolKind.Variable:
                    case AtlasSymbolKind.Typedef:
                        if (!string.IsNullOrEmpty(EnclosingClass))
                            return string.IsNullOrEmpty(Namespace) ? EnclosingClass : (Namespace + "." + EnclosingClass);
                        if (!string.IsNullOrEmpty(Namespace))
                            return Namespace;
                        return System.IO.Path.GetFileName(FilePath ?? "Global");
                    default:
                        return Kind.ToString();
                }
            }
        }
    }

    [DataContract]
    public sealed class AtlasRelation
    {
        [DataMember(Name = "sourceId")]
        public string SourceId { get; set; }

        [DataMember(Name = "targetId")]
        public string TargetId { get; set; }

        [DataMember(Name = "kind")]
        public AtlasRelationKind Kind { get; set; }

        [DataMember(Name = "callOrder")]
        public int CallOrder { get; set; }

        [DataMember(Name = "callSiteLine")]
        public int CallSiteLine { get; set; }

        [DataMember(Name = "callSiteColumn")]
        public int CallSiteColumn { get; set; }

        [DataMember(Name = "label")]
        public string Label { get; set; }
    }

    public sealed class AtlasReferenceHit
    {
        public string FilePath { get; set; }
        public int Line { get; set; }
        public int Column { get; set; }
        public string Preview { get; set; }
    }

    public sealed class AtlasSearchQuery
    {
        public string NameFilter { get; set; }
        public AtlasSymbolKind? KindFilter { get; set; }
        public string FileFilter { get; set; }
        public int? LineFilter { get; set; }
        public int MaxResults { get; set; } = 300;
    }

    public sealed class AtlasIndexStats
    {
        public int ProjectCount { get; set; }
        public int FileCount { get; set; }
        public int TypeCount { get; set; }
        public int FunctionCount { get; set; }
        public int VariableCount { get; set; }
        public int RelationCount { get; set; }
        public long ElapsedMs { get; set; }
        public DateTime IndexedAtLocal { get; set; }
    }

    // ═══════════════════════════════════════════════════════════════════════
    // Runtime Graph Scene Objects
    // ═══════════════════════════════════════════════════════════════════════

    public sealed class AtlasGraphNode
    {
        public string SymbolId { get; set; }
        public AtlasSymbol Symbol { get; set; }

        // Current rendered center coordinates (world space)
        public float X { get; set; }
        public float Y { get; set; }

        // Target coordinates for smooth easing animation
        public float TargetX { get; set; }
        public float TargetY { get; set; }

        // Geometry dimensions (computed from kind, line count & label)
        public float Radius { get; set; } = 16f;
        public float Width { get; set; } = 120f;
        public float Height { get; set; } = 44f;

        // Cached degree metrics from full index (for caller/callee fan wedges)
        public int TotalCallerCount { get; set; }
        public int TotalCalleeCount { get; set; }

        // Visual & state flags
        public bool IsSelected { get; set; }
        public bool IsHovered { get; set; }
        public bool IsAnchored { get; set; }
        public string Comment { get; set; }
        public long LruTick { get; set; }
        public int ColorArgb { get; set; }

        public PointF LeftSlotPos
        {
            get { return new PointF(X - Radius - 4f, Y); }
        }

        public PointF RightSlotPos
        {
            get { return new PointF(X + Radius + 4f, Y); }
        }

        public RectangleF Bounds
        {
            get { return new RectangleF(X - Width * 0.5f, Y - Radius - 4f, Width, Height); }
        }
    }

    public sealed class AtlasGraphEdge
    {
        public string Key { get; set; }
        public string SourceId { get; set; }
        public string TargetId { get; set; }
        public AtlasRelationKind Kind { get; set; }
        public bool IsCustom { get; set; }
        public bool IsSelected { get; set; }
        public bool IsHovered { get; set; }
        public bool IsCandidate { get; set; }
        public string Comment { get; set; }
        public int CallOrder { get; set; }
        public int CallSiteLine { get; set; }
        public int CallSiteColumn { get; set; }
        public long LruTick { get; set; }

        // Runtime cached Bezier geometry for fast hit-testing & HUD drawing
        public PointF P0 { get; set; }
        public PointF P1 { get; set; }
        public PointF P2 { get; set; }
        public PointF P3 { get; set; }
        public PointF MidPoint { get; set; }
        public PointF BadgePoint { get; set; }

        // Colors of Bookmark Schemes that include this edge
        public List<int> SchemeColorArgbs { get; set; } = new List<int>();

        public static string BuildKey(string sourceId, string targetId, AtlasRelationKind kind)
        {
            return (sourceId ?? "") + "->" + (targetId ?? "") + "#" + ((int)kind);
        }
    }

    [DataContract]
    public sealed class AtlasBookmarkScheme
    {
        [DataMember(Name = "name")]
        public string Name { get; set; }

        [DataMember(Name = "colorArgb")]
        public int ColorArgb { get; set; }

        [DataMember(Name = "nodeIds")]
        public List<string> NodeIds { get; set; } = new List<string>();

        [DataMember(Name = "edgeKeys")]
        public List<string> EdgeKeys { get; set; } = new List<string>();
    }

    [DataContract]
    public sealed class AtlasRecentFile
    {
        [DataMember(Name = "filePath")]
        public string FilePath { get; set; }

        [DataMember(Name = "dwellScore")]
        public double DwellScore { get; set; }

        [DataMember(Name = "lastVisitedTicks")]
        public long LastVisitedTicks { get; set; }
    }

    // ═══════════════════════════════════════════════════════════════════════
    // Local JSON Persistence DTOs (100% Local File Storage, Zero Network)
    // ═══════════════════════════════════════════════════════════════════════

    [DataContract]
    public sealed class AtlasSavedNodeDto
    {
        [DataMember(Name = "symbolId")]
        public string SymbolId { get; set; }

        [DataMember(Name = "x")]
        public float X { get; set; }

        [DataMember(Name = "y")]
        public float Y { get; set; }

        [DataMember(Name = "anchored")]
        public bool IsAnchored { get; set; }

        [DataMember(Name = "comment")]
        public string Comment { get; set; }

        // Present when symbol is a CodePosition or custom synthetic node not in static index
        [DataMember(Name = "syntheticSymbol")]
        public AtlasSymbol SyntheticSymbol { get; set; }
    }

    [DataContract]
    public sealed class AtlasSavedEdgeDto
    {
        [DataMember(Name = "sourceId")]
        public string SourceId { get; set; }

        [DataMember(Name = "targetId")]
        public string TargetId { get; set; }

        [DataMember(Name = "kind")]
        public AtlasRelationKind Kind { get; set; }

        [DataMember(Name = "isCustom")]
        public bool IsCustom { get; set; }

        [DataMember(Name = "comment")]
        public string Comment { get; set; }

        [DataMember(Name = "callOrder")]
        public int CallOrder { get; set; }

        [DataMember(Name = "callSiteLine")]
        public int CallSiteLine { get; set; }
    }

    [DataContract]
    public sealed class AtlasWorkspaceDto
    {
        [DataMember(Name = "version")]
        public int Version { get; set; } = 1;

        [DataMember(Name = "solutionRoot")]
        public string SolutionRoot { get; set; }

        [DataMember(Name = "layoutMode")]
        public AtlasLayoutMode LayoutMode { get; set; } = AtlasLayoutMode.Layered;

        [DataMember(Name = "syncMode")]
        public AtlasSyncMode SyncMode { get; set; } = AtlasSyncMode.Off;

        [DataMember(Name = "highlightMode")]
        public AtlasHighlightMode HighlightMode { get; set; } = AtlasHighlightMode.All;

        [DataMember(Name = "maxVisibleNodes")]
        public int MaxVisibleNodes { get; set; } = 100;

        [DataMember(Name = "customExtensions")]
        public List<string> CustomExtensions { get; set; } = new List<string>();

        [DataMember(Name = "ignoredDirectories")]
        public List<string> IgnoredDirectories { get; set; } = new List<string>();

        [DataMember(Name = "nodes")]
        public List<AtlasSavedNodeDto> Nodes { get; set; } = new List<AtlasSavedNodeDto>();

        [DataMember(Name = "edges")]
        public List<AtlasSavedEdgeDto> Edges { get; set; } = new List<AtlasSavedEdgeDto>();

        [DataMember(Name = "nodeComments")]
        public Dictionary<string, string> NodeComments { get; set; } = new Dictionary<string, string>();

        [DataMember(Name = "edgeComments")]
        public Dictionary<string, string> EdgeComments { get; set; } = new Dictionary<string, string>();

        [DataMember(Name = "ignoredSymbolIds")]
        public List<string> IgnoredSymbolIds { get; set; } = new List<string>();

        [DataMember(Name = "schemes")]
        public List<AtlasBookmarkScheme> Schemes { get; set; } = new List<AtlasBookmarkScheme>();

        [DataMember(Name = "recentFiles")]
        public List<AtlasRecentFile> RecentFiles { get; set; } = new List<AtlasRecentFile>();
    }

    [DataContract]
    public sealed class AtlasIndexCacheDto
    {
        [DataMember(Name = "version")]
        public int Version { get; set; } = 1;

        [DataMember(Name = "rootDir")]
        public string RootDir { get; set; }

        [DataMember(Name = "indexedAtTicks")]
        public long IndexedAtTicks { get; set; }

        [DataMember(Name = "symbols")]
        public List<AtlasSymbol> Symbols { get; set; } = new List<AtlasSymbol>();

        [DataMember(Name = "relations")]
        public List<AtlasRelation> Relations { get; set; } = new List<AtlasRelation>();
    }

    // ═══════════════════════════════════════════════════════════════════════
    // Deterministic Color Utilities (Dark-Theme Tuned HSL Palette)
    // ═══════════════════════════════════════════════════════════════════════

    public static class AtlasColorHelper
    {
        private static readonly int[] SchemePalette = new int[]
        {
            Color.FromArgb(255, 76, 175, 255).ToArgb(),   // Sky Blue
            Color.FromArgb(255, 118, 224, 130).ToArgb(),  // Emerald
            Color.FromArgb(255, 255, 184, 77).ToArgb(),   // Amber
            Color.FromArgb(255, 214, 132, 255).ToArgb(),  // Orchid
            Color.FromArgb(255, 255, 112, 138).ToArgb(),  // Coral
            Color.FromArgb(255, 86, 224, 216).ToArgb(),   // Cyan
            Color.FromArgb(255, 240, 224, 102).ToArgb(),  // Lemon
            Color.FromArgb(255, 166, 198, 255).ToArgb()   // Periwinkle
        };

        public static int PickSchemeColor(int index)
        {
            int i = Math.Abs(index) % SchemePalette.Length;
            return SchemePalette[i];
        }

        public static Color GetSymbolColor(AtlasSymbol symbol)
        {
            if (symbol == null)
                return Color.FromArgb(160, 168, 182);

            switch (symbol.Kind)
            {
                case AtlasSymbolKind.Project:
                    return Color.FromArgb(132, 166, 255);
                case AtlasSymbolKind.Directory:
                    return Color.FromArgb(232, 194, 104);
                case AtlasSymbolKind.File:
                    return Color.FromArgb(148, 196, 172);
                case AtlasSymbolKind.Namespace:
                    return Color.FromArgb(186, 152, 232);
                case AtlasSymbolKind.CodePosition:
                    return Color.FromArgb(245, 148, 92);
                case AtlasSymbolKind.Unknown:
                    return Color.FromArgb(150, 150, 158);
                default:
                    return ColorFromKey(symbol.ColorGroupKey);
            }
        }

        public static Color ColorFromKey(string key)
        {
            if (string.IsNullOrEmpty(key))
                return Color.FromArgb(128, 178, 230);

            // FNV-1a 32-bit hash for deterministic cross-run color stability
            unchecked
            {
                uint hash = 2166136261u;
                for (int i = 0; i < key.Length; i++)
                {
                    hash ^= key[i];
                    hash *= 16777619u;
                }

                double hue = (hash % 360u);
                double sat = 0.56 + ((hash >> 8) % 20u) * 0.01;   // 0.56 - 0.75
                double lig = 0.54 + ((hash >> 16) % 14u) * 0.01;  // 0.54 - 0.67
                return HslToColor(hue, sat, lig);
            }
        }

        public static Color GetExtensionColor(string filePath)
        {
            string ext = (System.IO.Path.GetExtension(filePath ?? "") ?? "").ToLowerInvariant();
            switch (ext)
            {
                case ".cs": return Color.FromArgb(110, 210, 140);
                case ".xaml": return Color.FromArgb(100, 185, 255);
                case ".cpp":
                case ".cc":
                case ".cxx":
                case ".c": return Color.FromArgb(238, 152, 102);
                case ".h":
                case ".hpp":
                case ".hxx":
                case ".inl": return Color.FromArgb(204, 144, 240);
                default: return Color.FromArgb(170, 176, 188);
            }
        }

        public static Color HslToColor(double h, double s, double l)
        {
            double c = (1.0 - Math.Abs(2.0 * l - 1.0)) * s;
            double x = c * (1.0 - Math.Abs((h / 60.0) % 2.0 - 1.0));
            double m = l - c / 2.0;

            double r = 0, g = 0, b = 0;
            if (h < 60) { r = c; g = x; b = 0; }
            else if (h < 120) { r = x; g = c; b = 0; }
            else if (h < 180) { r = 0; g = c; b = x; }
            else if (h < 240) { r = 0; g = x; b = c; }
            else if (h < 300) { r = x; g = 0; b = c; }
            else { r = c; g = 0; b = x; }

            int ri = Math.Max(0, Math.Min(255, (int)Math.Round((r + m) * 255)));
            int gi = Math.Max(0, Math.Min(255, (int)Math.Round((g + m) * 255)));
            int bi = Math.Max(0, Math.Min(255, (int)Math.Round((b + m) * 255)));
            return Color.FromArgb(255, ri, gi, bi);
        }
    }
}
