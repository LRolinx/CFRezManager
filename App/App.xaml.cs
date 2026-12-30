namespace CFRezManager;

public partial class App : System.Windows.Application
{
    protected override void OnStartup(System.Windows.StartupEventArgs e)
    {
        base.OnStartup(e);

        ShutdownMode = System.Windows.ShutdownMode.OnMainWindowClose;
        if (LithTechWorldBundleCommand.IsInvocation(e.Args))
        {
            ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown;
            Shutdown(LithTechWorldBundleCommand.Run(e.Args));
            return;
        }
        if (LithTechWorldDataExportCommand.IsInvocation(e.Args))
        {
            ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown;
            Shutdown(LithTechWorldDataExportCommand.Run(e.Args));
            return;
        }
        if (CftExportCommand.IsInvocation(e.Args))
        {
            ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown;
            int exitCode = CftExportCommand.Run(e.Args);
            Shutdown(exitCode);
            return;
        }

        if (TableDecodeAuditCommand.IsInvocation(e.Args))
        {
            ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown;
            int exitCode = TableDecodeAuditCommand.Run(e.Args);
            Shutdown(exitCode);
            return;
        }

        if (LithTechLtbHeaderInspectCommand.IsInvocation(e.Args))
        {
            ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown;
            int exitCode = LithTechLtbHeaderInspectCommand.Run(e.Args);
            Shutdown(exitCode);
            return;
        }

        if (LithTechTextureMapAuditCommand.IsInvocation(e.Args))
        {
            ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown;
            int exitCode = LithTechTextureMapAuditCommand.Run(e.Args);
            Shutdown(exitCode);
            return;
        }

        if (e.Args.Length == 4 && e.Args[0] == "--character-geometry-audit")
        {
            ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown;
            Shutdown(LithTechObjExportCommand.RunCharacterGeometryAudit(e.Args[1], e.Args[2], e.Args[3]));
            return;
        }

        if ((e.Args.Length == 4 || e.Args.Length == 5) && e.Args[0] == "--character-motion-audit")
        {
            ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown;
            Shutdown(LithTechObjExportCommand.RunCharacterMotionAudit(e.Args[1], e.Args[2], e.Args[3],
                e.Args.Length == 5 ? e.Args[4] : null));
            return;
        }

        if (e.Args.Length == 4 && e.Args[0] == "--character-skin-export")
        {
            ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown;
            Shutdown(LithTechObjExportCommand.RunCharacterSkins(e.Args[1], e.Args[2], e.Args[3]));
            return;
        }

        if (e.Args.Length == 3 && (e.Args[0] == "--model-inventory" || e.Args[0] == "--texture-inventory"))
        {
            ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown;
            Shutdown(LithTechModelInventoryCommand.Run(e.Args[1], e.Args[2], e.Args[0] == "--texture-inventory"));
            return;
        }

        if (e.Args.Length == 4 && e.Args[0] == "--export-model-batch")
        {
            ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown;
            Shutdown(LithTechObjExportCommand.RunBatch(e.Args[1], e.Args[2], e.Args[3]));
            return;
        }

        if (LithTechObjExportCommand.IsInvocation(e.Args))
        {
            ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown;
            int exitCode = LithTechObjExportCommand.Run(e.Args);
            Shutdown(exitCode);
            return;
        }

        if (CfgScanCommand.IsInvocation(e.Args))
        {
            ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown;
            int exitCode = CfgScanCommand.Run(e.Args);
            Shutdown(exitCode);
            return;
        }

        if (CfgDecodeCommand.IsInvocation(e.Args))
        {
            ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown;
            int exitCode = CfgDecodeCommand.Run(e.Args);
            Shutdown(exitCode);
            return;
        }

        if (PreviewTool.IsPreviewInvocation(e.Args))
        {
            LocalizedText.UseSavedLanguage();
            ThemeManager.ApplySavedTheme();
            string? errorMessage = null;
            if (PreviewTool.TryGetPreviewPath(e.Args, out string previewPath) &&
                PreviewTool.TryCreateWindow(previewPath, out System.Windows.Window? previewWindow, out errorMessage) &&
                previewWindow is not null)
            {
                MainWindow = previewWindow;
                previewWindow.Show();
            }
            else
            {
                System.Windows.MessageBox.Show(
                    errorMessage ?? LocalizedText.T("PreviewUnsupportedFile"),
                    LocalizedText.T("PreviewFailedTitle"),
                    System.Windows.MessageBoxButton.OK,
                    System.Windows.MessageBoxImage.Information);
                Shutdown(1);
            }

            return;
        }

        LocalizedText.UseSavedLanguage();
        ThemeManager.ApplySavedTheme();
        if (e.Args.FirstOrDefault() == "--converter")
        {
            MainWindow = new ConverterWindow(paths: e.Args.Skip(1).ToArray());
            MainWindow.Show();
            return;
        }
        ThumbnailDiskCache.TryClearLegacyCache();

        var mainWindow = new MainWindow();
        MainWindow = mainWindow;
        mainWindow.Show();
    }
}
