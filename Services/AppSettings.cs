#nullable enable

using System.Collections.Generic;

namespace AuroraPlayer
{
    /// <summary>Структура для сохранения одной вкладки плейлиста.</summary>
    public class SavedTabDto
    {
        public string Title { get; set; } = "Плейлист";

        /// <summary>[Устарело] Только пути. Читается для совместимости со старыми настройками.</summary>
        public List<string> Paths { get; set; } = new();

        /// <summary>Треки вкладки вместе с тегами и CUE-смещениями — при запуске теги заново не читаются.</summary>
        public List<SavedTrackDto>? Tracks { get; set; }

        public string? SourceFolder { get; set; }

        /// <summary>Показывать заголовки папок в списке (структура папок вкладки).</summary>
        public bool ShowFolders { get; set; } = true;
    }

    /// <summary>Один трек вкладки в сохранённой сессии.</summary>
    public class SavedTrackDto
    {
        public string Path { get; set; } = "";
        public string Title { get; set; } = "";
        public string Artist { get; set; } = "";
        public string Genre { get; set; } = "";
        public string Duration { get; set; } = "—";
        public string Format { get; set; } = "";
        public int Bitrate { get; set; }
        public int SampleRate { get; set; }
        public int BitsPerSample { get; set; }
        public bool IsCue { get; set; }
        public long CueStartTicks { get; set; }
        public long CueEndTicks { get; set; }

        /// <summary>Папка трека относительно добавленной корневой папки («Музыка\Исполнитель\Альбом»).</summary>
        public string GroupPath { get; set; } = "";
    }

    /// <summary>Данные, сохраняемые между сеансами.</summary>
    public class AppSettings
    {
        // ── Плейлист / позиция ────────────────────────────────────────────────────
        /// <summary>Последняя открытая папка (сохраняется для обратной совместимости).</summary>
        public string? LastFolder { get; set; }

        /// <summary>[Устарело, заменено на SavedTabs] Пути всех треков плейлиста.</summary>
        public List<string>? SavedPaths { get; set; }

        /// <summary>Сохраненные вкладки плейлиста со списком треков и названиями.</summary>
        public List<SavedTabDto>? SavedTabs { get; set; }

        /// <summary>Индекс активной вкладки при закрытии.</summary>
        public int ActiveTabIndex { get; set; } = 0;

        public int LastIndex { get; set; } = -1;
        public double LastPosition { get; set; }

        // ── Звук / эффекты ────────────────────────────────────────────────────────
        public double Volume { get; set; } = 0.75;
        public bool Shuffle { get; set; }
        public bool Repeat { get; set; }

        /// <summary>Режим «по альбомам»: воспроизведение не выходит за пределы папки текущего трека.</summary>
        public bool AlbumMode { get; set; }

        /// <summary>Сворачивать окно в трей (значок справа у часов) вместо панели задач.</summary>
        public bool MinimizeToTray { get; set; } = true;
        public bool SurroundOn { get; set; }
        public float SurroundWidth { get; set; } = 0.5f;
        public float[]? EqGains { get; set; }
        public int EqPreset { get; set; } = -1;

        // ── Микшер ───────────────────────────────────────────────────────────────
        public int MixMode { get; set; }
        public float MixWidth { get; set; } = 1.0f;
        public float MixLfeWeight { get; set; }

        // ── Аудио-устройство ──────────────────────────────────────────────────────
        public string? AudioDeviceName { get; set; }

        // ── Визуализатор ──────────────────────────────────────────────────────────
        public int VizMode { get; set; }
        public double VizLeft { get; set; } = 100;
        public double VizTop { get; set; } = 100;
        public double VizWidth { get; set; } = 760;
        public double VizHeight { get; set; } = 430;

        // ── Окно ─────────────────────────────────────────────────────────────────
        public double WindowLeft { get; set; } = 100;
        public double WindowTop { get; set; } = 100;
        public double WindowWidth { get; set; } = 420;
        public double WindowHeight { get; set; } = 680;
        public bool IsMini { get; set; }
        public double MiniPlayerWidth { get; set; } = 480;

        // ── Цвета темы ────────────────────────────────────────────────────────────
        public string? ColorAccent1 { get; set; }
        public string? ColorAccent2 { get; set; }
        public string? ColorCyan { get; set; }
    }
}

#nullable restore
