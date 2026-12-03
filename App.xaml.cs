#nullable enable

using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace AuroraPlayer
{
    public partial class App : Application
    {
        private static string GetMutexName()
        {
            using var proc = Process.GetCurrentProcess();
            return $"AuroraPlayer_SingleInstance_{proc.SessionId}";
        }

        private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

        private Mutex? _mutex;
        private Thread? _pipeThread;
        private CancellationTokenSource? _pipeCts;
        private bool _ownsMutex;

        public App()
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        }

        private static string GetPipeName()
        {
            using var proc = Process.GetCurrentProcess();
            return $"AuroraPlayer_IPC_{proc.SessionId}";
        }

        protected override void OnStartup(StartupEventArgs e)
        {
            if (e.Args.Length > 0 && e.Args[0].Equals("--unregister-shell", StringComparison.OrdinalIgnoreCase))
            {
                try { ShellIntegration.Unregister(); }
                catch (Exception ex) { Log($"SHELL UNREG ERROR {ex}"); }
                Shutdown(0);
                return;
            }

            _mutex = new Mutex(initiallyOwned: true, GetMutexName(), out _ownsMutex);

            Log($"START owner={_ownsMutex} args=[{string.Join(" | ", e.Args)}]");

            if (!_ownsMutex)
            {
                string arg = JoinArgs(e.Args);
                bool sent = string.IsNullOrEmpty(arg) || SendToRunningInstance(arg);
                Log($"SEND arg=[{arg}] ok={sent}");

                if (!sent)
                {
                    MessageBox.Show(
                        "Не удалось передать путь уже запущенному плееру.\n\n" +
                        $"{arg}\n\nЗакройте Aurora Player и откройте папку снова. " +
                        "Если плеер запущен от имени администратора, а Проводник — нет, запускайте плеер обычным образом.",
                        "Aurora Player", MessageBoxButton.OK, MessageBoxImage.Warning);
                }

                _mutex.Dispose();
                _mutex = null;
                Shutdown(0);
                return;
            }

            base.OnStartup(e);
            StartPipeServer();

            ThreadPool.QueueUserWorkItem(_ =>
            {
                try { ShellIntegration.EnsureRegistered(); }
                catch (Exception ex) { Log($"SHELL REG ERROR {ex}"); }
            });
        }

        protected override void OnExit(ExitEventArgs e)
        {
            try { _pipeCts?.Cancel(); } catch { }
            try { _pipeThread?.Join(300); } catch { }
            _pipeThread = null;
            _pipeCts?.Dispose();
            _pipeCts = null;

            if (_ownsMutex)
            {
                try { _mutex?.ReleaseMutex(); } catch { }
            }
            _mutex?.Dispose();
            _mutex = null;

            base.OnExit(e);
        }

        private static bool SendToRunningInstance(string filePath)
        {
            try
            {
                using var client = new NamedPipeClientStream(
                    ".",
                    GetPipeName(),
                    PipeDirection.Out,
                    PipeOptions.None);
                client.Connect(timeout: 3000);
                using var writer = new StreamWriter(client, Utf8NoBom);
                writer.WriteLine(filePath);
                writer.Flush();
                return true;
            }
            catch (Exception ex)
            {
                Log($"SEND ERROR {ex}");
                return false;
            }
        }

        private static string JoinArgs(string[] args)
        {
            if (args.Length == 0) return "";

            string first = AuroraPlayer.MainWindow.NormalizeIncomingPath(args[0]);
            if (!string.IsNullOrEmpty(first) && (Directory.Exists(first) || File.Exists(first)))
                return first;

            string joined = AuroraPlayer.MainWindow.NormalizeIncomingPath(string.Join(" ", args));
            if (!string.IsNullOrEmpty(joined) && (Directory.Exists(joined) || File.Exists(joined)))
                return joined;

            return first;
        }

        public static void Log(string message)
        {
            try
            {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AuroraPlayer");
                Directory.CreateDirectory(dir);
                string file = Path.Combine(dir, "launch.log");
                if (File.Exists(file) && new FileInfo(file).Length > 256 * 1024)
                    File.Delete(file);
                File.AppendAllText(file, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] pid={Environment.ProcessId} {message}\n");
            }
            catch { }
        }

        private void StartPipeServer()
        {
            _pipeCts = new CancellationTokenSource();
            var token = _pipeCts.Token;

            _pipeThread = new Thread(() => PipeServerLoop(token))
            {
                IsBackground = true,
                Name = "AuroraPlayer.PipeServer"
            };
            _pipeThread.Start();
        }

        private void PipeServerLoop(CancellationToken token)
        {
            string pipeName = GetPipeName();

            while (!token.IsCancellationRequested)
            {
                try
                {
                    using var server = new NamedPipeServerStream(
                        pipeName,
                        PipeDirection.In,
                        1,
                        PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

                    server.WaitForConnectionAsync(token).GetAwaiter().GetResult();

                    using var cancelReg = token.Register(() =>
                    {
                        try { server.Dispose(); } catch { }
                    });

                    using var reader = new StreamReader(server, Utf8NoBom);
                    string? path = reader.ReadLine();

                    Log($"PIPE received [{path}]");

                    if (path != null &&
                        !token.IsCancellationRequested &&
                        !Dispatcher.HasShutdownStarted &&
                        !Dispatcher.HasShutdownFinished)
                    {
                        try
                        {
                            Dispatcher.BeginInvoke(new Action(() => OnFileReceivedFromPipe(path)));
                        }
                        catch (Exception ex)
                        {
                            Log($"PIPE dispatch error {ex.GetType().Name}: {ex.Message}");
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    Log($"PIPE server error {ex.GetType().Name}: {ex.Message}");
                    if (token.WaitHandle.WaitOne(300))
                        break;
                }
            }
        }

        private async void OnFileReceivedFromPipe(string path)
        {
            try
            {
                for (int attempt = 0; attempt < 60; attempt++)
                {
                    if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
                        return;

                    if (this.MainWindow is AuroraPlayer.MainWindow player && player.IsLoaded)
                    {
                        player.RestoreFromTray();
                        if (player.WindowState == WindowState.Minimized)
                            player.WindowState = WindowState.Normal;
                        player.Activate();
                        player.Focus();

                        if (!string.IsNullOrWhiteSpace(path))
                        {
                            Log($"PIPE dispatch -> OpenFromCommandLine [{path}]");
                            try { player.OpenFromCommandLine(path); }
                            catch (Exception ex) { Log($"OpenFromCommandLine error {ex}"); }
                        }
                        return;
                    }

                    await Task.Delay(250);
                }

                Log($"PIPE dropped (window never loaded) [{path}]");
            }
            catch (Exception ex)
            {
                Log($"PIPE handler error {ex}");
            }
        }
    }
}

#nullable restore