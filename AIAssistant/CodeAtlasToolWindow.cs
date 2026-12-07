using System;
using System.Runtime.InteropServices;
using System.Windows.Forms.Integration;
using Microsoft.VisualStudio.Shell;
using AIAssistant.CodeAtlas;

namespace AIAssistant
{
    /// <summary>
    /// Code Atlas — Local Call Graph Visualization Tool Window.
    /// Hosts CodeAtlasPanel via WindowsFormsHost for VS 2022 compatibility.
    /// Automatically persists local workspace JSON on close.
    /// </summary>
    [Guid("c7e4a2d9-8f13-4b6e-9a51-2d8c7f30e6b4")]
    public sealed class CodeAtlasToolWindow : ToolWindowPane
    {
        public CodeAtlasPanel Panel { get; private set; }

        public CodeAtlasToolWindow() : base(null)
        {
            Caption = "🗺️ Code Atlas (Local Call Graph)";
            Panel = new CodeAtlasPanel { Dock = System.Windows.Forms.DockStyle.Fill };
            Content = new WindowsFormsHost { Child = Panel };
        }

        protected override void OnClose()
        {
            try
            {
                if (Panel != null)
                    Panel.SaveWorkspaceOnClose();
            }
            catch
            {
            }
            base.OnClose();
        }
    }
}
