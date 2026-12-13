#nullable enable

using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace AuroraPlayer
{
    /// <summary>
    /// Пункт «Открыть в Aurora Player» в контекстном меню папок Проводника.
    /// Пишется в HKEY_CURRENT_USER — права администратора не нужны.
    /// Команда всегда с кавычками вокруг %1, поэтому пути с пробелами и кириллицей работают.
    /// </summary>
    internal static class ShellIntegration
    {
        private const string VerbName = "AuroraPlayer.Open";
        private const string MenuText = "Открыть в Aurora Player";

        private static readonly string[] Roots =
        {
            @"Software\Classes\Directory\shell\" + VerbName,
        };

        [DllImport("shell32.dll")]
        private static extern void SHChangeNotify(int wEventId, uint uFlags, IntPtr dwItem1, IntPtr dwItem2);

        private const int SHCNE_ASSOCCHANGED = 0x08000000;

        /// <summary>Создаёт или обновляет пункт меню (например, если exe переместили). Дёшево и безопасно.</summary>
        public static void EnsureRegistered()
        {
            try
            {
                string? exe = Environment.ProcessPath;
                if (string.IsNullOrEmpty(exe) || !File.Exists(exe)) return;

                string command = $"\"{exe}\" \"%1\"";
                // Путь для значка пишем без кавычек и без ",0": берётся первый значок из exe
                string icon = exe;
                bool changed = false;

                foreach (var root in Roots)
                {
                    string commandKeyPath = root + @"\command";

                    using (var menu = Registry.CurrentUser.OpenSubKey(root))
                    using (var existing = Registry.CurrentUser.OpenSubKey(commandKeyPath))
                    {
                        if (existing?.GetValue(null) as string == command &&
                            menu?.GetValue(null) as string == MenuText &&
                            menu?.GetValue("Icon") as string == icon)
                            continue;   // уже актуально
                    }

                    using (var key = Registry.CurrentUser.CreateSubKey(root))
                    {
                        key.SetValue(null, MenuText);
                        key.SetValue("Icon", icon);
                    }
                    using (var cmd = Registry.CurrentUser.CreateSubKey(commandKeyPath))
                    {
                        cmd.SetValue(null, command);
                    }
                    changed = true;
                }

                // Просим Проводник перечитать меню и значки
                if (changed)
                    SHChangeNotify(SHCNE_ASSOCCHANGED, 0, IntPtr.Zero, IntPtr.Zero);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"ShellIntegration.EnsureRegistered error: {ex.Message}");
            }
        }

        /// <summary>Удаляет пункт меню (запуск плеера с ключом --unregister-shell).</summary>
        public static void Unregister()
        {
            try
            {
                foreach (var root in Roots)
                    Registry.CurrentUser.DeleteSubKeyTree(root, throwOnMissingSubKey: false);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"ShellIntegration.Unregister error: {ex.Message}");
            }
        }
    }
}
#nullable restore
