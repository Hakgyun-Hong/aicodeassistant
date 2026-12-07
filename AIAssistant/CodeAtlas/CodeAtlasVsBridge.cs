using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using EnvDTE;
using EnvDTE80;
using Microsoft.VisualStudio.Shell;

namespace AIAssistant.CodeAtlas
{
    public sealed class VsCursorContext
    {
        public string FilePath { get; set; }
        public int Line { get; set; }
        public int Column { get; set; }
        public string SelectedText { get; set; }
        public bool IsWholeLineSelected { get; set; }
        public string WordUnderCursor { get; set; }
        public string LineText { get; set; }
    }

    /// <summary>
    /// Isolated Visual Studio EnvDTE bridge for Code Atlas.
    /// Handles solution discovery, live cursor inspection, bidirectional editor navigation,
    /// and DocumentSaved incremental re-indexing. Strictly local (zero network calls).
    /// </summary>
    public sealed class CodeAtlasVsBridge : IDisposable
    {
        private DocumentEvents _docEvents;
        private Action<string> _onFileSaved;

        private static DTE2 Dte
        {
            get { return Helper.DteInstance; }
        }

        public void HookDocumentSaved(Action<string> onFileSaved)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            _onFileSaved = onFileSaved;
            try
            {
                if (Dte != null && _docEvents == null)
                {
                    _docEvents = Dte.Events.DocumentEvents;
                    _docEvents.DocumentSaved += OnVsDocumentSaved;
                }
            }
            catch
            {
                // Ignore if VS events unavailable
            }
        }

        private void OnVsDocumentSaved(Document document)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            try
            {
                string path = document != null ? document.FullName : null;
                if (!string.IsNullOrEmpty(path) && _onFileSaved != null)
                {
                    _onFileSaved(path);
                }
            }
            catch
            {
            }
        }

        public void Dispose()
        {
            try
            {
                if (_docEvents != null)
                {
                    _docEvents.DocumentSaved -= OnVsDocumentSaved;
                    _docEvents = null;
                }
            }
            catch
            {
            }
        }

        public string GetSolutionDirectory()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            try
            {
                if (Dte == null) return null;
                if (Dte.Solution != null && !string.IsNullOrEmpty(Dte.Solution.FullName))
                {
                    return Path.GetDirectoryName(Dte.Solution.FullName);
                }
                if (Dte.ActiveDocument != null && !string.IsNullOrEmpty(Dte.ActiveDocument.FullName))
                {
                    return Path.GetDirectoryName(Dte.ActiveDocument.FullName);
                }
            }
            catch
            {
            }
            return null;
        }

        public List<string> GetOpenDocumentPaths()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var list = new List<string>();
            try
            {
                if (Dte == null || Dte.Documents == null) return list;
                foreach (Document doc in Dte.Documents)
                {
                    if (!string.IsNullOrEmpty(doc.FullName) && File.Exists(doc.FullName))
                        list.Add(doc.FullName);
                }
            }
            catch
            {
            }
            return list;
        }

        public VsCursorContext GetActiveCursorContext()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            try
            {
                if (Dte == null || Dte.ActiveDocument == null)
                    return null;

                var doc = Dte.ActiveDocument;
                var sel = doc.Selection as TextSelection;
                if (sel == null)
                    return new VsCursorContext { FilePath = doc.FullName, Line = 1, Column = 1 };

                int line = sel.ActivePoint.Line;
                int col = sel.ActivePoint.LineCharOffset;
                string selected = sel.Text ?? "";

                // Extract full line text for identifier extraction & preview
                var editPt = sel.ActivePoint.CreateEditPoint();
                string lineText = editPt.GetLines(line, line + 1) ?? "";
                string trimmedLine = lineText.Trim();

                bool isWholeLine = !string.IsNullOrEmpty(selected) &&
                                   !selected.Contains("\n") &&
                                   selected.Trim().Length >= Math.Max(8, trimmedLine.Length - 2);

                string word = ExtractIdentifierAt(lineText, col - 1);
                if (string.IsNullOrEmpty(word) && !string.IsNullOrEmpty(selected))
                {
                    string sTrim = selected.Trim();
                    if (Regex.IsMatch(sTrim, @"^[A-Za-z_][A-Za-z0-9_.:]*$"))
                        word = sTrim;
                }

                return new VsCursorContext
                {
                    FilePath = doc.FullName,
                    Line = line,
                    Column = col,
                    SelectedText = selected,
                    IsWholeLineSelected = isWholeLine,
                    WordUnderCursor = word,
                    LineText = trimmedLine
                };
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// Triggers VS GoToDefinition (Alt+H) and returns the destination cursor context.
        /// </summary>
        public VsCursorContext GotoDefinitionAndGetContext()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            try
            {
                if (Dte == null) return null;
                Dte.ExecuteCommand("Edit.GoToDefinition", "");
                return GetActiveCursorContext();
            }
            catch
            {
                return null;
            }
        }

        public void NavigateToSymbol(AtlasSymbol sym)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (sym == null || string.IsNullOrEmpty(sym.FilePath))
                return;

            // Open folder locally in Explorer for Directory / Project nodes
            if (sym.Kind == AtlasSymbolKind.Directory)
            {
                OpenLocalFolder(sym.FilePath);
                return;
            }
            if (sym.Kind == AtlasSymbolKind.Project)
            {
                string dir = Path.GetDirectoryName(sym.FilePath);
                if (!string.IsNullOrEmpty(dir)) OpenLocalFolder(dir);
                return;
            }

            NavigateToLocation(sym.FilePath, sym.StartLine, sym.Column, sym.Name);
        }

        public void NavigateToEdge(AtlasGraphEdge edge, AtlasGraphNode srcNode, AtlasGraphNode dstNode)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (edge == null || srcNode == null) return;

            string file = srcNode.Symbol.FilePath;
            int line = edge.CallSiteLine > 0 ? edge.CallSiteLine : srcNode.Symbol.StartLine;
            string token = dstNode != null ? dstNode.Symbol.Name : null;

            NavigateToLocation(file, line, edge.CallSiteColumn > 0 ? edge.CallSiteColumn : 1, token);
        }

        public void NavigateToFile(string filePath)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            NavigateToLocation(filePath, 1, 1, null);
        }

        public void NavigateToLocation(string filePath, int targetLine, int targetCol, string fallbackToken)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath))
                return;

            try
            {
                if (Dte == null) return;

                var win = Dte.ItemOperations.OpenFile(filePath, EnvDTE.Constants.vsViewKindCode);
                if (win != null) win.Activate();

                var doc = Dte.ActiveDocument;
                var sel = doc != null ? doc.Selection as TextSelection : null;
                if (sel == null) return;

                int resolvedLine = Math.Max(1, targetLine);

                // Live line-offset refinement: if the file was edited, search nearby (±120 lines) for the token
                if (!string.IsNullOrEmpty(fallbackToken))
                {
                    int refined = FindNearestTokenLine(doc, resolvedLine, fallbackToken, 120);
                    if (refined > 0) resolvedLine = refined;
                }

                sel.GotoLine(resolvedLine, false);
                if (targetCol > 1)
                {
                    sel.MoveToLineAndOffset(resolvedLine, targetCol, false);
                }
                sel.ActivePoint.TryToShow(vsPaneShowHow.vsPaneShowCentered, null);
            }
            catch
            {
            }
        }

        private static int FindNearestTokenLine(Document doc, int approxLine, string token, int radius)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            try
            {
                var textDoc = doc.Object("TextDocument") as TextDocument;
                if (textDoc == null) return approxLine;

                int totalLines = textDoc.EndPoint.Line;
                int start = Math.Max(1, approxLine - radius);
                int end = Math.Min(totalLines, approxLine + radius);

                var ep = textDoc.StartPoint.CreateEditPoint();
                string chunk = ep.GetLines(start, end + 1);
                if (string.IsNullOrEmpty(chunk)) return approxLine;

                var lines = chunk.Split('\n');
                var rx = new Regex(@"\b" + Regex.Escape(token) + @"\b");

                // Check exact line first
                int exactIdx = approxLine - start;
                if (exactIdx >= 0 && exactIdx < lines.Length && rx.IsMatch(lines[exactIdx]))
                    return approxLine;

                int bestLine = -1;
                int bestDelta = int.MaxValue;
                for (int i = 0; i < lines.Length; i++)
                {
                    if (rx.IsMatch(lines[i]))
                    {
                        int candidateLine = start + i;
                        int delta = Math.Abs(candidateLine - approxLine);
                        if (delta < bestDelta)
                        {
                            bestDelta = delta;
                            bestLine = candidateLine;
                        }
                    }
                }
                return bestLine > 0 ? bestLine : approxLine;
            }
            catch
            {
                return approxLine;
            }
        }

        private static string ExtractIdentifierAt(string line, int zeroBasedCol)
        {
            if (string.IsNullOrEmpty(line)) return "";
            int idx = Math.Max(0, Math.Min(line.Length - 1, zeroBasedCol));

            // If cursor sits right after an identifier, step back 1 char
            if (!IsIdentChar(line[idx]) && idx > 0 && IsIdentChar(line[idx - 1]))
                idx--;

            if (!IsIdentChar(line[idx]))
                return "";

            int left = idx;
            while (left > 0 && IsIdentChar(line[left - 1])) left--;

            int right = idx;
            while (right + 1 < line.Length && IsIdentChar(line[right + 1])) right++;

            // Also include immediate Class.Method or Class::Method prefix if present
            if (left >= 2 && line[left - 1] == '.' && IsIdentChar(line[left - 2]))
            {
                int pLeft = left - 2;
                while (pLeft > 0 && IsIdentChar(line[pLeft - 1])) pLeft--;
                return line.Substring(pLeft, right - pLeft + 1);
            }
            if (left >= 3 && line[left - 1] == ':' && line[left - 2] == ':' && IsIdentChar(line[left - 3]))
            {
                int pLeft = left - 3;
                while (pLeft > 0 && IsIdentChar(line[pLeft - 1])) pLeft--;
                return line.Substring(pLeft, right - pLeft + 1);
            }

            return line.Substring(left, right - left + 1);
        }

        private static bool IsIdentChar(char c)
        {
            return c == '_' || char.IsLetterOrDigit(c);
        }

        private static void OpenLocalFolder(string folderPath)
        {
            try
            {
                if (Directory.Exists(folderPath))
                {
                    Process.Start("explorer.exe", "\"" + folderPath + "\"");
                }
            }
            catch
            {
            }
        }
    }
}
