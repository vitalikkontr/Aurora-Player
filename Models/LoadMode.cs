// MainWindow.DragDrop.cs — drag-and-drop и открытие файлов/папок.
// Добавление/замена НЕ запускает воспроизведение.
// Режимы загрузки в непустой плейлист: «Добавить», «Заменить», «В новую вкладку».
//   • обычный бросок           → спрашиваем (маленькое окно выбора);
//   • бросок с зажатым Shift   → сразу «Заменить»;
//   • бросок с зажатым Ctrl    → сразу «Добавить».
// Пустой плейлист выбора не требует — файлы просто загружаются.
#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace AuroraPlayer
{
    /// <summary>Что делать с содержимым плейлиста при загрузке новых файлов.</summary>
    internal enum LoadMode
    {
        Add,       // добавить к существующим трекам
        Replace,   // очистить плейлист и загрузить новое
        NewTab,    // создать новую вкладку
    }
}
#nullable restore
