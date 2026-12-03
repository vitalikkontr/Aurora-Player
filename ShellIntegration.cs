#nullable enable

using System;
using System.Diagnostics;
using System.IO;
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

        /// <summary>Создаёт или обновляет пункт меню (например, если exe переместили). Дёшево и безопасно.</summary>
        public static void EnsureRegistered()
        {
            try
            {
                string? exe = Environment.ProcessPath;
                if (string.IsNullOrEmpty(exe) || !File.Exists(exe)) return;

                string command = $"\"{exe}\" \"%1\"";

                foreach (var root in Roots)
                {
                    string commandKeyPath = root + @"\command";

                    using (var existing = Registry.CurrentUser.OpenSubKey(commandKeyPath))
                    {
                        if (existing?.GetValue(null) as string == command &&
                            Registry.CurrentUser.OpenSubKey(root)?.GetValue(null) as string == MenuText)
                            continue;   // уже актуально
                    }

                    using (var key = Registry.CurrentUser.CreateSubKey(root))
                    {
                        key.SetValue(null, MenuText);
                        key.SetValue("Icon", $"\"{exe}\",0");
                    }
                    using (var cmd = Registry.CurrentUser.CreateSubKey(commandKeyPath))
                    {
                        cmd.SetValue(null, command);
                    }
                }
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
