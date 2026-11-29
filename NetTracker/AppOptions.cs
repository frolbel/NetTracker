namespace NetTracker
{
    /// <summary>
    /// DTO (Data Transfer Object) с конфигурацией утилиты.
    /// Содержит итоговые параметры командной строки после парсинга и раскрытия шаблонов.
    /// </summary>
    public class AppOptions
    {
        /// <summary>
        /// Флаг --elevate (-e). Указывает, нужно ли автоматически запрашивать права администратора (UAC) 
        /// с перезапуском в новом окне, если текущих прав недостаточно.
        /// </summary>
        public bool RequestElevation { get; set; } = false;

        /// <summary>
        /// Флаг --topmost. Указывает, нужно ли закрепить окно консоли поверх всех остальных окон ОС.
        /// </summary>
        public bool RequestTopMost { get; set; } = false;

        /// <summary>
        /// Флаг --in (-i). Путь к файлу (.json или .csv) для оффлайн-импорта исторических данных.
        /// </summary>
        /// <remarks>
        ///  Если задан, мониторинг ETW не запускается.
        /// </remarks>
        public string? InPath { get; set; }

        /// <summary>
        /// Флаг --out (-o). Путь для сохранения перехваченных данных после завершения мониторинга 
        /// (или после конвертации в оффлайн-режиме).
        /// </summary>
        public string? OutPath { get; set; }

        /// <summary>
        /// Флаг --type (-t) или автоопределенный формат по расширению файла. 
        /// Определяет структуру экспортируемого файла (Raw, Json, Csv, Host, Dummy).
        /// </summary>
        /// <remarks>
        /// По умолчанию: Host (без ширения файла) и для отличых от *.raw, *.json, *.csv - Raw.
        /// </remarks>
        public ExportFormat OutType { get; set; } = ExportFormat.Host;

        /// <summary>
        /// Путь, переданный в флаг --stats="<путь>". Определяет файл для сохранения аналитического отчета.
        /// Если содержит макросы (например, {%date}), они уже будут раскрыты парсером.
        /// </summary>
        public string? StatsPath { get; set; }

        /// <summary>
        /// Флаг --stats. Указывает, нужно ли выводить аналитический отчет (статистику) в консоль.
        /// </summary>
        public bool PrintStatsToConsole { get; set; } = false;

        /// <summary>
        /// Список целевых процессов для мониторинга (очищенные от путей и расширений). 
        /// Сбор происходит из позиционных аргументов (без дефисов).
        /// </summary>
        public HashSet<string> TargetProcesses { get; } = new(StringComparer.OrdinalIgnoreCase);
    }
}
