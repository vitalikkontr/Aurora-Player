#nullable enable

using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Threading;

namespace AuroraPlayer
{
    /// <summary>
    /// ObservableCollection с массовым добавлением: одно уведомление Reset вместо тысяч Add —
    /// список из 3–4 тысяч треков не «подвешивает» интерфейс.
    /// </summary>
    public class RangeObservableCollection<T> : ObservableCollection<T>
    {
        public void AddRange(IReadOnlyList<T> items)
        {
            if (items == null || items.Count == 0) return;

            CheckReentrancy();
            for (int i = 0; i < items.Count; i++)
                Items.Add(items[i]);

            OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
            OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
            OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
        }
    }

    public class PlaylistTab : INotifyPropertyChanged
    {
        private string _title = "Плейлист";
        private int _selectedIndex = -1;
        private bool _isEditing;
        private bool _isPlayingSource;
        private bool _isSourcePaused;
        private int _loadingCount;
        private readonly List<CancellationTokenSource> _scans = new();

        public event PropertyChangedEventHandler? PropertyChanged;

        public string Title
        {
            get => _title;
            set => SetField(ref _title, string.IsNullOrWhiteSpace(value) ? "Плейлист" : value.Trim());
        }

        /// <summary>Вкладка сейчас переименовывается (показывается поле ввода).</summary>
        public bool IsEditing
        {
            get => _isEditing;
            set => SetField(ref _isEditing, value);
        }

        /// <summary>Из этой вкладки сейчас играет (или стоит на паузе) музыка — на заголовке показывается значок звука.</summary>
        public bool IsPlayingSource
        {
            get => _isPlayingSource;
            set => SetField(ref _isPlayingSource, value);
        }

        /// <summary>Трек из этой вкладки загружен, но стоит на паузе (значок приглушается).</summary>
        public bool IsSourcePaused
        {
            get => _isSourcePaused;
            set => SetField(ref _isSourcePaused, value);
        }

        /// <summary>В эту вкладку сейчас загружается папка/файлы.</summary>
        public bool IsLoading => _loadingCount > 0;

        /// <summary>Папка, из которой собрана вкладка (для информации).</summary>
        public string? SourceFolder { get; set; }

        /// <summary>Вкладка создана для открытого из Проводника: пока в ней только временные треки, она не сохраняется.</summary>
        public bool IsShellTab { get; set; }

        /// <summary>Показывать в списке заголовки папок (когда треки добавлены из папки с подпапками).</summary>
        public bool ShowFolders { get; set; } = true;

        /// <summary>Какие папки дерева «Библиотеки» развёрнуты (ключ — путь узла). Нет записи — только корни.</summary>
        public Dictionary<string, bool> FolderExpanded { get; } = new(System.StringComparer.OrdinalIgnoreCase);

        public RangeObservableCollection<TrackItem> Tracks { get; set; } = new();

        public int SelectedIndex
        {
            get => _selectedIndex;
            set => SetField(ref _selectedIndex, value);
        }

        // ─── Фоновые загрузки вкладки ─────────────────────────────────────────

        /// <summary>Регистрирует новую загрузку. cancelPrevious — отменить прежние (замена содержимого).</summary>
        public CancellationTokenSource BeginScan(bool cancelPrevious)
        {
            var cts = new CancellationTokenSource();
            lock (_scans)
            {
                if (cancelPrevious)
                {
                    foreach (var old in _scans)
                    {
                        try { old.Cancel(); } catch { }
                    }
                }
                _scans.Add(cts);
                _loadingCount = _scans.Count;
            }
            OnPropertyChanged(nameof(IsLoading));
            return cts;
        }

        public void EndScan(CancellationTokenSource cts)
        {
            lock (_scans)
            {
                _scans.Remove(cts);
                _loadingCount = _scans.Count;
            }
            try { cts.Dispose(); } catch { }
            OnPropertyChanged(nameof(IsLoading));
        }

        /// <summary>Отменяет все загрузки вкладки (закрытие вкладки, очистка).</summary>
        public void CancelScans()
        {
            lock (_scans)
            {
                foreach (var c in _scans)
                {
                    try { c.Cancel(); } catch { }
                }
            }
        }

        private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

        private void SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
        {
            if (Equals(field, value)) return;
            field = value;
            OnPropertyChanged(propertyName);
        }
    }
}
#nullable restore
