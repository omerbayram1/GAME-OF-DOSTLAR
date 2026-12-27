using System.Windows;

namespace GameLoopPerformance;

public partial class App : Application
{
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args.Length > 0 && e.Args[0] == "--update-worker")
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            try
            {
                await UpdateService.RunWorkerAsync(e.Args);
            }
            catch (Exception exception)
            {
                MessageBox.Show($"Güncelleme yüklenemedi:\n\n{exception.Message}",
                    "GameLoop Performance", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                Shutdown();
            }

            return;
        }

        MainWindow = new MainWindow();
        MainWindow.Show();
    }
}
