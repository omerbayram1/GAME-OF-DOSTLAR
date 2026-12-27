using System.Windows;
using System.IO;

namespace GameLoopPerformance;

public partial class App : Application
{
    private FileStream? _sessionLock;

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

        try
        {
            var directory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "GameLoopPerformance");
            Directory.CreateDirectory(directory);
            _sessionLock = new FileStream(
                Path.Combine(directory, "session.lock"), FileMode.OpenOrCreate,
                FileAccess.ReadWrite, FileShare.None);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show($"Uygulama zaten açık olabilir veya oturum kilidi oluşturulamadı:\n\n{exception.Message}",
                "GameLoop Performance", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown();
            return;
        }

        MainWindow = new MainWindow();
        MainWindow.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _sessionLock?.Dispose();
        base.OnExit(e);
    }
}
