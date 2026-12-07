using System;
using System.ComponentModel.Design;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Task = System.Threading.Tasks.Task;

namespace AIAssistant
{
    /// <summary>
    /// Registers Code Atlas commands:
    ///   - 0x0140: Tools > AI Assistant > Code Atlas (Open Tool Window)
    ///   - 0x0141: Editor Context Menu > Show in Code Atlas (Ctrl+Alt+G)
    ///   - 0x0142: Editor Context Menu > Show Call Graph (Callers &amp; Callees)
    /// </summary>
    internal sealed class OpenCodeAtlasCommand
    {
        public static readonly Guid CommandSet = new Guid("5be5d683-76a1-4d14-b6bb-e3aff99d83a9");
        public const int OpenWindowCommandId = 0x0140;
        public const int ShowInAtlasCommandId = 0x0141;
        public const int ShowCallGraphCommandId = 0x0142;

        private readonly AsyncPackage _package;

        private OpenCodeAtlasCommand(AsyncPackage package, OleMenuCommandService commandService)
        {
            _package = package;
            if (commandService == null) return;

            commandService.AddCommand(new MenuCommand(ExecuteOpenWindow, new CommandID(CommandSet, OpenWindowCommandId)));
            commandService.AddCommand(new MenuCommand(ExecuteShowInAtlas, new CommandID(CommandSet, ShowInAtlasCommandId)));
            commandService.AddCommand(new MenuCommand(ExecuteShowCallGraph, new CommandID(CommandSet, ShowCallGraphCommandId)));
        }

        public static OpenCodeAtlasCommand Instance { get; private set; }

        public static async Task InitializeAsync(AsyncPackage package)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            var cs = await package.GetServiceAsync(typeof(IMenuCommandService)) as OleMenuCommandService;
            Instance = new OpenCodeAtlasCommand(package, cs);
        }

        private void ExecuteOpenWindow(object sender, EventArgs e)
            => ThreadHelper.JoinableTaskFactory.RunAsync(async () => await OpenWindowAsync());

        private void ExecuteShowInAtlas(object sender, EventArgs e)
            => ThreadHelper.JoinableTaskFactory.RunAsync(async () => await ShowActiveCursorAsync(expandCalls: false));

        private void ExecuteShowCallGraph(object sender, EventArgs e)
            => ThreadHelper.JoinableTaskFactory.RunAsync(async () => await ShowActiveCursorAsync(expandCalls: true));

        public async System.Threading.Tasks.Task<CodeAtlasToolWindow> OpenWindowAsync()
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            var window = await _package.ShowToolWindowAsync(
                typeof(CodeAtlasToolWindow), 0, true, _package.DisposalToken) as CodeAtlasToolWindow;
            if (window?.Frame is IVsWindowFrame frame)
                frame.Show();
            return window;
        }

        public async Task ShowActiveCursorAsync(bool expandCalls)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            var window = await OpenWindowAsync();
            if (window != null && window.Panel != null)
            {
                window.Panel.ShowActiveEditorCursor(autoExpandCalls: expandCalls);
            }
        }
    }
}
