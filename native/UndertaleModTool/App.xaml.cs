using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Configuration;
using System.Data;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;

namespace UndertaleModTool
{
    /// <summary>
    /// Logika interakcji dla klasy App.xaml
    /// </summary>
    public partial class App : Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            try
            {
                NativeStartupPage.Start();
                NativeStartupPage.ReportCurrent("Loading saved settings...");
                Settings.Load();
                NativeWelcomeAppearance.initialize();
                try
                {
                    NativeWelcomeAppearance.import_legacy_presets();
                }
                catch (Exception error)
                {
                    System.Diagnostics.Debug.WriteLine(error);
                }
                try
                {
                    InstanceThemes.import_legacy();
                    var welcome = InstanceThemes.Apply(Settings.Instance);
                    if (welcome != null)
                        Settings.Instance.WelcomeAppearance = welcome;
                }
                catch (Exception error)
                {
                    System.Diagnostics.Debug.WriteLine(error);
                }
                NativeStartupPage.CompleteStage("Loading saved settings...");

                NativeStartupPage.ReportCurrent("Loading compatibility...");
                UndertaleModLib.Decompiler.GameSpecificResolver.BaseDirectory = Program.GetExecutableDirectory();
                string compatibilityError = pt_enums.ApplySetting(Settings.Instance.pt_enum_resolve);
                if (compatibilityError != null)
                    System.Diagnostics.Debug.WriteLine(compatibilityError);
                NativeStartupPage.CompleteStage("Loading compatibility...");

                NativeStartupPage.ReportCurrent("Applying theme...");
                NativeTheme.apply(Settings.Instance);
                ui_scale.ApplyToOpenWindows(this, Settings.Instance.UiScale);
                NativeStartupPage.CompleteStage("Applying theme...");

                base.OnStartup(e);
                NativeStartupPage.ReportCurrent("Setting up window...");
                var main = new MainWindow();
                MainWindow = main;

                NativeStartupPage.ReportCurrent("Caching resource importers...");
                var watch = System.Diagnostics.Stopwatch.StartNew();
                NativeImporterScriptCache.prewarm(main);
                watch.Stop();
                System.Diagnostics.Debug.WriteLine("[MMMT startup] Caching resource importers... " + watch.ElapsedMilliseconds + " ms");
                NativeStartupPage.CompleteStage("Caching resource importers...");

                NativeStartupPage.ReportCurrent("Finishing windows...");
                main.ShowActivated = NativeStartupPage.should_activate_main_window();
                main.Show();
                main.UpdateLayout();
                NativeStartupPage.CompleteStage("Finishing windows...");
                if (NativeStartupPage.owns_foreground())
                    main.Activate();
            }
            finally
            {
                NativeStartupPage.Finish();
            }
        }
    }
}
