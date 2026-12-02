using System.Text.RegularExpressions;

namespace NetTracker
{
    /// <summary>
    /// Отвечает за разбор аргументов командной строки и обработку динамических шаблонов.
    /// </summary>
    public static class CommandLineParser
    {
        /// <summary>
        /// Разбирает переданные аргументы командной строки и возвращает строго типизированный объект настроек.
        /// </summary>
        /// <param name="args">Массив аргументов, переданный при запуске приложения.</param>
        /// <returns>Объект <see cref="AppOptions"/> с конфигурацией утилиты.</returns>
        public static AppOptions Parse(string[] args)
        {
            var options = new AppOptions();
            string? explicitTypeStr = null;
            var rawProcessArgs = new List<string>();

            // 1. Первичный разбор флагов
            foreach (var arg in args)
            {
                if (arg.Equals("--elevate", StringComparison.OrdinalIgnoreCase) || arg.Equals("-e", StringComparison.OrdinalIgnoreCase))
                {
                    options.RequestElevation = true;
                }
                else if (arg.Equals("--topmost", StringComparison.OrdinalIgnoreCase))
                {
                    options.RequestTopMost = true;
                }
                else if (arg.StartsWith("--in=", StringComparison.OrdinalIgnoreCase))
                {
                    options.InPath = arg.Substring(5).Trim('"', '\'');
                }
                else if (arg.StartsWith("-i=", StringComparison.OrdinalIgnoreCase))
                {
                    options.InPath = arg.Substring(3).Trim('"', '\'');
                }
                else if (arg.StartsWith("--out=", StringComparison.OrdinalIgnoreCase))
                {
                    options.OutPath = arg.Substring(6).Trim('"', '\'');
                }
                else if (arg.StartsWith("-o=", StringComparison.OrdinalIgnoreCase))
                {
                    options.OutPath = arg.Substring(3).Trim('"', '\'');
                }
                else if (arg.StartsWith("--type=", StringComparison.OrdinalIgnoreCase) || arg.StartsWith("-t=", StringComparison.OrdinalIgnoreCase))
                {
                    explicitTypeStr = arg.Substring(arg.IndexOf('=') + 1).Trim('"', '\'');
                }
                else if (arg.StartsWith("--stats=", StringComparison.OrdinalIgnoreCase))
                {
                    options.StatsPath = arg.Substring(8).Trim('"', '\'');
                }
                else if (arg.Equals("--stats", StringComparison.OrdinalIgnoreCase))
                {
                    options.PrintStatsToConsole = true;
                }
                else if (arg.StartsWith("--loglevel=", StringComparison.OrdinalIgnoreCase) || arg.StartsWith("-l=", StringComparison.OrdinalIgnoreCase))
                {
                    ParseLogLevel(arg);
                }
                else if (!arg.StartsWith('-'))
                {
                    rawProcessArgs.Add(arg);
                }
                else
                {
                    // Сообщаем пользователю об опечатке, чтобы он не гадал, почему флаг не сработал
                    AppLogger.Warning($"Неизвестный аргумент: \"{arg}\". Он будет проигнорирован.");
                }
            }

            // 2. Обработка форматов и шаблонов для исходящих путей
            ProcessExportPaths(options, explicitTypeStr);

            // 3. Формирование списка процессов
            foreach (var pArg in rawProcessArgs)
            {
                // Разбиваем аргумент по запятой(на случай передачи "proc1,proc2")
                var parts = pArg.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

                foreach (var part in parts)
                {
                    // Разворачиваем путь, если это ярлык .lnk
                    var actualPath = ConsoleHelper.ResolveShortcut(part);

                    // Извлекаем имя файла без расширения (например, из 'chrome.exe' получим 'chrome')
                    string cleanName = Path.GetFileNameWithoutExtension(actualPath);
                    
                    if (!string.IsNullOrWhiteSpace(cleanName))
                    {
                        options.TargetProcesses.Add(cleanName);
                    }
                }
            }

            // 4. Учет уровня логирования для вывода статистики
            options.PrintStatsToConsole = options.PrintStatsToConsole && (AppLogger.CurrentLevel >= LogLevel.Statistics);

            return options;
        }

        /// <summary>
        /// Обрабатывает флаг уровня логирования (--loglevel) и применяет его к глобальному логгеру.
        /// Поддерживает как числовые значения (0-6), так и текстовые (Error, Info, Trace).
        /// </summary>
        /// <param name="arg">Строка аргумента (например, "--loglevel=Info" или "-l=4").</param>
        private static void ParseLogLevel(string arg)
        {
            var levelStr = arg.Substring(arg.IndexOf('=') + 1).Trim('"', '\'');
            if (Enum.TryParse<LogLevel>(levelStr, true, out var level) ||
                (int.TryParse(levelStr, out int levelInt) && Enum.IsDefined(typeof(LogLevel), levelInt)))
            {
                AppLogger.CurrentLevel = (LogLevel)Enum.Parse(typeof(LogLevel), levelStr, true);
            }
            else
            {
                AppLogger.Warning($"\n[Warning] Неизвестный уровень логирования '{levelStr}'. Используется по умолчанию (Debug).", true);
            }
        }

        /// <summary>
        /// Обрабатывает пути экспорта и статистики: раскрывает шаблоны даты/времени 
        /// и автоматически определяет формат экспорта по расширению файла.
        /// </summary>
        /// <param name="options">Объект настроек, в котором будут обновлены пути и формат.</param>
        /// <param name="explicitTypeStr">Явно указанный пользователем формат через флаг --type (имеет низший приоритет после расширения файла).</param>
        private static void ProcessExportPaths(AppOptions options, string? explicitTypeStr)
        {
            // === ОБРАБОТКА ШАБЛОНОВ И ОПРЕДЕЛЕНИЕ ФОРМАТА ЭКСПОРТА ===
            if (!string.IsNullOrWhiteSpace(options.OutPath))
            {
                // 1. Применяем умный парсер шаблонов с поддержкой %date и %time
                options.OutPath = ProcessPathTemplate(options.OutPath);

                // 2. Автоматическое определение формата по расширению (наивысший приоритет)
                string ext = Path.GetExtension(options.OutPath).ToLowerInvariant();
                if (ext == ".json") options.OutType = ExportFormat.Json;
                else if (ext == ".csv") options.OutType = ExportFormat.Csv;
                else if (ext == ".raw") options.OutType = ExportFormat.Raw;
                else
                {
                    if (!string.IsNullOrWhiteSpace(explicitTypeStr))
                    {
                        if (!Enum.TryParse<ExportFormat>(explicitTypeStr, true, out var parsedType))
                        {
                            AppLogger.Warning($"\n[Warning] Неизвестный формат экспорта '{explicitTypeStr}'. Будет использован формат по умолчанию (Raw).", true);
                            options.OutType = ExportFormat.Raw;
                        }
                        else
                        {
                            options.OutType = parsedType;
                        }
                    }
                }
            }

            if (!string.IsNullOrWhiteSpace(options.StatsPath))
            {
                // Применяем парсер шаблонов с поддержкой %date и %time к статистике
                options.StatsPath = ProcessPathTemplate(options.StatsPath);
            }
        }

        /// <summary>
        /// Обрабатывает строку пути, заменяя шаблоны в фигурных скобках <c>{...}</c> на текущие дату и время.
        /// </summary>
        /// <param name="path">Исходный путь к файлу (например, <c>.\result_{%date_%time}.csv</c>).</param>
        /// <returns>
        /// Готовая строка пути с подставленными значениями (например, <c>.\result_2026-11-26_151106.csv</c>).
        /// </returns>
        /// <remarks>
        /// Поддерживаемые лексемы внутри скобок: <c>%date</c> и <c>%time</c>. 
        /// После лексемы можно указать формат через двоеточие (например, <c>{%date:yyyy.MM.dd_%time:HH-mm}</c>).
        /// Если формат не указан, по умолчанию используются <c>yyyy-MM-dd</c> для даты и <c>HHmmss</c> для времени.
        /// </remarks>
        private static string ProcessPathTemplate(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return path;

            // Ищем все токены вида %имя или %имя:формат
            // Разрешённые символы формата: буквы, цифры, дефис, точка, двоеточие, слеш, запятая, подчёркивание, пробел
            return Regex.Replace(path, @"\{([^}]+)\}", match =>
            {
                var content = match.Groups[1].Value;

                // Ищем все токены вида %имя или %имя:формат
                // Разрешённые символы формата: буквы, цифры, дефис, точка, двоеточие, слеш, запятая, подчёркивание, пробел
                var tokenRegex = new Regex(@"%([a-zA-Z]+)(?::([a-zA-Z0-9\-.:/,_\s]+))?");

                // 1. Проверяем, есть ли хотя бы один валидный токен (date или time)
                bool hasValidToken = false;
                foreach (Match tokenMatch in tokenRegex.Matches(content))
                {
                    string name = tokenMatch.Groups[1].Value.ToLowerInvariant();
                    if (name == "date" || name == "time")
                    {
                        hasValidToken = true;
                        break;
                    }
                }

                // 2. Если нет ни одного известного токена, блок {...} удаляется полностью
                if (!hasValidToken)
                    return string.Empty;

                // 3. Раскрываем валидные токены и удаляем невалидные (целиком)
                content = tokenRegex.Replace(content, tokenMatch =>
                {
                    string name = tokenMatch.Groups[1].Value.ToLowerInvariant();

                    // Если токен неизвестный (например, %times), удаляем его вместе с форматом
                    if (name != "date" && name != "time")
                    {
                        return string.Empty;
                    }

                    // Извлекаем формат или используем дефолтный
                    string format = tokenMatch.Groups[2].Success && !string.IsNullOrWhiteSpace(tokenMatch.Groups[2].Value)
                        ? tokenMatch.Groups[2].Value.Trim()
                        : (name == "date" ? "yyyy-MM-dd" : "HHmmss");

                    try
                    {
                        return DateTime.Now.ToString(format);
                    }
                    catch (FormatException)
                    {
                        AppLogger.Warning($"[Шаблон] Неверный формат '{format}'. Использован формат по умолчанию.", force: true);
                        return DateTime.Now.ToString(name == "date" ? "yyyy-MM-dd" : "HHmmss");
                    }
                });

                return content;
            });
        }
    }
}
