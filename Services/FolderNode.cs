#nullable enable

using System;
using System.Collections.Generic;

namespace AuroraPlayer
{
    /// <summary>Узел дерева папок панели «Библиотека».</summary>
    public sealed class FolderNode
    {
        private bool _isExpanded;

        /// <summary>Имя папки (последний сегмент пути).</summary>
        public string Name { get; init; } = "";

        /// <summary>Полный путь узла от корневой папки: «Музыка\\Исполнитель\\Альбом» (ключ группы треков).</summary>
        public string Path { get; init; } = "";

        /// <summary>Сколько треков во всей ветке (папка и все её подпапки).</summary>
        public int TrackCount { get; set; }

        /// <summary>Индекс первого трека ветки в плейлисте (-1 — нет).</summary>
        public int FirstIndex { get; set; } = -1;

        public List<FolderNode> Children { get; } = new();

        internal Action<string, bool>? ExpandedChanged { get; set; }

        public bool IsExpanded
        {
            get => _isExpanded;
            set
            {
                if (_isExpanded == value) return;
                _isExpanded = value;
                ExpandedChanged?.Invoke(Path, value);
            }
        }
    }
}
#nullable restore
