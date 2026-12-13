// MainWindow.cs — ядро: поля, конструктор, IVisualizerDataProvider
#nullable enable

using Microsoft.Win32;
using NAudio.Wave;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using IOPath = System.IO.Path;

namespace AuroraPlayer
{
    public partial class MainWindow : Window, IVisualizerDataProvider
    {
        /// <summary>
        /// Путь из командной строки. Если пункт Проводника записан без кавычек (… %1), путь с пробелами
        /// приходит разорванным на несколько аргументов — склеиваем их обратно.
        /// </summary>
        private static string ResolveCommandLinePath(string[] args)
        {
            string first = NormalizeIncomingPath(args[1]);
            if (Directory.Exists(first) || File.Exists(first))
                return first;

            string joined = NormalizeIncomingPath(string.Join(" ", args.Skip(1)));
            if (Directory.Exists(joined) || File.Exists(joined))
                return joined;

            return first;
        }

        /// <summary>
        /// Чистит путь из командной строки: кавычки, и корень диска — "D:\" в кавычках приходит как D:"
        /// (обратная косая + кавычка трактуются как экранирование).
        /// </summary>
        internal static string NormalizeIncomingPath(string? raw)
        {
            string p = (raw ?? "").Trim().Trim('"').Trim();
            if (p.Length == 2 && char.IsLetter(p[0]) && p[1] == ':')
                p += "\\";
            return p;
        }

        // ─── Открытие файла/папки от второго экземпляра (single-instance IPC) ──────
        public async void OpenFromCommandLine(string? arg)
        {
            if (string.IsNullOrWhiteSpace(arg))
                return;

            if (!Dispatcher.CheckAccess())
            {
                _ = Dispatcher.BeginInvoke(new Action(() => OpenFromCommandLine(arg)));
                return;
            }

            try
            {
                // Пока не восстановлены сохранённые вкладки, новую не создаём — иначе восстановление её затрёт
                await _startupRestoreTask;
                if (_isClosingHandled) return;

                arg = NormalizeIncomingPath(arg);

                if (Directory.Exists(arg))
                {
                    // Папка из Проводника («Открыть в плеере») — в новую вкладку, не затирая текущий плейлист
                    OpenFolderInNewTab(arg, autoPlay: true);
                }
                else if (File.Exists(arg))
                {
                    var tab = OpenInNewTabIfNotEmpty(IOPath.GetFileNameWithoutExtension(arg));
                    await AddFilesAsync(new[] { arg }, tab, clearFirst: true, autoPlayFirst: true);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"OpenFromCommandLine error: {ex}");
                ReportFolderError(ex);
            }
        }

        // ─── Форматирование времени ───────────────────────────────────────────────
        private static string FormatTime(TimeSpan ts)
            => $"{(int)ts.TotalMinutes}:{ts.Seconds:D2}";

        // ─── Исправление кодировки тегов ─────────────────────────────────────────
        private static string FixEncoding(string input)
            => PlaylistService.FixEncoding(input);
    }
}

#nullable restore
